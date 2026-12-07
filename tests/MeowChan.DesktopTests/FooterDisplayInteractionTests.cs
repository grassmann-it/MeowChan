using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FooterDisplayInteractionTests
{
    [Fact]
    public async Task OlderProfilesUseDefaultsAndRestartKeepsOnlyThatProfilesChoices()
    {
        using TempDirectory profile = new();
        using TempDirectory otherProfile = new();
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"), JsonSerializer.Serialize(new
        {
            RecheckTimer = 120, FirstRunSetupVersion = 1, DownloadPath = Path.Combine(profile.Path, "media"),
        }));
        FooterDisplayPreferences defaults = new(true, true, true);
        Assert.Equal(defaults, FooterDisplayPreferences.FromConfig(Config.LoadConfig(profile.Path)));
        Assert.Equal(defaults, FooterDisplayPreferences.FromConfig(Config.LoadConfig(otherProfile.Path)));

        await using (DesktopSessionHost host = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1")))
        {
            await host.StartAsync();
            Config draft = host.Config.Clone();
            draft.ShowFooterDisk = false;
            draft.ShowTitleBarDisk = false;
            await host.SaveViewPreferencesAsync(config =>
            {
                config.ShowFooterNetwork = false;
                config.ShowFooterStatus = false;
                config.FooterStatisticsDetailed = true;
                config.FooterIoMode = nameof(FooterIoPlacement.Always);
                config.ShowTitleBarStatus = false;
                config.ShowTitleBarDownloads = false;
            });
            await host.ApplySettingsAsync(draft);
            var expected = new FooterDisplayPreferences(false, false, false, Detailed: true, IoPlacement: FooterIoPlacement.Always,
                TitleBarStatus: false, TitleBarDisk: false, TitleBarDownloads: false);
            Assert.Equal(expected,
                FooterDisplayPreferences.FromConfig(host.Config));
            Assert.Equal(expected,
                FooterDisplayPreferences.FromConfig(SettingsTransfer.CreatePortableSnapshot(host.Config)));
        }

        await using (DesktopSessionHost restarted = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1")))
        {
            await restarted.StartAsync();
            Assert.Equal(new FooterDisplayPreferences(false, false, false, Detailed: true, IoPlacement: FooterIoPlacement.Always,
                    TitleBarStatus: false, TitleBarDisk: false, TitleBarDownloads: false),
                FooterDisplayPreferences.FromConfig(restarted.Config));
            await restarted.SaveViewPreferencesAsync(config => config.ShowFooterStatus = true);
            Assert.Equal(FooterStatisticsMode.Detailed, FooterDisplayPreferences.FromConfig(restarted.Config).StatisticsMode);
        }
        Assert.Equal(defaults, FooterDisplayPreferences.FromConfig(Config.LoadConfig(otherProfile.Path)));
    }

    [Fact]
    public void FooterGesturesControlIndependentDisplaysAndPreserveChildActions() => WithWindow(async (window, session, source, clock) =>
    {
        Border navigation = Find<Border>(window, "WorkspaceNavigation");
        Border strip = Find<Border>(window, "WorkspaceStatusBar");
        TextBlock network = Find<TextBlock>(window, "FooterNetworkRate");
        TextBlock disk = Find<TextBlock>(window, "FooterDiskRate");
        Button statistics = Find<Button>(window, "WorkspaceStatisticsButton");
        Grid statisticsGroup = Find<Grid>(window, "WorkspaceStatisticsGroup");
        FooterStatisticsLine counts = Find<FooterStatisticsLine>(window, "WorkspaceCounts");
        TextBlock warning = Find<TextBlock>(window, "WorkspaceStoreWarning");
        ShrinkRowPanel row = Assert.IsType<ShrinkRowPanel>(strip.Child);
        Assert.True(navigation.Focusable); // the band is the keyboard anchor of the footer displays menu (UIX-01..05 review)
        Assert.Same(navigation, strip.GetVisualAncestors().OfType<Border>().First(border => border.Name == "WorkspaceNavigation"));
        Assert.Collection(row.Children,
            item => Assert.Same(statisticsGroup, item),
            item => Assert.Equal("UpdateNoticeButton", Assert.IsType<Button>(item).Name),
            item => Assert.Same(warning, Assert.IsType<Button>(item).Content),
            item => Assert.Same(network, item),
            item => Assert.Same(disk, item),
            item => Assert.Same(Find<TextBlock>(window, "FooterCpuUsage"), item));
        Assert.All(new[] { warning, network, disk },
            item => Assert.Same(TextTrimming.CharacterEllipsis, item.TextTrimming));
        Assert.True(statistics.IsVisible);
        Assert.False(counts.IsVisible);
        Assert.False(network.IsVisible || disk.IsVisible);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);
        Click(window, BoundsIn(statistics, window).Center, MouseButton.Right);
        AssertChecks(strip, false, false, true);
        Choose(strip, "footer.network");
        await BooruTestSupport.WaitAsync(() => network.IsVisible, "network in footer");
        Layout(window);
        Assert.True(network.Bounds.Width > 0);
        Assert.True(BoundsIn(statistics, window).Right < BoundsIn(network, window).Left);
        Assert.False(disk.IsVisible);
        Assert.Equal(IoStatsVisibility.Window, window.IoStatsClaim);
        source.Add("fixture", net: 2 * 1024 * 1024);
        clock.Advance(TimeSpan.FromSeconds(1));
        await BooruTestSupport.WaitAsync(() => network.Text?.Contains("2 MiB/s", StringComparison.Ordinal) == true, "network sample in footer");

        Point freeNavigation = FreeSpace(navigation, window);
        Assert.Equal(OperatingSystem.IsMacOS(), window.UseMacFooterContextClick);
        bool? previousMacOS = ContextClick.MacOSForTests;
        try
        {
            ContextClick.MacOSForTests = window.UseMacFooterContextClick = false;
            Click(window, freeNavigation, MouseButton.Left, RawInputModifiers.Control);
            Assert.Null(navigation.ContextMenu);
            ContextClick.MacOSForTests = window.UseMacFooterContextClick = true;
            Click(window, freeNavigation, MouseButton.Left, RawInputModifiers.Control);
            AssertChecks(navigation, true, false, true);
        }
        finally
        {
            ContextClick.MacOSForTests = previousMacOS;
            window.UseMacFooterContextClick = OperatingSystem.IsMacOS();
        }
        Choose(navigation, "footer.disk");
        await BooruTestSupport.WaitAsync(() => disk.IsVisible, "disk in footer");
        Assert.True(network.IsVisible && statistics.IsVisible);
        source.Add("fixture", diskRead: 4 * 1024 * 1024);
        clock.Advance(TimeSpan.FromSeconds(1));
        await BooruTestSupport.WaitAsync(() => disk.Text?.Contains("4 MiB/s", StringComparison.Ordinal) == true, "disk sample in footer");
        Assert.Equal(IoStatsDisplay.HeaderGraphOff, session.Config.StatsHeaderGraph);

        foreach (double width in new[] { 760d, 1400d })
        {
            BooruReviewTestPlatform.Resize(window, width);
            Rect available = BoundsIn(strip, window);
            Rect[] visible = new Control[] { statistics, network, disk }.Select(item => BoundsIn(item, window)).ToArray();
            Assert.All(visible, bounds => Assert.True(bounds.Width > 0 && available.Contains(bounds)));
            for (int index = 1; index < visible.Length; index++)
                Assert.True(visible[index - 1].Right <= visible[index].Left);
        }

        OpenWithKey(window, navigation, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        AssertChecks(navigation, true, true, true);
        Choose(navigation, "footer.status");
        await BooruTestSupport.WaitAsync(() => !statistics.IsEffectivelyVisible && !counts.IsEffectivelyVisible, "statistics hidden");
        Layout(window);
        Assert.True(network.IsVisible && disk.IsVisible);
        Assert.Equal(BoundsIn(strip, window).Left + strip.Padding.Left, BoundsIn(network, window).Left, precision: 1);
        Assert.True(navigation.Bounds.Height > 0);

        Button media = Find<Button>(window, "MediaNavigationButton");
        Point mediaCenter = BoundsIn(media, window).Center;
        Click(window, mediaCenter, MouseButton.Right);
        Assert.Null(navigation.ContextMenu);
        Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
        ContextMenu childMenu = new() { Items = { new MenuItem { Header = "Child action" } } };
        media.ContextMenu = childMenu;
        Click(window, mediaCenter, MouseButton.Right);
        Assert.True(childMenu.IsOpen);
        Assert.Null(navigation.ContextMenu);
        childMenu.Close();
        media.ContextMenu = null;
        Click(window, mediaCenter, MouseButton.Left);
        Assert.Equal(MainWindow.WorkspacePage.Media, window.SelectedPage);

        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await BooruTestSupport.WaitAsync(() => page.Grid.ItemCount == 1 && page.CanToggleFocusMode, "saved media for focus mode");
        Assert.Single(page.ShownEntries);
        page.SetFocusMode(true, announce: false);
        Layout(window);
        Assert.False(strip.IsVisible || navigation.IsVisible);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);
        page.SetFocusMode(false, announce: false);
        Layout(window);
        Assert.True(strip.IsVisible && navigation.IsVisible);
        Assert.Equal(IoStatsVisibility.Window, window.IoStatsClaim);

        var unavailable = new GalleryEntryKey(new(new ResourceId("offline", "gallery", "1"), session.ProfileDirectory, "missing"), null, null);
        await window.OpenMediaGalleryAsync(Array.Empty<GalleryEntry>(), unavailable);
        Layout(window);
        Assert.True(Find<ContentControl>(window, "GalleryHost").IsVisible);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);
        Click(window, FreeSpace(navigation, window), MouseButton.Right);
        Assert.Null(navigation.ContextMenu);
    }, seedMedia: true, titleBarStatus: false);

    [Fact]
    public void EmptyFooterCanBeReopenedInEveryLanguageAndResetThroughSettings() => WithWindow(async (window, session, _, _) =>
    {
        Border navigation = Find<Border>(window, "WorkspaceNavigation");
        Border strip = Find<Border>(window, "WorkspaceStatusBar");
        Grid root = Find<Grid>(window, "WorkspaceRoot");
        OpenWithKey(window, navigation, Key.Apps, PhysicalKey.ContextMenu);
        Choose(navigation, "footer.status");
        await BooruTestSupport.WaitAsync(() => !strip.IsVisible, "empty strip collapsed");
        Layout(window);
        // UIX-12: one band row; the collapsed status strip leaves no row behind.
        Assert.Equal(3, root.RowDefinitions.Count);
        Assert.Equal(WorkspaceMetrics.FooterBandHeight, root.RowDefinitions[2].ActualHeight);
        Assert.True(navigation.Bounds.Height > 0);
        Assert.Equal(new FooterDisplayPreferences(false, false, false, TitleBarStatus: false), FooterDisplayPreferences.FromConfig(Config.LoadConfig(session.ProfileDirectory)));

        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(code);
            Layout(window);
            Assert.Equal(code, Texts.Language);
            OpenWithKey(window, navigation, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            AssertChecks(navigation, false, false, false);
            Assert.Equal(Texts.T("settings.footer.displays"), AutomationProperties.GetName(navigation.ContextMenu!));
            Assert.Equal(new[] { IoStatsDisplay.NetworkTitle(), IoStatsDisplay.DiskTitle(), Texts.T("settings.footer.statistics"),
                    Texts.T("settings.footer.iconsOnly"), Texts.T("settings.footer.io") },
                navigation.ContextMenu!.Items.OfType<MenuItem>().Select(item => item.Header?.ToString()));
            navigation.ContextMenu!.Close();
            Layout(window);
        }
        Texts.SetLanguage("en");

        // With the status display disabled, a failed preference write still reaches
        // the shell's regular error UI and leaves the confirmed choice in place.
        session.BeforeFinalWriteIoForTests = unit =>
        {
            if (unit == "view") throw new IOException("Footer preference fixture");
        };
        try
        {
            Click(window, FreeSpace(navigation, window), MouseButton.Right);
            Choose(navigation, "footer.status");
            Control banner = Find<Control>(window, "ShellActionErrorBanner");
            await BooruTestSupport.WaitAsync(() => banner.IsVisible, "footer preference error banner");
            Assert.False(strip.IsVisible);
        }
        finally { session.BeforeFinalWriteIoForTests = null; }

        Find<Button>(window, "SettingsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SettingsEditor editor = window.SettingsEditor;
        Assert.True(window.SettingsPageVisible);
        Assert.Equal("Off", editor.SelectedFooterStatistics!.Value);
        Assert.False(editor.ShowTitleBarStatus);
        editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
        Assert.Equal("Compact", editor.SelectedFooterStatistics!.Value);
        Assert.True(editor.ShowFooterNetwork && editor.ShowFooterDisk);
        Assert.True(editor.ShowTitleBarStatus);
        Assert.Equal("Auto", editor.SelectedFooterIo!.Value);
        Find<Button>(editor, "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => session.Config.ShowFooterStatus && strip.IsVisible && !editor.IsBusy, "reset footer displays saved");
        Assert.Equal(new FooterDisplayPreferences(true, true, true), FooterDisplayPreferences.FromConfig(Config.LoadConfig(session.ProfileDirectory)));
    }, titleBarStatus: false);

    [Fact]
    public void AutoFollowsTheVisibleHeaderAndExplicitPlacementSurvivesSaving() => WithWindow(async (window, session, _, _) =>
    {
        Button header = Find<Button>(window, "TransferSpeed");
        TextBlock network = Find<TextBlock>(window, "FooterNetworkRate");
        TextBlock disk = Find<TextBlock>(window, "FooterDiskRate");

        BooruReviewTestPlatform.Resize(window, 1920);
        AssertRates(headerShown: true, footerShown: false);
        Find<StackPanel>(window, "ContinueReadingGroup").IsVisible = true;
        BooruReviewTestPlatform.Resize(window, 800);
        AssertRates(headerShown: false, footerShown: true);
        BooruReviewTestPlatform.Resize(window, 1920);
        AssertRates(headerShown: true, footerShown: false);

        Find<Button>(window, "SettingsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SettingsEditor editor = window.SettingsEditor;
        ComboBox placement = Find<ComboBox>(editor, "FooterIoInput");
        Assert.Equal(0, placement.SelectedIndex);
        editor.StatsHeaderMonitorShown = false;
        await SaveAsync("Auto");
        AssertRates(headerShown: false, footerShown: true);

        placement.SelectedIndex = 2;
        await SaveAsync("Off");
        AssertRates(headerShown: false, footerShown: false);
        Assert.Equal(IoStatsVisibility.None, window.IoStatsClaim);

        placement.SelectedIndex = 1;
        editor.StatsHeaderMonitorShown = true;
        await SaveAsync("Always");
        AssertRates(headerShown: true, footerShown: true);
        Assert.Equal("Always", Config.LoadConfig(session.ProfileDirectory).FooterIoMode);
        editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
        Assert.Equal("Auto", editor.SelectedFooterIo!.Value);
        editor.CancelChanges();
        Assert.Equal("Always", editor.SelectedFooterIo!.Value);

        async Task SaveAsync(string desired)
        {
            Find<Button>(editor, "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => !editor.IsBusy && session.Config.FooterIoMode == desired
                && !editor.HasUnsavedChanges, "footer placement saved");
            Layout(window);
        }

        void AssertRates(bool headerShown, bool footerShown)
        {
            Layout(window);
            Assert.Equal(headerShown, header.IsEffectivelyVisible);
            Assert.Equal(footerShown, network.IsEffectivelyVisible);
            Assert.Equal(footerShown, disk.IsEffectivelyVisible);
        }
    }, footerRates: true, headerGraph: IoStatsDisplay.HeaderGraphText);

    [Fact]
    public void TheTitleBarSwitchUsesTheSettingsDraftAndUpdatesTheFooterOnSave() => WithWindow(async (window, session, _, _) =>
    {
        Border strip = Find<Border>(window, "WorkspaceStatusBar");
        Assert.False(strip.IsVisible);
        Find<Button>(window, "SettingsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SettingsEditor editor = window.SettingsEditor;
        ToggleSwitch input = Find<ToggleSwitch>(editor, "ShowTitleBarStatusInput");
        Assert.True(input.IsChecked == true);
        Assert.Equal(Texts.T("settings.titleBar.status"), AutomationProperties.GetName(input));

        input.IsChecked = false;
        Assert.True(editor.HasUnsavedChanges);
        Assert.True(session.Config.ShowTitleBarStatus);
        Assert.False(strip.IsVisible);
        editor.CancelChanges();
        Assert.True(input.IsChecked == true);

        input.IsChecked = false;
        Find<Button>(editor, "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !session.Config.ShowTitleBarStatus && strip.IsEffectivelyVisible
            && !editor.IsBusy, "title bar status setting saved");
        Assert.False(Config.LoadConfig(session.ProfileDirectory).ShowTitleBarStatus);
    });

    [Fact]
    public void TheGraphCanStayVisibleWithBothRatePairsOff()
    {
        Config config = new() { ShowTitleBarNetwork = false, ShowTitleBarDisk = false };
        var layout = MainWindow.ResolveTitleBarLayout(config, 1600);
        Assert.False(layout.Hidden || layout.NetValue || layout.DiskValue);
        Assert.True(layout.NetGraph && layout.DiskGraph);
        Assert.Equal(HeaderMonitorFit.ButtonPadding + 2 * HeaderMonitorFit.BlockGraphWidth + HeaderMonitorFit.BlockGap,
            HeaderMonitorFit.Width(layout, 0, 0, 0, 0, 0));
        config.ShowTitleBarGraph = false;
        Assert.True(MainWindow.ResolveTitleBarLayout(config, 1600).Hidden);
    }

    [Fact]
    public void TheTitleBarMenuAndAppearanceShareFiveIndependentSwitches() => WithWindow(async (window, session, _, _) =>
    {
        BooruReviewTestPlatform.Resize(window, 1700);
        Layout(window);
        Button downloads = Find<Button>(window, "TitleBarActiveDownloads");
        Button problems = Find<Button>(window, "TitleBarProblems");
        StackPanel monitor = Find<StackPanel>(window, "TitleBarMonitor");
        Click(window, BoundsIn(downloads, window).Center, MouseButton.Right);
        Assert.True(monitor.ContextMenu?.IsOpen);
        MenuItem[] switches = monitor.ContextMenu!.Items.OfType<MenuItem>()
            .Where(item => item.ToggleType == MenuItemToggleType.CheckBox).ToArray();
        Assert.Equal(new[] { "Graph", "Network rates", "Disk rates", "Active downloads", "Problems" }, switches.Select(item => item.Header as string));
        Assert.All(switches, item => Assert.True(item.IsChecked));
        Choose(monitor, "header.io.show.downloads");
        await BooruTestSupport.WaitAsync(() => !session.Config.ShowTitleBarDownloads && !downloads.IsVisible,
            "downloads hidden from the title bar menu");
        Assert.True(problems.IsEffectivelyVisible && Find<Button>(window, "TransferSpeed").IsEffectivelyVisible);

        Find<Button>(window, "SettingsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SettingsEditor editor = window.SettingsEditor;
        ToggleSwitch downloadsInput = Find<ToggleSwitch>(editor, "ShowTitleBarDownloadsInput");
        Assert.False(downloadsInput.IsChecked);
        downloadsInput.IsChecked = true;
        Find<ToggleSwitch>(editor, "ShowTitleBarGraphInput").IsChecked = false;
        Find<ToggleSwitch>(editor, "ShowTitleBarDiskInput").IsChecked = false;
        Find<Button>(editor, "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !editor.IsBusy && downloads.IsVisible
            && !Find<Control>(window, "TransferSpeedGraph").IsVisible && !Find<Control>(window, "TransferDiskText").IsVisible,
            "title bar switches saved in Appearance");
        Assert.True(Find<Control>(window, "TransferSpeedText").IsEffectivelyVisible);
        Config persisted = Config.LoadConfig(session.ProfileDirectory);
        Assert.False(persisted.ShowTitleBarGraph || persisted.ShowTitleBarDisk);
        Assert.True(persisted.ShowTitleBarDownloads && persisted.ShowTitleBarNetwork && persisted.ShowTitleBarProblems);
        Click(window, BoundsIn(problems, window).Center, MouseButton.Right);
        Assert.True(monitor.ContextMenu?.IsOpen);
        Assert.Equal(new[] { false, true, false, true, true }, monitor.ContextMenu!.Items.OfType<MenuItem>()
            .Where(item => item.ToggleType == MenuItemToggleType.CheckBox).Select(item => item.IsChecked));
        window.HeaderIoMenuHost!.Close();
    }, headerGraph: IoStatsDisplay.HeaderGraphNetworkAndDisk);

    [Fact]
    public void DetailedStatisticsAreSavedThroughSettingsAndSurviveLanguageAndQuickMenuChanges() => WithWindow(async (window, session, _, _) =>
    {
        Find<Button>(window, "SettingsNavigationButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SettingsEditor editor = window.SettingsEditor;
        ComboBox choice = Find<ComboBox>(editor, "FooterStatisticsInput");
        Assert.Equal(1, choice.SelectedIndex);
        choice.SelectedIndex = 2;
        Texts.SetLanguage("de");
        Layout(window);
        Assert.Equal("Ausführlich", editor.SelectedFooterStatistics!.Label);
        Assert.Equal(2, choice.SelectedIndex);
        Assert.True(editor.HasUnsavedChanges);

        Find<Button>(editor, "SaveSettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => session.Config.FooterStatisticsDetailed && !editor.IsBusy, "detailed statistics saved");
        Assert.Equal(FooterStatisticsMode.Detailed, FooterDisplayPreferences.FromConfig(Config.LoadConfig(session.ProfileDirectory)).StatisticsMode);

        Border navigation = Find<Border>(window, "WorkspaceNavigation");
        Button statistics = Find<Button>(window, "WorkspaceStatisticsButton");
        OpenWithKey(window, navigation, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Choose(navigation, "footer.status");
        await BooruTestSupport.WaitAsync(() => !statistics.IsEffectivelyVisible, "statistics turned off");

        OpenWithKey(window, navigation, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Choose(navigation, "footer.status");
        await BooruTestSupport.WaitAsync(() => statistics.IsEffectivelyVisible, "statistics restored");
        Assert.Equal(FooterStatisticsMode.Detailed, FooterDisplayPreferences.FromConfig(session.Config).StatisticsMode);
    }, titleBarStatus: false);

    [Fact]
    public void AChangedFooterDisplayPlansTheNavigationOnce() => WithWindow((window, session, _, _) =>
    {
        Border strip = Find<Border>(window, "WorkspaceStatusBar");
        Assert.True(strip.IsVisible); // the status lines are on and nothing else fills the strip
        // Review of 6.12.2026 (UIX-12): a change of the status strip's visibility planned the footer twice, each time
        // measuring the localized buttons. ApplyFooterDisplayPreferences plans once for the whole change; the strip only
        // updates its visibility for this caller (UpdateFooterStatusStrip replans by itself for every other caller).
        foreach (bool status in new[] { false, true })
        {
            int plans = window.PageNavigationPlans;
            session.Config.ShowFooterStatus = status;
            window.ApplyFooterDisplayPreferences();
            Assert.Equal(plans + 1, window.PageNavigationPlans);
            Layout(window);
            Assert.Equal(status, strip.IsVisible);
        }
        // A change that keeps the strip visible (a rate display beside the status lines) is planned once as well.
        int before = window.PageNavigationPlans;
        session.Config.ShowFooterNetwork = true;
        window.ApplyFooterDisplayPreferences();
        Assert.Equal(before + 1, window.PageNavigationPlans);
        Assert.True(Find<TextBlock>(window, "FooterNetworkRate").IsVisible);
        return Task.CompletedTask;
    }, titleBarStatus: false);

    private static void WithWindow(Func<MainWindow, DesktopSessionHost, IoFakeSource, IoManualClock, Task> test, bool seedMedia = false,
        bool footerRates = false, string headerGraph = IoStatsDisplay.HeaderGraphOff, bool titleBarStatus = true) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"), Language = "en", WorkspaceMode = "Advanced",
                FirstRunSetupVersion = 1, WindowWidth = 1400, WindowHeight = 740, Animations = "Off",
                StatsHeaderGraph = headerGraph, StatsTrayTooltip = false, StatsTrayMenu = false,
                ShowFooterNetwork = footerRates, ShowFooterDisk = footerRates,
                ShowTitleBarStatus = titleBarStatus,
                StatsSampleIntervalMs = 1000, ShowErrorNotifications = false,
                ShortcutBindings = new ShortcutBindingsSection().Set("menu.context-open", [ShortcutGesture.Parse("Alt+F10")])
            }.SaveConfig(profile.Path);
            try { BooruComponentDispatcher.Wait(Exercise()); }
            finally { Texts.Initialize(); Texts.SetLanguage("en"); }

            async Task Exercise()
            {
                // Media focus requires the header, which the empty library hides.
                using var media = seedMedia ? await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false) : null;
                if (media is not null)
                    await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(media));

                IoManualClock clock = new(DateTimeOffset.UnixEpoch);
                IoFakeSource source = new();
                using IoStatsHub hub = new(source, clock);
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"), ioStats: hub);
                await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask;
                Assert.True(session.State == DesktopSessionState.Ready, session.StartupError);
                Layout(window);
                await test(window, session, source, clock);
            }
        });

    private static void OpenWithKey(Window window, Control anchor, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Assert.True(anchor.Focus(NavigationMethod.Tab));
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
        Layout(window);
        Assert.True(anchor.ContextMenu?.IsOpen);
    }

    private static void AssertChecks(Control anchor, params bool[] states)
    {
        Assert.True(anchor.ContextMenu?.IsOpen);
        MenuItem[] entries = anchor.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        MenuItem placement = Assert.Single(entries, item => Equals(item.Tag, "footer.io"));
        MenuItem[] choices = placement.Items.OfType<MenuItem>().ToArray();
        Assert.Equal(new[] { "footer.io.Auto", "footer.io.Always", "footer.io.Off" }, choices.Select(item => item.Tag as string));
        Assert.All(choices, choice => Assert.Equal(MenuItemToggleType.Radio, choice.ToggleType));
        MenuItem[] items = entries.Where(item => !ReferenceEquals(item, placement)).ToArray();
        Assert.All(items, item => Assert.Equal(MenuItemToggleType.CheckBox, item.ToggleType));
        Assert.Equal(new[] { "footer.network", "footer.disk", "footer.status", "footer.iconsOnly" }, items.Select(item => item.Tag as string));
        // The fourth entry is the UIX-12 icons-only choice; these tests keep it off unless they pass it explicitly.
        bool[] expected = states.Length == 4 ? states : states.Append(false).ToArray();
        Assert.Equal(expected, items.Select(item => item.IsChecked));
        MenuIconAudit.Verify("footer-displays", entries);
    }

    private static void Choose(Control anchor, string id)
    {
        MenuItem item = Assert.Single(anchor.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));
        TopLevel top = TopLevel.GetTopLevel(item)!;
        Click(top, BoundsIn(item, top).Center, MouseButton.Left);
    }

    // The status strip owns the left end of the band, so the navigation's free spot is the padding at its right end.
    private static Point FreeSpace(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Name == "WorkspaceNavigation" ? control.Bounds.Width - 6 : 6, control.Bounds.Height / 2), window)!.Value;

    private static Rect BoundsIn(Control control, Visual root) =>
        new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static T Find<T>(Control parent, string name) where T : Control => parent.FindControl<T>(name)!;

    private static void Click(TopLevel top, Point point, MouseButton button, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        top.MouseDown(point, button, modifiers);
        top.MouseUp(point, button, modifiers);
        Layout(top);
    }

    private static void Layout(TopLevel top)
    {
        Dispatcher.UIThread.RunJobs();
        top.UpdateLayout();
    }
}
