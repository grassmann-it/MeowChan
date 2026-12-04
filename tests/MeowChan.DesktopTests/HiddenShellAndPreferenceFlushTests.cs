using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

/// <summary>
/// P53-PERF-V11: the hidden shell (P-008), the session projection (P-055), inactive UI services (P-090), input and
/// layout (P-091) and the view-preference/statistics path (P-093).
/// </summary>
[Collection("Localization")]
public sealed partial class HiddenShellAndPreferenceFlushTests
{
    // ---- P-008 · hidden shell ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenShellSkipsRowReconciliationAndAppliesTheNewestProjectionOnceOnRestore(bool minimize)
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, main) =>
        {
            await WaitIdleRowsAsync(main);
            int framesBefore = main.SessionRowFramesBegun;

            if (minimize) main.WindowState = WindowState.Minimized; else main.Hide();
            Assert.True(main.ShellHidden);

            // Several published projections while hidden: the tray stays current, no row frame begins.
            for (int i = 0; i < 4; i++) await host.SetPausedAsync(i % 2 == 0);
            await BooruTestSupport.WaitAsync(() => main.HiddenSessionProjectionsSkipped > 0, "a deferred hidden projection");
            await Task.Delay(300);
            Assert.Equal(framesBefore, main.SessionRowFramesBegun);

            if (minimize) main.WindowState = WindowState.Normal; else main.Show();
            Assert.False(main.ShellHidden);
            await BooruTestSupport.WaitAsync(() => main.SessionRowFramesBegun == framesBefore + 1, "one reconciliation on restore");
            await WaitIdleRowsAsync(main);
            await Task.Delay(300);
            Assert.Equal(framesBefore + 1, main.SessionRowFramesBegun);
        });
    }

    [Fact]
    public void RestoreWithoutAHiddenProjectionDoesNotReconcileRows()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (_, main) =>
        {
            await WaitIdleRowsAsync(main);
            int framesBefore = main.SessionRowFramesBegun;
            main.Hide();
            main.Show();
            await Task.Delay(300);
            Assert.Equal(framesBefore, main.SessionRowFramesBegun);
            Assert.Equal(0, main.HiddenSessionProjectionsSkipped);
        });
    }

    [Fact]
    public void DownloadsHeaderIsMeasuredAgainOnlyForGeometryOrPresentationChanges()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, main) =>
        {
            await WaitIdleRowsAsync(main);
            int before = main.DownloadsHeaderLayoutInvalidations;
            for (int i = 0; i < 4; i++) await host.SetPausedAsync(i % 2 == 0);
            await WaitIdleRowsAsync(main);
            await Task.Delay(300);
            Assert.Equal(before, main.DownloadsHeaderLayoutInvalidations);

            main.Width = 1300;
            await BooruTestSupport.WaitAsync(() => main.DownloadsHeaderLayoutInvalidations > before, "a measure pass after a resize");
        });
    }

    // ---- shared fixture ----

    internal static void RunWithShell(Func<DesktopSessionHost, MainWindow, Task> body, Action<Config>? configure = null)
    {
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using var temp = new TempDirectory();
            string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(root, "profile"), downloads = Path.Combine(root, "downloads");
            var config = new Config
            {
                DownloadPath = downloads, DownloadsPaused = true, FirstRunSetupVersion = 1, Language = "en",
                SaveUrlsOnExit = false, WorkspaceMode = "Advanced", AutomaticUpdateChecks = false
            };
            configure?.Invoke(config);
            config.SaveConfig(profile);

            await using DesktopSessionHost host = new(profile, [],
                updateSessionFactory: (path, settings) => new UpdateSession(path, settings, disableEnvironment: () => "1"));
            await using var main = new MainWindow(host)
            {
                Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(root, "profiles.json")
            };
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await main.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));
            await body(host, main);
        });
    }

    internal static Task WaitIdleRowsAsync(MainWindow main) =>
        BooruTestSupport.WaitAsync(() => !main.SessionRowsApplying, "the session rows to settle");
}
