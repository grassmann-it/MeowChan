using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Updates;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenMediaKeepsAnAlreadyRunningAudioProbeUnlessOptedInAndDoesNotRebuildOnFolderChanges(bool optIn)
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, main) =>
        {
            string folder = Path.Combine(Path.GetDirectoryName(host.ProfileDirectory)!, "source");
            Directory.CreateDirectory(folder);
            // An unreadable container still produces a probed (unknown) result for the indexed bytes.
            byte[] bytes = [1, 2, 3, 4];
            File.WriteAllBytes(Path.Combine(folder, "clip.mp4"), bytes);
            FolderSources.FolderSourceCatalog catalog = host.FolderSourceCatalogForTests;
            var root = catalog.AddRoot(folder, "Source", false, DateTimeOffset.UnixEpoch);
            // Seed directly so no already-scheduled UI refresh can mask the event sent while hidden.
            catalog.ApplyScan(root.Id, FolderSources.FolderSourceScanner.Scan(folder, false, 10, []), DateTimeOffset.UtcNow);
            var item = Assert.Single(host.ReadFolderSources()!.Items);
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
            Assert.True(catalog.RecordHash(item.Id, item.Length, item.ModifiedTicks, sha, DateTimeOffset.UtcNow));
            main.FindControl<Button>("MediaNavigationButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            MediaPage page = Assert.IsType<MediaPage>(main.MediaPageForTests);
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var cacheLimits = page.AudioCacheLimits;
            page.AudioCacheLimits = () =>
            {
                entered.TrySetResult();
                release.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                return Gallery.MediaAudioCacheLimits.Default;
            };
            try
            {
                await page.BuildTask;
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Task probe = page.AudioScanTask;
                Task build = page.BuildTask;
                var snapshot = Assert.IsType<Gallery.MediaLibrarySnapshot>(page.Snapshot);
                var video = snapshot.Entries.Single(entry => entry.Name == "clip.mp4");
                main.Hide();
                Assert.True(main.ShellHidden);
                Assert.Same(snapshot, page.Snapshot);
                File.WriteAllBytes(Path.Combine(folder, "new.png"), [0x89, 0x50, 0x4e, 0x47]);
                await host.RescanFolderSourceAsync(root.Id);
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Same(build, page.BuildTask);
                Assert.Same(probe, page.AudioScanTask);
                Assert.Same(snapshot, page.Snapshot);
                Assert.DoesNotContain(page.Snapshot!.Entries, entry => entry.Name == "new.png");

                release.TrySetResult();
                await probe.WaitAsync(TimeSpan.FromSeconds(10));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Equal(!optIn, page.AudioResults.WasProbed(Gallery.MediaAudioMap.KeyOf(video)));
                main.Show();
                await BooruTestSupport.WaitAsync(() => !ReferenceEquals(build, page.BuildTask), "the posted media refresh after restore");
                await page.BuildTask;
                Assert.NotSame(snapshot, page.Snapshot);
                Assert.Contains(page.Snapshot!.Entries, entry => entry.Name == "new.png");
                await page.AudioScanTask.WaitAsync(TimeSpan.FromSeconds(10));
                await BooruTestSupport.WaitAsync(() => page.AudioResults.WasProbed(Gallery.MediaAudioMap.KeyOf(video)), "audio after restore");
            }
            finally
            {
                release.TrySetResult();
                page.AudioCacheLimits = cacheLimits;
            }
        }, configure: config =>
        {
            config.BackgroundProfileEnabled = optIn;
            config.FolderSourceBackgroundHashing = false;
            config.FolderSourceRescanMinutes = 0;
        });
    }

    [Fact]
    public void RestoreWithoutAHiddenProjectionDoesNotReconcileRows()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, main) =>
        {
            // This branch requires no projection between hide and restore. Drain the background publisher first.
            var close = typeof(DesktopSessionHost).GetMethod("CloseProjectionAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            await (Task)close.Invoke(host, null)!;
            // Closing the publisher does not drain its last coalesced UI update. An idle
            // shell can still be showing the preceding version until that update starts.
            var applied = typeof(MainWindow).GetField("_appliedSessionProjection",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            DesktopSessionProjection final = host.Projection;
            await BooruTestSupport.WaitAsync(() => !main.SessionRowsApplying
                && applied.GetValue(main) is DesktopSessionProjection rows
                && rows.Epoch == final.Epoch && rows.Version == final.Version, "the last published download rows");
            int framesBefore = main.SessionRowFramesBegun;
            long version = final.Version;
            main.Hide();
            main.Show();
            await Task.Delay(300);
            Assert.Equal(version, host.Projection.Version);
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

    // ---- P-055 · session and row projection ----

    private static MeowChan.Persistence.MediaWork Work(string id, MeowChan.Persistence.MediaWorkStatus status, DateTimeOffset? due = null) => new()
    {
        ResourceUrl = "https://example.invalid/thread/1", Generation = 1, MediaIdentifier = id, DestinationPath = "/tmp/" + id,
        DownloadUrl = "https://example.invalid/media/" + id, TargetVolume = "fixture:known", Status = status, DueAt = due
    };

    [Fact]
    public void SharedMediaCountsMatchTheItemsAndFollowAReplacedMediaList()
    {
        var soon = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        MeowChan.Persistence.MediaWork[] media =
        [
            Work("a", MeowChan.Persistence.MediaWorkStatus.Succeeded),
            Work("b", MeowChan.Persistence.MediaWorkStatus.Waiting, soon.AddMinutes(5)),
            Work("c", MeowChan.Persistence.MediaWorkStatus.Waiting, soon),
            Work("d", MeowChan.Persistence.MediaWorkStatus.NeedsIntervention),
            Work("e", MeowChan.Persistence.MediaWorkStatus.Expired),
            Work("f", MeowChan.Persistence.MediaWorkStatus.Waiting)
        ];
        var work = new ThreadWorkSnapshot("https://example.invalid/thread/1", default, default, null, false, Array.AsReadOnly(media));
        Assert.Equal(1, work.SavedMedia);
        Assert.Equal(5, work.MissingMedia);
        Assert.Equal(2, work.ErrorMedia);
        Assert.Equal(soon, work.NextDueAt);

        // A copy with another list has its own counts; equality is still by value.
        ThreadWorkSnapshot saved = work with { Media = Array.AsReadOnly(media.Select(item => item with { Status = MeowChan.Persistence.MediaWorkStatus.Succeeded }).ToArray()) };
        Assert.Equal(6, saved.SavedMedia);
        Assert.Equal(0, saved.MissingMedia);
        Assert.Equal(0, saved.ErrorMedia);
        Assert.Null(saved.NextDueAt);
        Assert.Equal(1, work.SavedMedia);
        Assert.Equal(work, work with { });
    }

    // ---- P-090 · inactive UI services ----

    [Fact]
    public void BooruClockParksWhileItsPageIsHiddenAndCatchesUpOnReturn()
    {
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness harness = new();
            var model = new MeowChan.Desktop.Booru.BooruWorkbenchModel(harness.Services);
            using var view = new MeowChan.Desktop.Booru.BooruWorkbenchView(model, ownsModel: true);
            var host = new Avalonia.Controls.Panel { Children = { view } };
            Window window = new() { Width = 1000, Height = 700, Content = host };
            window.Show();
            try
            {
                await view.ActivateAsync();
                Assert.True(view.ClockRunning);
                await BooruTestSupport.WaitAsync(() => view.ClockWorkTicks > 0, "a visible clock tick", 5000);

                host.IsVisible = false; // another workspace page is shown
                await BooruTestSupport.WaitAsync(() => !view.ClockRunning, "the hidden page parking its clock", 5000);
                int parkedAt = view.ClockWorkTicks;
                await Task.Delay(2500);
                Assert.Equal(parkedAt, view.ClockWorkTicks);

                host.IsVisible = true;
                window.UpdateLayout();
                await BooruTestSupport.WaitAsync(() => view.ClockRunning && view.ClockWorkTicks > parkedAt, "the clock resuming with one catch-up", 5000);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ClipboardOptInKeepsPollingInTheTrayWithoutRebuildingTheHiddenPanel()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (_, main) =>
        {
            main.Hide();
            int before = main.ClipboardHiddenRefreshes;
            await BooruTestSupport.WaitAsync(() => main.ClipboardHiddenRefreshes > before, "a tray clipboard poll", 6000);
            Assert.False(main.FindControl<Border>("ClipboardSuggestionPanel")!.IsVisible);
            main.Show();
        }, configure: config => config.MonitorClipboardUrls = true);
    }

    // ---- P-091 · input and layout ----

    [Fact]
    public void OpenPopupQueriesUseTheTrackedCarriersInsteadOfWalkingTheTree()
    {
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            var target = new Button { Content = "target" };
            var menu = new ContextMenu { Items = { new MenuItem { Header = "one" } } };
            target.ContextMenu = menu;
            var combo = new ComboBox { ItemsSource = new[] { "a", "b" } };
            var panel = new StackPanel { Children = { target, combo } };
            for (int i = 0; i < 200; i++) panel.Children.Add(new TextBlock { Text = "row " + i });
            Window window = new() { Width = 800, Height = 600, Content = panel };
            window.Show();
            try
            {
                Assert.False(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(window)); // seeds this top level once
                int walks = MeowChan.Desktop.Commands.CommandRouter.OpenPopups.TreeWalks;
                for (int i = 0; i < 100; i++) Assert.False(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(window));
                Assert.Equal(walks, MeowChan.Desktop.Commands.CommandRouter.OpenPopups.TreeWalks);

                menu.Open(target);
                await BooruTestSupport.WaitAsync(() => menu.IsOpen, "the context menu");
                Assert.True(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(window));
                Assert.True(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(panel));
                Assert.False(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(combo)); // the menu is not below the combo box
                menu.Close();
                Assert.False(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(window));

                combo.IsDropDownOpen = true;
                Assert.True(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(window));
                combo.IsDropDownOpen = false;
                Assert.False(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopup(window));
                Assert.Equal(walks, MeowChan.Desktop.Commands.CommandRouter.OpenPopups.TreeWalks);
                // The legacy walk and the tracked answer agree.
                Assert.False(MeowChan.Desktop.Commands.CommandRouter.HasOpenPopupByWalk(window));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void IdleHoverLeasesHoldNoWindowHandlers()
    {
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            var panel = new StackPanel();
            Window window = new() { Width = 800, Height = 600, Content = panel };
            window.Show();
            try
            {
                int before = TransientHover.WindowSubscriptions;
                for (int i = 0; i < 50; i++)
                {
                    var tile = new Border { Width = 40, Height = 10 };
                    panel.Children.Add(tile);
                    TransientHover.Attach(tile, _ => { });
                }
                window.UpdateLayout();
                await Task.Yield();
                Assert.Equal(before, TransientHover.WindowSubscriptions);

                // Rebinding a tile (detach and attach again) leaves no handler behind either.
                var first = (Control)panel.Children[0];
                panel.Children.RemoveAt(0);
                panel.Children.Insert(0, first);
                window.UpdateLayout();
                Assert.Equal(before, TransientHover.WindowSubscriptions);
            }
            finally { window.Close(); }
        });
    }

    // ---- P-093 · view preferences and statistics ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenWindowRecordsAllIoDirectionsButDoesNotUpdateGraphsUntilRestore(bool minimize)
    {
        if (!OperatingSystem.IsLinux()) return;
        var clock = new IoManualClock(DateTimeOffset.UnixEpoch);
        var source = new IoFakeSource();
        using var hub = new IoStatsHub(source, clock);
        RunWithShell(async (_, main) =>
        {
            Assert.True(main.ShowStatistics());
            BooruReviewTestPlatform.Resize(main, 1440);
            var page = Assert.IsType<StatisticsPage>(main.StatisticsPageHost.Content);
            var net = main.FindControl<IoGraph>("TransferSpeedGraph")!;
            var disk = main.FindControl<IoGraph>("TransferDiskGraph")!;
            Assert.True(net.IsEffectivelyVisible);
            Assert.True(disk.IsEffectivelyVisible);
            Assert.Equal(IoStatsVisibility.Window, main.IoStatsClaim);

            void Add(long n) => source.Add("local", net: n, netUp: n * 2, diskRead: n * 3, diskWritten: n * 4);
            void Advance(int ms) => clock.Advance(TimeSpan.FromMilliseconds(ms));
            Add(10);
            Advance(1000);
            await BooruTestSupport.WaitAsync(() => net.SampleCount == 1 && disk.SampleCount == 1 && page.Graph.SampleCount == 1,
                "the first visible I/O sample");

            // Leave a UI update queued, then hide mid-interval. Neither that update nor hidden ticks may reach the graphs.
            Add(20);
            Advance(1500);
            Add(30);
            if (minimize) main.WindowState = WindowState.Minimized; else main.Hide();
            Assert.True(main.ShellHidden);
            Assert.Equal(IoStatsVisibility.HiddenWindow, hub.SamplingMode);
            var reads = hub.ReadCounts;
            Advance(500);
            Add(40);
            Advance(1000);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(reads, hub.ReadCounts);
            Assert.Equal(1, net.SampleCount);
            Assert.Equal(1, disk.SampleCount);
            Assert.Equal(1, page.Graph.SampleCount);

            if (minimize) main.WindowState = WindowState.Normal; else main.Show();
            await BooruTestSupport.WaitAsync(() => net.SampleCount == 4 && disk.SampleCount == 4 && page.Graph.SampleCount == 4,
                "the full I/O history on restore without another tick");
            Assert.Equal(IoStatsVisibility.Window, hub.SamplingMode);
            Assert.Equal(40d, net.PrimaryTrafficPeak);
            Assert.Equal(80d, net.SecondaryTrafficPeak);
            Assert.Equal(120d, disk.PrimaryTrafficPeak);
            Assert.Equal(160d, disk.SecondaryTrafficPeak);
            Assert.Equal(40d, page.Graph.PrimaryTrafficPeak);
            Assert.Equal(120d, page.ReadGraph.PrimaryTrafficPeak);
            Assert.Equal(160d, page.WriteGraph.PrimaryTrafficPeak);
            Assert.Equal([10f, 20f, 30f, 40f], hub.Live(withSeries: true).Series.NetDown);
        }, configure: config =>
        {
            config.StatsHeaderGraph = IoStatsDisplay.HeaderGraphNetworkAndDisk;
            config.StatsSampleIntervalMs = 1000;
            config.StatsPersist = false;
            config.StatsTrayTooltip = false;
        }, ioStats: hub);
    }

    [Fact]
    public void RapidViewPreferenceChangesInOneBundlingWindowWriteTheLastValueOnce()
    {
        if (!OperatingSystem.IsLinux()) return;
        string? profileDirectory = null;
        RunWithShell(async (host, _) =>
        {
            profileDirectory = host.ProfileDirectory;
            await host.FlushPreferencesAsync();
            int before = host.ViewPreferenceWrites;
            Task[] saves = Enumerable.Range(0, 100)
                .Select(i => host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/exports/" + i)).ToArray();
            await Task.WhenAll(saves).WaitAsync(TimeSpan.FromSeconds(10));
            // All 100 land in the window of the first; a write that already started may be followed by one more.
            Assert.InRange(host.ViewPreferenceWrites - before, 1, 2);
            Assert.Equal("/exports/99", Config.LoadConfig(host.ProfileDirectory).LastExportDirectory);
        });
        Assert.NotNull(profileDirectory);
    }

    [Fact]
    public void WorkspaceNavigationAcrossBundlingWindowsSavesOnlyTheLastPage()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, window) =>
        {
            await Task.Delay(900);
            await host.FlushPreferencesAsync();
            int before = host.ViewPreferenceWrites;

            for (int change = 0; change < 11; change++)
            {
                NavigateWorkspaceForPreferenceTest(window, change % 2 == 0 ? MainWindow.WorkspacePage.Archive : MainWindow.WorkspacePage.Downloads);
                await Task.Delay(350);
            }

            Assert.Equal(0, host.ViewPreferenceWrites - before);
            await BooruTestSupport.WaitAsync(() => host.ViewPreferenceWrites > before, "the workspace page debounce", 6000);
            Assert.Equal(1, host.ViewPreferenceWrites - before);
            Assert.Equal(Config.LastWorkspacePageArchive, Config.LoadConfig(host.ProfileDirectory).LastWorkspacePage);
        }, configure: config =>
        {
            config.ArchiveBridgeHintSeen = true;
            config.WorkspacePageSaveMaxAgeMs = Config.WorkspacePageSaveMaxAgeMsMaximum;
        });
    }

    [Fact]
    public Task RepeatedWorkspaceChangesSaveByTheAgeOfTheFirstPendingChange()
    {
        return WithPagePreferenceHost(async host =>
        {
            Task first = host.SaveLastWorkspacePageAsync(Config.LastWorkspacePageArchive);
            Assert.False(first.IsCompleted);
            for (int i = 0; i < 10 && !first.IsCompleted; i++)
            {
                await Task.Delay(150);
                _ = host.SaveLastWorkspacePageAsync(i % 2 == 0 ? Config.LastWorkspacePageSettings : Config.LastWorkspacePageArchive);
            }
            await first.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Contains(Config.LoadConfig(host.ProfileDirectory).LastWorkspacePage,
                new[] { Config.LastWorkspacePageArchive, Config.LastWorkspacePageSettings });
        }, configure: config =>
        {
            config.WorkspacePageSaveDelayMs = Config.WorkspacePageSaveDelayMsMaximum;
            config.WorkspacePageSaveMaxAgeMs = 650;
        });
    }

    [Fact]
    public Task AJoinedViewChangeRespectsTheAgeOfThePendingPage()
    {
        return WithPagePreferenceHost(async host =>
        {
            TimeSpan previous = DesktopSessionHost.ViewPreferenceBundlingWindow;
            try
            {
                DesktopSessionHost.ViewPreferenceBundlingWindow = TimeSpan.FromSeconds(8);
                Task page = host.SaveLastWorkspacePageAsync(Config.LastWorkspacePageArchive);
                await Task.Delay(150);
                Task dock = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/exports/with-page");
                await Task.WhenAll(page, dock).WaitAsync(TimeSpan.FromSeconds(3));
                Config saved = Config.LoadConfig(host.ProfileDirectory);
                Assert.Equal(Config.LastWorkspacePageArchive, saved.LastWorkspacePage);
                Assert.Equal("/exports/with-page", saved.LastExportDirectory);
            }
            finally { DesktopSessionHost.ViewPreferenceBundlingWindow = previous; }
        }, configure: config =>
        {
            config.WorkspacePageSaveDelayMs = Config.WorkspacePageSaveDelayMsMaximum;
            config.WorkspacePageSaveMaxAgeMs = 650;
        });
    }

    [Fact]
    public void TheFirstArchiveVisitStillSavesTheHintOnTheOrdinarySchedule()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, window) =>
        {
            NavigateWorkspaceForPreferenceTest(window, MainWindow.WorkspacePage.Archive);
            await BooruTestSupport.WaitAsync(() => Config.LoadConfig(host.ProfileDirectory).ArchiveBridgeHintSeen,
                "the first archive visit saved its hint", 5000);
            Assert.Equal(Config.LastWorkspacePageArchive, Config.LoadConfig(host.ProfileDirectory).LastWorkspacePage);
        }, configure: config => config.WorkspacePageSaveDelayMs = Config.WorkspacePageSaveDelayMsMaximum);
    }

    [Theory]
    [InlineData("hide")]
    [InlineData("minimize")]
    [InlineData("deactivate")]
    public void LeavingTheShellFlushesThePageAndRestoringKeepsItSelected(string transition)
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, window) =>
        {
            await Task.Delay(900);
            await host.FlushPreferencesAsync();
            NavigateWorkspaceForPreferenceTest(window, MainWindow.WorkspacePage.Archive);
            Assert.Equal(Config.LastWorkspacePageDownloads, Config.LoadConfig(host.ProfileDirectory).LastWorkspacePage);

            switch (transition)
            {
                case "hide": window.Hide(); break;
                case "minimize": window.WindowState = WindowState.Minimized; break;
                case "deactivate": window.PlatformImpl!.Deactivated!(); break;
            }
            await BooruTestSupport.WaitAsync(() => host.Config.LastWorkspacePage == Config.LastWorkspacePageArchive,
                "the pending page flushed when leaving the shell", 2000);
            Assert.Equal(Config.LastWorkspacePageArchive, Config.LoadConfig(host.ProfileDirectory).LastWorkspacePage);

            if (transition == "hide") window.Show();
            if (transition == "minimize") window.WindowState = WindowState.Normal;
            Assert.Equal(MainWindow.WorkspacePage.Archive, window.SelectedPage);
        }, configure: config =>
        {
            config.ArchiveBridgeHintSeen = true;
            config.WorkspacePageSaveDelayMs = Config.WorkspacePageSaveDelayMsMaximum;
            config.WorkspacePageSaveMaxAgeMs = Config.WorkspacePageSaveMaxAgeMsMaximum;
        });
    }

    [Fact]
    public void WorkspacePagesCanRevertAndJoinAnOrdinaryViewWrite()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, window) =>
        {
            await Task.Delay(900);
            await host.FlushPreferencesAsync();
            int before = host.ViewPreferenceWrites;
            NavigateWorkspaceForPreferenceTest(window, MainWindow.WorkspacePage.Archive);
            NavigateWorkspaceForPreferenceTest(window, MainWindow.WorkspacePage.Downloads);
            await host.FlushPreferencesAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(before, host.ViewPreferenceWrites);

            NavigateWorkspaceForPreferenceTest(window, MainWindow.WorkspacePage.Archive);
            await host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/exports/latest").WaitAsync(TimeSpan.FromSeconds(3));
            Config saved = Config.LoadConfig(host.ProfileDirectory);
            Assert.Equal(before + 1, host.ViewPreferenceWrites);
            Assert.Equal(Config.LastWorkspacePageArchive, saved.LastWorkspacePage);
            Assert.Equal("/exports/latest", saved.LastExportDirectory);
        }, configure: config =>
        {
            config.ArchiveBridgeHintSeen = true;
            config.WorkspacePageSaveDelayMs = Config.WorkspacePageSaveDelayMsMaximum;
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AReturnToTheConfirmedPageSurvivesAnInFlightWrite(bool firstWriteSucceeds)
    {
        return WithPagePreferenceHost(async host =>
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.BeforeFinalWriteIoForTests = unit =>
            {
                if (unit != "view" || !entered.TrySetResult()) return;
                release.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                if (!firstWriteSucceeds) throw new IOException("The first workspace page write failed.");
            };
            try
            {
                Task first = host.SaveLastWorkspacePageAsync(Config.LastWorkspacePageArchive);
                Task flush = host.FlushPreferencesAsync();
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Task last = host.SaveLastWorkspacePageAsync(Config.LastWorkspacePageDownloads);
                Task flushLast = host.FlushPreferencesAsync();
                release.SetResult();

                if (firstWriteSucceeds) await Task.WhenAll(first, flush, flushLast).WaitAsync(TimeSpan.FromSeconds(5));
                else await Assert.ThrowsAsync<IOException>(() => Task.WhenAll(first, flush, flushLast).WaitAsync(TimeSpan.FromSeconds(5)));
                await last.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(0, host.PreferenceWriteCounts.Failed);
                Assert.Equal(Config.LastWorkspacePageDownloads, Config.LoadConfig(host.ProfileDirectory).LastWorkspacePage);
            }
            finally
            {
                release.TrySetResult();
                host.BeforeFinalWriteIoForTests = null;
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingFlushesTheLastWorkspacePageBeforeTheDebounceExpires(bool systemShutdown)
    {
        if (!OperatingSystem.IsLinux()) return;
        string? last = null;
        RunWithShell(async (host, window) =>
        {
            NavigateWorkspaceForPreferenceTest(window, MainWindow.WorkspacePage.Archive);
            Assert.Equal(Config.LastWorkspacePageDownloads, Config.LoadConfig(host.ProfileDirectory).LastWorkspacePage);
            if (systemShutdown)
            {
                Assert.True(window.PlatformImpl!.Closing!(WindowCloseReason.OSShutdown));
                await BooruTestSupport.WaitAsync(() => host.IsProfileReleased && window.PlatformImpl == null,
                    "the system shutdown to release the profile");
            }
        }, configure: config =>
        {
            config.ArchiveBridgeHintSeen = true;
            config.WorkspacePageSaveDelayMs = Config.WorkspacePageSaveDelayMsMaximum;
            config.CloseToTray = systemShutdown;
        },
            afterShutdown: profile => last = Config.LoadConfig(profile).LastWorkspacePage);
        Assert.Equal(Config.LastWorkspacePageArchive, last);
    }

    private static void NavigateWorkspaceForPreferenceTest(MainWindow window, MainWindow.WorkspacePage page)
    {
        window.FindControl<Button>(page + "NavigationButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(page, window.SelectedPage);
    }

    [Fact]
    public void FlushEndsTheBundlingWindowAndWritesTheNewestValue()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, window) =>
        {
            await host.FlushPreferencesAsync();
            int before = host.ViewPreferenceWrites;
            _ = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/first");
            _ = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/second");
            await host.FlushPreferencesAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(before + 1, host.ViewPreferenceWrites);
            Assert.Equal("/second", Config.LoadConfig(host.ProfileDirectory).LastExportDirectory);
        });
    }

    [Fact]
    public void ClosingWithTwoOutstandingSavesKeepsTheLastValue()
    {
        if (!OperatingSystem.IsLinux()) return;
        string? last = null;
        RunWithShell(async (host, window) =>
        {
            _ = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/pending-1");
            _ = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/pending-2");
            await Task.CompletedTask;
        }, afterShutdown: profile => last = Config.LoadConfig(profile).LastExportDirectory);
        Assert.Equal("/pending-2", last);
    }

    [Fact]
    public void LiveRatesForTheHeaderNeverReadTheHistory()
    {
        var clock = new IoManualClock(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        var source = new IoFakeSource();
        using var hub = new MeowChan.Desktop.Stats.IoStatsHub(source, clock,
            new MeowChan.Desktop.Stats.IoStatsOptions { SampleIntervalMs = 1000, HistorySamples = 30, Persist = false });
        using var claim = hub.Subscribe(MeowChan.Desktop.Stats.IoStatsVisibility.Window);
        for (int second = 0; second < 60; second++)
        {
            source.Add("4chan", net: 1024 * 1024);
            clock.Advance(TimeSpan.FromSeconds(1));
            var live = hub.Live(withSeries: second % 2 == 0);
            Assert.Equal(1024d * 1024, live.Rate.NetDown);
            Assert.True(live.HasFreshSample);
        }
        Assert.Equal((60, 0), hub.ReadCounts);
        Assert.Equal(0, hub.Live(withSeries: false).Series.Count);
        Assert.Equal(hub.Snapshot().Series.Count, hub.Live(withSeries: true).Series.Count);
        Assert.Equal(1, hub.ReadCounts.History);
    }

    [Fact]
    public void HeaderSamplesWithoutTheStatisticsSegmentDoNotBuildTheHistory()
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "Shell", "MainWindow.Transfer.cs"));
        int start = source.IndexOf("private void ApplyIoSnapshot(bool force)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        string body = source[start..source.IndexOf("private void RefreshSpeedLabel()", start, StringComparison.Ordinal)];
        Assert.Contains("statistics ? hub.Snapshot() : null", body, StringComparison.Ordinal);
        Assert.Contains("hub.Live(", body, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "global.json"))) return dir.FullName;
        throw new DirectoryNotFoundException("repository root");
    }

    private static async Task WithPagePreferenceHost(Func<DesktopSessionHost, Task> body, Action<Config>? configure = null)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        Config config = new()
        {
            DownloadPath = Path.Combine(temp.Path, "downloads"), DownloadsPaused = true,
            AutomaticUpdateChecks = false, SaveUrlsOnExit = false
        };
        configure?.Invoke(config);
        config.SaveConfig(profile);
        await using DesktopSessionHost host = new(profile, [],
            updateSessionFactory: (path, settings) => new UpdateSession(path, settings, disableEnvironment: () => "1"));
        await host.StartAsync();
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
        await body(host);
    }

    // ---- shared fixture ----

    internal static void RunWithShell(Func<DesktopSessionHost, MainWindow, Task> body, Action<Config>? configure = null,
        Action<string>? afterShutdown = null, IoStatsHub? ioStats = null, IEnumerable<IImageBoard>? providers = null)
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

            await using (DesktopSessionHost host = new(profile, providers ?? [], ioStats: ioStats,
                updateSessionFactory: (path, settings) => new UpdateSession(path, settings, disableEnvironment: () => "1")))
            await using (var main = new MainWindow(host)
            {
                Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(root, "profiles.json")
            })
            {
                main.Show();
                main.PlatformImpl!.Activated?.Invoke();
                await main.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));
                await body(host, main);
            }
            afterShutdown?.Invoke(profile);
        });
    }

    internal static Task WaitIdleRowsAsync(MainWindow main) =>
        BooruTestSupport.WaitAsync(() => !main.SessionRowsApplying, "the session rows to settle");
}
