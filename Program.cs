using Avalonia;
using System;
using Serilog;
using MeowChan.Desktop;
using MeowChan.Persistence;
using System.IO;

namespace MeowChan;

internal static partial class Program
{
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
        try
        {
            args = BundledPluginCommandLine.Extract(args, out bool acceptBundledPlugins);
            startupFolder = StartupFolderSession.ReadPositionalPath(args);
            // --profile <folder> chooses the profile like MEOWCHAN_PROFILE (PR1); it is removed before the remaining
            // arguments are read.
            args = ProfileCommandLine.Extract(args, out string? profile);
            // --media-folder <folder> comes from the "New profile" dialog: the new window adds it as a read-only folder source on
            // its first start. A problem with it never stops the start; the window explains it (see StartupMediaFolderRegistration).
            args = StartupMediaFolderCommandLine.Extract(args, hasProfile: profile != null, out StartupMediaFolderArgument? mediaFolder);
            Config.CommandLineProfile = profile;
            ProfileStartup.MediaFolder = mediaFolder;
            ProfileStartup.AcceptBundledPlugins = acceptBundledPlugins;
            ProfileStartup.RecordsInProfileList = !ProfileStartup.SelectedByEnvironment(
                Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE"), Environment.GetEnvironmentVariable("OCHAN_PROFILE"), profile);
            if (startupFolder != null)
            {
                args = Array.Empty<string>();
                ProfileStartup.RecordsInProfileList = false;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
        StartupFolderSession? folderSession = startupFolder == null ? null : new StartupFolderSession(startupFolder);
        ProfileStartup.FolderSession = folderSession;
        // The desktop host owns logging; constructing a library session never changes it.
        var logging = new LoggerConfiguration().MinimumLevel.Is(DesktopLog.ResolveMinimumLevel()).WriteTo.Console(DesktopLog.ConsoleFormatter);
        Log.Logger = (folderSession == null ? DesktopLog.Configure(logging, DesktopLog.ResolveDirectory()) : logging).CreateLogger();
        // The buffered file sink holds routine lines for up to a second: write them when the process ends.
        EventHandler processExit = (_, _) => { DesktopLog.Flush(); Log.CloseAndFlush(); };
        AppDomain.CurrentDomain.ProcessExit += processExit;
        UnhandledErrors.Install(failHard: false);
        int exitCode;
        bool removed;
        try
        {
            exitCode = BuildAvaloniaApp().AfterSetup(_ => UnhandledErrors.AttachDispatcher())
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
            AppDomain.CurrentDomain.ProcessExit -= processExit;
            DesktopLog.Flush();
            Log.CloseAndFlush();
        }
        return !removed && exitCode == 0 ? 2 : exitCode;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(MeowChan.Desktop.ReaderFonts.ManagerOptions())
            .LogToTrace();
}
