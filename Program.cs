using Avalonia;
using System;
using Serilog;
using MeowChan.Desktop;
using MeowChan.Desktop.Performance;
using MeowChan.Desktop.Feedback;
using MeowChan.Persistence;
using System.IO;

namespace MeowChan;

internal static partial class Program
{
    internal static readonly PerformanceProbeClock PerformanceClock;

    // Pin the monotonic origin at entry, not when the Performance tab is first opened.
    static Program() => PerformanceClock = new(TimeProvider.System);

    // Optional development host; the call and declaration are erased when no implementation is compiled.
    static partial void RunDevelopmentHost(string[] args, ref int? exitCode);

    [STAThread]
    public static int Main(string[] args)
    {
        int? developmentExitCode = null;
        RunDevelopmentHost(args, ref developmentExitCode);
        if (developmentExitCode is int completed) return completed;

        if (args is ["--restore-profile", string snapshot, string destination])
        {
            try
            {
                ProfileSnapshot.Read(snapshot).Restore(snapshot, destination);
                return 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                Console.Error.WriteLine(error.Message);
                return 2;
            }
        }

        string? startupFolder;
        UrlLaunch? urlLaunch;
        bool conflictingUrlOptions;
        try
        {
            args = BundledPluginCommandLine.Extract(args, out bool acceptBundledPlugins);
            args = MinimizedStartupCommandLine.Extract(args, out bool startMinimized);
            string[] folderOperands = args;
            // Keep the positional-folder startup contract while removing the profile option for URL commands.
            args = ProfileCommandLine.Extract(args, out string? profile);
            urlLaunch = UrlLaunch.Parse(args);
            startupFolder = urlLaunch == null ? StartupFolderSession.ReadPositionalPath(folderOperands) : null;
            conflictingUrlOptions = acceptBundledPlugins || startMinimized;
            // --media-folder comes from the "New profile" dialog. URL commands never carry this registration.
            StartupMediaFolderArgument? mediaFolder = null;
            if (urlLaunch == null)
                args = StartupMediaFolderCommandLine.Extract(args, hasProfile: profile != null, out mediaFolder);

            Config.CommandLineProfile = profile;
            ProfileStartup.MediaFolder = mediaFolder;
            ProfileStartup.AcceptBundledPlugins = urlLaunch == null && acceptBundledPlugins;
            ProfileStartup.TryActivationOnLockConflict = urlLaunch == null && startupFolder == null && mediaFolder == null && !acceptBundledPlugins &&
                (args.Length == 0 || OperatingSystem.IsMacOS() && args is [string launchArgument] &&
                    launchArgument.StartsWith("-psn_", StringComparison.Ordinal));
            ProfileStartup.StartMinimized = urlLaunch == null && startMinimized;
            ProfileStartup.RecordsInProfileList = urlLaunch == null && !ProfileStartup.SelectedByEnvironment(
                Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE"), Environment.GetEnvironmentVariable("OCHAN_PROFILE"), profile);
            if (startupFolder != null)
            {
                args = [];
                ProfileStartup.RecordsInProfileList = false;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            if (!UrlLaunch.TryReportJsonUsage(args)) Console.Error.WriteLine(exception.Message);
            return 2;
        }
        if (urlLaunch != null)
        {
            ProfileStartup.UrlRequest = urlLaunch.Prepare(conflictingUrlOptions);
            if (urlLaunch.ExitCode is int urlExitCode) return urlExitCode;
            args = [];
        }

        // Successful handoff needs neither Avalonia nor a secondary log writer. Keep the usual startup/error
        // path if the owner cannot acknowledge, including when an older version holds the profile lease.
        // Launch Services sends scheme links after Avalonia starts receiving Apple events.
        // On macOS an ordinary lease handoff happens in App, once those events can be read.
        if (ProfileStartup.TryActivationOnLockConflict && !OperatingSystem.IsMacOS())
        {
            (bool contended, bool activated) = ProfileActivation.TryHandOff();
            if (contended) ProfileStartup.TryActivationOnLockConflict = false;
            if (activated) return 0;
        }
        StartupFolderSession? folderSession = startupFolder == null ? null : new StartupFolderSession(startupFolder);
        ProfileStartup.FolderSession = folderSession;
        // The desktop host owns logging; constructing a library session never changes it.
        var logging = new LoggerConfiguration().MinimumLevel.Is(DesktopLog.ResolveMinimumLevel()).WriteTo.Console(DesktopLog.ConsoleFormatter,
            standardErrorFromLevel: urlLaunch == null ? null : Serilog.Events.LogEventLevel.Verbose);
        Log.Logger = (folderSession == null && urlLaunch == null
            ? DesktopLog.Configure(logging, DesktopLog.ResolveDirectory()) : logging).CreateLogger();
        // The buffered file sink holds routine lines for up to a second: write them when the process ends.
        EventHandler processExit = (_, _) => { DesktopLog.Flush(); Log.CloseAndFlush(); };
        AppDomain.CurrentDomain.ProcessExit += processExit;
        UnhandledErrors.Install(failHard: false);
        int exitCode;
        bool removed;
        try
        {
            exitCode = SystemNotificationBootstrap.Configure(BuildAvaloniaApp())
                .AfterSetup(builder =>
                {
                    UnhandledErrors.AttachDispatcher();
                    if (builder.Instance is App app) app.BrowserLinks = BrowserLinkRegistration.Create();
                })
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            // The desktop has exited. Give the separately fenced discard step time
            // to finish, even when the temporary drive is slow.
            ShutdownWatchdog? watchdog = folderSession?.WindowShutdownWatchdog;
            watchdog?.Disarm();
            removed = folderSession?.RemoveTemporaryProfile() != false;
            watchdog?.Arm(ShutdownExit.WatchdogGrace, () => "the folder session ended, but the process did not exit");
            ProfileStartup.FolderSession = null;
            ProfileStartup.UrlRequest?.Fail(UrlResult.Canceled);
            ProfileStartup.UrlRequest = null;
            ProfileStartup.TryActivationOnLockConflict = false;
            ProfileStartup.StartMinimized = false;
            AppDomain.CurrentDomain.ProcessExit -= processExit;
            DesktopLog.Flush();
            Log.CloseAndFlush();
        }
        return !removed && exitCode == 0 ? 2 : urlLaunch?.ExitCode ?? exitCode;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        // Avalonia creates its compositor timing instrument only when diagnostics are enabled.
        AppContext.SetSwitch("Avalonia.Diagnostics.Diagnostic.IsEnabled", true);
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { WmClass = LinuxCompositor.WmClass })
            .WithInterFont()
            .With(MeowChan.Desktop.ReaderFonts.ManagerOptions())
            .LogToTrace();
    }
}
