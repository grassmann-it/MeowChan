#if DEBUG
using System;
using System.Diagnostics;
using System.Threading;
using Avalonia;
using MeowChan.Desktop;
using Serilog;

namespace MeowChan;

internal static partial class Program
{
    // Development-only implementation of the single startup hook. All acceptance policy lives here,
    // not in the production entry point. Ordinary Debug launches still take the production path.
    static partial void RunDevelopmentHost(string[] args, ref int? exitCode)
    {
        ApphostStartupSmoke? smoke;
        try
        {
            string[] remaining = ProfileCommandLine.Extract(args, out string? profile);
            remaining = StartupMediaFolderCommandLine.Extract(remaining, hasProfile: profile != null,
                out StartupMediaFolderArgument? mediaFolder);
            smoke = ApphostStartupSmoke.Parse(remaining, Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE"),
                Environment.GetEnvironmentVariable("OCHAN_PROFILE"));
            if (smoke == null) return;
            if (profile != null || mediaFolder != null)
                throw new ArgumentException("--profile and --media-folder cannot be combined with a startup smoke; use MEOWCHAN_PROFILE.");
        }
        catch (Exception error) when (error is ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(error.Message);
            exitCode = 2;
            return;
        }

        Config.CommandLineProfile = null;
        ProfileStartup.MediaFolder = null;
        ProfileStartup.RecordsInProfileList = false;
        bool previousExitAllowed = ShutdownExit.ProcessExitAllowed;
        var previousFactory = App.SmokeMainWindowFactory;
        var previousReady = App.StartupWindowReady;
        ShutdownExit.ProcessExitAllowed = false;
        App.SmokeMainWindowFactory = () => smoke.IntegrityProcess is { } policy ? new MainWindow(policy.CreateSession())
            : smoke.Workflow is { } workflow ? new MainWindow(workflow.CreateSession())
            : smoke.PluginWorkflow is { } plugins ? new MainWindow(plugins.CreateSession()) : new MainWindow();
        long watchdogStarted = Stopwatch.GetTimestamp();
        void Expire()
        {
            double elapsed = Stopwatch.GetElapsedTime(watchdogStarted).TotalSeconds;
            Console.Error.WriteLine(FormattableString.Invariant(
                $"APPHOST STARTUP FAIL: lifecycle watchdog expired. milestone={smoke.LifecycleMilestone} elapsed={elapsed:F3}s"));
            Environment.Exit(124);
        }
        using ApphostStartupWatchdog? startupWatchdog = smoke.IsShortStartup || smoke.PlaybackFixture != null
            ? new(TimeSpan.FromSeconds(smoke.Seconds), Expire)
            : null;
        using Timer? deadline = startupWatchdog == null
            ? new Timer(_ => Expire(), null, TimeSpan.FromSeconds(smoke.Seconds + 30), Timeout.InfiniteTimeSpan)
            : null;
        App.StartupWindowReady = (desktop, window, video) => smoke.Attach(desktop, window, video, startupWatchdog);
        Log.Logger = DesktopLog.Configure(new LoggerConfiguration().MinimumLevel.Is(DesktopLog.ResolveMinimumLevel()).WriteTo.Console(DesktopLog.ConsoleFormatter),
            DesktopLog.ResolveDirectory()).CreateLogger();
        EventHandler processExit = (_, _) => { DesktopLog.Flush(); Log.CloseAndFlush(); };
        AppDomain.CurrentDomain.ProcessExit += processExit;
        UnhandledErrors.Install(failHard: true);
        try
        {
            int lifetimeExit = BuildAvaloniaApp().AfterSetup(_ => UnhandledErrors.AttachDispatcher())
                .StartWithClassicDesktopLifetime(Array.Empty<string>());
            exitCode = startupWatchdog?.StopBeforeDeadline() == false ? 124 : smoke.Complete(lifetimeExit);
        }
        finally
        {
            App.SmokeMainWindowFactory = previousFactory;
            App.StartupWindowReady = previousReady;
            ShutdownExit.ProcessExitAllowed = previousExitAllowed;
            AppDomain.CurrentDomain.ProcessExit -= processExit;
            DesktopLog.Flush();
            Log.CloseAndFlush();
        }
    }
}
#endif
