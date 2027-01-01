using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsDetailsDockTests
{
    [Theory]
    [InlineData(1920)]
    [InlineData(640)]
    public void AltVOpensDownloadsViewFromTheFocusedIntake(int width) => RunWithGrid(fixture =>
    {
        Open(fixture, width, 900);
        Control intake = fixture.Find<Control>("UrlInput");
        Assert.True(intake.Focus());
        bool mac = OperatingSystem.IsMacOS();
        RawInputModifiers view = mac ? RawInputModifiers.Control | RawInputModifiers.Meta : RawInputModifiers.Alt;
        fixture.Window.KeyPress(Key.V, view, PhysicalKey.V, null);
        fixture.Window.KeyRelease(Key.V, view, PhysicalKey.V, null);
        fixture.Layout();
        Assert.True(fixture.Window.DownloadsView.IsOpen);
        Assert.NotNull(fixture.Window.DownloadsView.Flyout.Target);
        Press(fixture.Window.DownloadsView.Surface, Key.V, mac ? KeyModifiers.Control | KeyModifiers.Meta : KeyModifiers.Alt);
        Assert.False(fixture.Window.DownloadsView.IsOpen);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1380, ThreadPreviewPlacement.Right, 1)]
    [InlineData(1920, ThreadPreviewPlacement.Bottom, 0)]
    public void ReadReturnsWhenSwitchingFromWatcherDetailsToThreadDetails(int width, ThreadPreviewPlacement placement, int actionRow)
        => RunWithGrid(fixture =>
    {
        fixture.Window.SessionHost.Config.ThreadPreviewPlacement = placement;
        Open(fixture, width, 1040);
        Assert.Equal(actionRow, Grid.GetRow(fixture.Find<ActionLabelRow>("InspectorActionRow")));
        Button read = fixture.Find<Button>("InspectorReadPosts");
        Assert.True(read.IsEffectivelyVisible && read.IsEnabled);

        var watcherMode = typeof(MainWindow).GetMethod("SetWatcherInspectorMode",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        watcherMode.Invoke(fixture.Window, [true]);
        Assert.False(read.IsVisible);

        watcherMode.Invoke(fixture.Window, [false]);
        fixture.CallWindow("RefreshWorkspaceInspector");
        fixture.Layout();
        Assert.True(read.IsEffectivelyVisible && read.IsEnabled);
        Assert.Equal(actionRow, Grid.GetRow(fixture.Find<ActionLabelRow>("InspectorActionRow")));
        ContextGestures.Click(read);
        Assert.True(fixture.Window.ArchivePage.IsLargeReader);
        return Task.CompletedTask;
    });

    [Fact]
    public void WideDownloadsUsesPageWidthAndKeepsTheNarrowChoice() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        Config config = window.SessionHost.Config;
        Grid page = fixture.Find<Grid>("WorkspaceContentGrid");
        Border inspector = fixture.Find<Border>("WorkspaceInspector");
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
        fixture.ShowThreads([Thread(1, directory: "downloads")], 1);
        fixture.Select(1);
        fixture.Layout();
        if (inspector.IsVisible) fixture.CallWindow("ToggleWorkspaceDetails");
        Assert.True(fixture.Find<Control>("UrlInput").Focus());
        var focus = window.FocusManager?.GetFocusedElement();
        object? selection = fixture.Threads.SelectedItem;
        At(1599, false);
        At(1600, true);
        Assert.Same(focus, window.FocusManager?.GetFocusedElement());
        Assert.Same(selection, fixture.Threads.SelectedItem);
        At(1568, true);
        At(1567, false);
        At(1600, true);
        Click(fixture.Find<Button>("InspectorCloseButton"));
        fixture.Layout();
        Assert.False(inspector.IsVisible);
        await window.SessionHost.FlushPreferencesAsync();
        Assert.True(Config.LoadConfig(window.SessionHost.ProfileDirectory).DownloadsInspectorClosedWide);
        At(1567, false);
        At(1600, false);
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
        fixture.CallWindow("UpdateWorkspaceLayout");
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Assert.True(inspector.IsVisible);
        Assert.Equal(2, Grid.GetRow(inspector));
        Assert.False(config.DownloadsInspectorClosedWide);
        fixture.CallWindow("ToggleWorkspaceDetails");
        At(1700, false);
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        fixture.CallWindow("UpdateWorkspaceLayout");
        fixture.Layout();
        Assert.True(inspector.IsVisible);
        At(1567, false);

        void At(int width, bool open)
        {
            window.PlatformImpl!.Resize(new Size(width + window.Bounds.Width - page.Bounds.Width, 900), WindowResizeReason.Application);
            fixture.Layout();
            fixture.Layout();
            Assert.Equal(width, page.Bounds.Width, 0);
            Assert.Equal(open, inspector.IsVisible);
        }
    });

    [Fact]
    public void DockGeometryAndToolbarSettleAcrossWidths() => RunWithGrid(fixture =>
    {
        using DockLayoutCycleProbe cycles = new();
        MainWindow window = fixture.Window;
        window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
        // Open the narrow session explicitly before crossing into the independent wide choice.
        Open(fixture, 1380, 900);
        Assert.True(fixture.Find<Border>("WorkspaceInspector").IsEffectivelyVisible);
        window.PlatformImpl!.Resize(new Size(1920, 900), WindowResizeReason.Application);
        fixture.Layout();
        fixture.Layout();
        ActionToolBar bar = fixture.Find<ActionToolBar>("WorkspaceListActions");
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        Grid host = fixture.Find<Grid>("WorkspaceContentGrid");
        Button close = fixture.Find<Button>("InspectorCloseButton");
        int detaches = 0;
        panel.DetachedFromVisualTree += (_, _) => detaches++;
        Assert.True(close.Focus(NavigationMethod.Tab));
        foreach (int width in new[] { 1920, 950, 640, 360, 1920 })
        {
            CheckLayout(() => window.PlatformImpl!.Resize(new Size(width, 900), WindowResizeReason.User), $"resize to {width}");
            Assert.Equal(width, window.Bounds.Width, 0);
            Assert.True(panel.IsEffectivelyVisible);
            Assert.Same(host, panel.GetVisualParent());
            Assert.Equal(width < ThreadPreviewRules.NarrowWidth ? 2 : 0, Grid.GetRow(panel));
            Assert.True(close.IsFocused);
            Assert.Equal(0, detaches);
            CheckLayout(() => fixture.CallWindow("ToggleWorkspaceDetails"), $"close at {width}");
            Assert.False(panel.IsEffectivelyVisible);
            CheckLayout(() => fixture.CallWindow("OpenWorkspaceDetails"), $"open at {width}");
            Assert.True(panel.IsEffectivelyVisible);
            Assert.True(close.Focus(NavigationMethod.Tab));
        }
        return Task.CompletedTask;

        void CheckLayout(Action change, string operation)
        {
            int before = bar.DirectHost!.FitPassCount;
            change();
            fixture.Layout();
            fixture.Layout();
            cycles.AssertNoCycles($"Downloads {operation}");
            // Moving the inspector changes the header slot, so both widths can need a fit and a metrics correction.
            DockLayoutCycleProbe.AssertToolbarFit(bar, before, $"Downloads {operation}", maximum: 4);
            int settled = bar.DirectHost.FitPassCount;
            fixture.Layout();
            DockLayoutCycleProbe.AssertToolbarFit(bar, settled, $"Downloads {operation} after settling", maximum: 0);
            cycles.AssertNoCycles($"Downloads {operation} after settling");
        }
    });

    [Fact]
    public void DownloadsHeaderDropsUseTheSamePositionsAsTheMenuAndKeepThePanelMounted() => RunWithGrid(fixture =>
    {
        using DockLayoutCycleProbe cycles = new();
        Open(fixture, 1920, 1000);
        fixture.SelectInspectorTab("InspectorInfoTab");
        var window = fixture.Window;
        var panel = fixture.Find<Border>("WorkspaceInspector");
        var host = fixture.Find<Grid>("WorkspaceContentGrid");
        var workspace = fixture.Find<Grid>("WorkspaceBody");
        var header = fixture.Find<Grid>("InspectorHeader");
        var favorite = fixture.Find<Control>("InspectorThreadFavorite");
        var close = fixture.Find<Button>("InspectorCloseButton");
        int detachments = 0;
        panel.DetachedFromVisualTree += (_, _) => detachments++;
        Assert.True(close.Focus(NavigationMethod.Tab));

        Drag(PanelDragEdge.Bottom, cancel: true);
        Assert.Equal(0, Grid.GetRow(panel));
        Assert.True(close.IsFocused);
        Drag(PanelDragEdge.Top);
        Assert.Equal(ThreadPreviewPlacement.Top, window.SessionHost.Config.ThreadPreviewPlacement);
        var results = fixture.Find<Control>("DownloadsPanel");
        var tools = fixture.Find<Control>("DownloadsResultsHeader");
        var detailsGrip = fixture.Find<PanelResizeGrip>("DownloadsDetailsGrip");
        var resultsBody = fixture.Find<Control>("ThreadsResultPanel");
        double Top(Control control) => control.TranslatePoint(default, workspace)!.Value.Y;
        // Top means the top of the page: intake, tabs, toolbar and table follow undivided below the grip.
        var intake = fixture.Find<Control>("DownloadsIntakeSection");
        Assert.InRange(Top(panel), -1, 1);
        Assert.True(Top(panel) + panel.Bounds.Height <= Top(detailsGrip) + 1);
        Assert.True(Top(detailsGrip) + detailsGrip.Bounds.Height <= Top(intake) + 1);
        Assert.True(Top(intake) < Top(results));
        Assert.True(Top(tools) + tools.Bounds.Height <= Top(resultsBody) + 1);
        double tableRow = fixture.Find<DataGrid>("ThreadsDataGrid").RowHeight;
        if (double.IsFinite(tableRow)) Assert.True(resultsBody.Bounds.Height >= 3 * tableRow);
        Assert.True(close.IsFocused);
        Drag(PanelDragEdge.Bottom);
        Assert.Equal(2, Grid.GetRow(panel));
        Assert.True(close.IsFocused);
        Drag(PanelDragEdge.Left);
        Assert.Equal(0, Grid.GetRow(panel));
        Assert.Equal(0, Grid.GetColumn(panel));
        Assert.True(close.IsFocused);
        Drag(PanelDragEdge.Right);
        Assert.Equal(0, Grid.GetRow(panel));
        Assert.Equal(2, Grid.GetColumn(panel));
        Assert.True(close.IsFocused);
        Assert.Equal(0, detachments);
        Assert.Same(host, panel.GetVisualParent());
        Assert.Same(fixture.Find<TabItem>("InspectorInfoTab"), fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
        Assert.Equal(6L, Assert.Single(window.SelectedThreadsForTests()).WatchId);
        ShortcutBindingsSection savedBindings = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(savedBindings.Set(MediaPanelKeys.PlacementBottomCommandId, [ShortcutGesture.Parse("Ctrl+Shift+F8")]));
            Press(close, Key.F8, KeyModifiers.Control | KeyModifiers.Shift);
            fixture.Layout();
            Assert.Equal(ThreadPreviewPlacement.Bottom, window.SessionHost.Config.ThreadPreviewPlacement);
            Assert.Equal(2, Grid.GetRow(panel));
            Assert.True(close.IsFocused);
        }
        finally { ShortcutService.Publish(savedBindings); }
        cycles.AssertNoCycles("Downloads header drag");
        return Task.CompletedTask;

        void Drag(PanelDragEdge edge, bool cancel = false)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            fixture.Layout();
            ContextGestures.CommitRender(window); // InputHitTest reads the compositor frame, which the layout above has not reached yet
            double dragX = favorite.IsEffectivelyVisible && favorite.TranslatePoint(default, header) is { } favoriteAt
                ? favoriteAt.X + favorite.Bounds.Width + favorite.Margin.Right / 2 : 2;
            Point start = Assert.IsType<Point>(header.TranslatePoint(new Point(dragX, 2), window));
            Point target = Assert.IsType<Point>(workspace.TranslatePoint(PanelDragZones.ZoneBounds(workspace.Bounds.Size, edge).Center, window));
            Visual hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(start));
            Assert.Contains(header, hit.GetSelfAndVisualAncestors());
            Assert.Null(WorkspaceDrag.Part<Button>(hit, header));
            window.MouseMove(start);
            Assert.Null(ToolTip.GetTip(header));
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(target, RawInputModifiers.LeftMouseButton);
            fixture.Layout();
            PanelDragZones zones = Assert.Single(workspace.Children.OfType<PanelDragZones>());
            Assert.True(zones.IsVisible);
            Assert.NotNull(ToolTip.GetTip(header));
            Assert.True(zones.Zone(PanelDragEdge.Left).IsVisible);
            Assert.Contains("workspace-drop-target", zones.Zone(edge).Classes);
            if (cancel) Press(close, Key.Escape);
            window.MouseUp(target, MouseButton.Left);
            fixture.Layout();
            Assert.False(zones.IsVisible);
            Assert.Null(ToolTip.GetTip(header));
        }
    });

    [Fact]
    public void DownloadsDockMenuAndViewSharePlacementAndLock() => RunWithGrid(async fixture =>
    {
        Open(fixture, 1920, 1000);
        var window = fixture.Window;
        var config = window.SessionHost.Config;
        Assert.False(config.DownloadsPanelDrag);
        var panel = fixture.Find<Border>("WorkspaceInspector");
        var button = fixture.Find<Button>("DownloadsDockLayoutButton");
        Flyout flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        fixture.Layout();
        var menu = Assert.IsType<LayoutMenuPanel>(Assert.IsType<ScrollViewer>(flyout.Content).Content);
        Assert.Equal(new[] { MediaPanelKeys.PlacementLeftCommandId, MediaPanelKeys.PlacementRightCommandId, MediaPanelKeys.PlacementTopCommandId, MediaPanelKeys.PlacementBottomCommandId, MediaPanelKeys.PlacementAutoCommandId },
            menu.Model!.Interactive.Where(row => row.CommandId != null).Select(row => row.CommandId));
        Assert.True(menu.ButtonOf(MediaLayoutMenu.PanelSideRightId)!.Focus(NavigationMethod.Tab));
        Press(menu.ButtonOf(MediaLayoutMenu.PanelSideRightId)!, Key.Down);
        Assert.True(menu.ButtonOf(MediaLayoutMenu.PanelPlacementTopId)!.IsFocused);
        Press(menu.ButtonOf(MediaLayoutMenu.PanelPlacementTopId)!, Key.Down);
        Assert.True(menu.ButtonOf(MediaLayoutMenu.PanelPlacementBottomId)!.IsFocused);

        Click(menu.ButtonOf(MediaLayoutMenu.PanelSideLeftId)!);
        fixture.Layout();
        Assert.Equal(0, Grid.GetColumn(panel));
        Assert.Equal(2, Grid.GetColumn(fixture.Find<Grid>("DownloadsListColumn")));
        await window.SessionHost.FlushPreferencesAsync();
        Assert.Equal(ThreadPreviewPlacement.Left, Config.LoadConfig(config.ProfileDirectory!).ThreadPreviewPlacement);

        Click(menu.ButtonOf(MediaLayoutMenu.PanelPlacementBottomId)!);
        fixture.Layout();
        Assert.Equal(2, Grid.GetRow(panel));
        Assert.Null(menu.ButtonOf("detail.dock.drag"));
        Assert.False(config.DownloadsPanelDrag);
        Assert.Null(fixture.Find<Grid>("InspectorHeader").Cursor);
        Click(menu.ButtonOf(MediaLayoutMenu.LockId)!);
        fixture.Layout();

        Button dockRight = menu.ButtonOf(MediaLayoutMenu.PanelSideRightId)!;
        Assert.False(dockRight.IsEnabled);
        Assert.Equal(32, dockRight.Bounds.Height, 0.5);
        Assert.Equal(Texts.T("media.layout.dockRight"), AutomationProperties.GetName(dockRight));
        Assert.True(window.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "DownloadsDockLayoutLock").IsVisible);
        Assert.True(Assert.IsType<ToggleButton>(menu.ButtonOf(MediaLayoutMenu.LockId)).IsChecked);
        Assert.Null(menu.ButtonOf(MediaLayoutMenu.ResetId));
        Assert.True(window.DownloadsView.Model.Reset.Enabled); // the table columns can still be reset
        Assert.False(window.TryRunDownloadsDockPlacement(MediaPanelKeys.PlacementRightCommandId));
        Assert.False(fixture.Find<PanelResizeGrip>("DownloadsDetailsGrip").IsEnabled);
        Assert.False(fixture.Find<GridSplitter>("WorkspaceInspectorSplitter").IsEnabled);
        Assert.False(fixture.Find<PanelResizeGrip>("InspectorSplitGrip").IsEnabled);
        Assert.False(fixture.Find<PanelResizeGrip>("InspectorMediaStageGrip").IsEnabled);
        await window.SessionHost.FlushPreferencesAsync();
        Config saved = Config.LoadConfig(config.ProfileDirectory!);
        Assert.True(saved.DownloadsLayoutLocked);
        Assert.False(saved.DownloadsPanelDrag);
        Assert.Equal(ThreadPreviewPlacement.Bottom, saved.ThreadPreviewPlacement);

        Click(menu.ButtonOf(MediaLayoutMenu.LockId)!);
        await window.SessionHost.SaveViewPreferencesAsync(current =>
        {
            current.DownloadsDetailsDockSize = DetailsDockSize.Custom;
            current.DownloadsDetailsDockHeight = 420;
            current.DownloadsDetailsListRows = 5;
            current.InspectorStageBottomPercent = 65;
        });
        Click(menu.ButtonOf(ViewFlyout.MoreId)!);
        fixture.Layout();
        await BooruTestSupport.WaitAsync(() => window.DownloadsView.IsOpen, "More view options opens Downloads View");
        Assert.Same(fixture.Find<Button>("DownloadsColumnsButton"), window.DownloadsView.Flyout.Target);
        Click(Assert.IsType<Button>(window.DownloadsView.EditorOf(MediaLayoutMenu.ResetId)));
        fixture.Layout();
        Assert.False(window.DownloadsView.IsOpen);
        await window.SessionHost.FlushPreferencesAsync();
        saved = Config.LoadConfig(config.ProfileDirectory!);
        Assert.False(saved.DownloadsLayoutLocked);
        Assert.True(saved.DownloadsPanelDrag);
        Assert.Equal(ThreadPreviewPlacement.Auto, saved.ThreadPreviewPlacement);
        Assert.Equal(DetailsDockSize.Half, saved.DownloadsDetailsDockSize);
        Assert.Equal(Config.DownloadsDetailsDockHeightDefault, saved.DownloadsDetailsDockHeight);
        Assert.Equal(Config.DownloadsDetailsListRowsDefault, saved.DownloadsDetailsListRows);
        Assert.Equal(Config.InspectorStageBottomPercentDefault, saved.InspectorStageBottomPercent);
        Assert.Equal(0, Grid.GetRow(panel));
    }, seed: path =>
    {
        // The header cursor is initialized when the window is attached.
        Config config = Config.LoadConfig(path);
        config.DownloadsPanelDrag = false;
        config.SaveConfig(path);
        return Task.CompletedTask;
    });

    [Fact]
    public void LockingFullHeightDetailsRestoresTheDownloadListAndPreviousDockSize() => RunWithGrid(async fixture =>
    {
        var config = fixture.Window.SessionHost.Config;
        config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
        config.DownloadsDetailsDockSize = DetailsDockSize.Half;
        Open(fixture, 1920, 1000);
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        // Opening and resizing the inspector can still publish an earlier preference snapshot.
        await fixture.Window.SessionHost.FlushPreferencesAsync();
        fixture.Layout();
        double height = panel.Bounds.Height;
        object? selection = fixture.Threads.SelectedItem;
        Button full = fixture.Find<Button>("DownloadsDetailsFull");
        Click(full);
        fixture.Layout();
        Assert.False(fixture.Threads.IsEffectivelyVisible);

        Button button = fixture.Find<Button>("DownloadsDockLayoutButton");
        Flyout flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        fixture.Layout();
        var menu = Assert.IsType<LayoutMenuPanel>(Assert.IsType<ScrollViewer>(flyout.Content).Content);
        Click(menu.ButtonOf(MediaLayoutMenu.LockId)!);
        flyout.Hide();
        fixture.Layout();

        Assert.True(config.DownloadsLayoutLocked);
        Assert.False(full.IsEnabled);
        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(fixture.Threads.IsEffectivelyVisible);
        Assert.Same(selection, fixture.Threads.SelectedItem);
        Assert.Equal(DetailsDockSize.Half, config.DownloadsDetailsDockSize);
        Assert.Equal(height, panel.Bounds.Height, 1);
        await fixture.Window.SessionHost.FlushPreferencesAsync();
        Assert.True(Config.LoadConfig(config.ProfileDirectory!).DownloadsLayoutLocked);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLockedLayoutDragNoticeRespectsTheDownloadsDragSetting(bool dragEnabled) => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        window.SessionHost.Config.DownloadsPanelDrag = dragEnabled;
        Open(fixture, 1920, 1000);
        Button button = fixture.Find<Button>("DownloadsDockLayoutButton");
        Flyout flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        fixture.Layout();
        var menu = Assert.IsType<LayoutMenuPanel>(Assert.IsType<ScrollViewer>(flyout.Content).Content);
        Click(menu.ButtonOf(MediaLayoutMenu.LockId)!);
        flyout.Hide();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        fixture.Layout();
        Assert.True(window.SessionHost.Config.DownloadsLayoutLocked);
        ContextGestures.CommitRender(window); // InputHitTest below reads the compositor frame

        Grid header = fixture.Find<Grid>("InspectorHeader");
        Point start = Assert.IsType<Point>(header.TranslatePoint(new Point(2, 2), window));
        Point end = new(start.X - 80, start.Y + 32);
        Assert.Contains(header, Assert.IsAssignableFrom<Visual>(window.InputHitTest(start)).GetSelfAndVisualAncestors());
        window.MouseMove(start);
        window.MouseDown(start, MouseButton.Left);
        try
        {
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            fixture.Layout();
            var notices = fixture.Find<Grid>("WorkspaceBody").GetVisualDescendants().OfType<Border>()
                .Where(control => control.Name == "LockedLayoutNotice" && control.IsEffectivelyVisible);
            if (dragEnabled) Assert.Single(notices);
            else Assert.Empty(notices);
        }
        finally { window.MouseUp(end, MouseButton.Left); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(760, 640, ThreadPreviewPlacement.Auto)]
    [InlineData(950, 1000, ThreadPreviewPlacement.Auto)]
    [InlineData(1280, 1000, ThreadPreviewPlacement.Bottom)]
    [InlineData(1920, 1000, ThreadPreviewPlacement.Bottom)]
    public void BottomDockHeaderKeepsItsInsetBelowTheGripWithAndWithoutBanner(int width, int height, ThreadPreviewPlacement placement) =>
        RunWithGrid(fixture =>
        {
            using DockLayoutCycleProbe cycles = new();
            MainWindow window = fixture.Window;
            window.SessionHost.Config.ThreadPreviewPlacement = placement;
            Open(fixture, width, height);

            Control grip = fixture.Find<PanelResizeGrip>("DownloadsDetailsGrip");
            Control header = fixture.Find<Grid>("InspectorHeader");
            Control banner = fixture.Find<Control>("ShellActionErrorBanner");
            fixture.Find<TextBlock>("ShellActionError").Text = "Download error for layout fixture";

            Assert.Equal(width, window.Bounds.Width, 0);
            foreach (bool showBanner in new[] { false, true, false })
            {
                banner.IsVisible = showBanner;
                fixture.Layout();
                cycles.AssertNoCycles($"Downloads at {width}×{height}, banner={showBanner}");

                Assert.Equal(showBanner, banner.IsEffectivelyVisible);
                Assert.True(grip.IsEffectivelyVisible);
                Assert.True(header.IsEffectivelyVisible);
                double gripTop = grip.TranslatePoint(default, window)!.Value.Y;
                double headerTop = header.TranslatePoint(default, window)!.Value.Y;
                Assert.Equal(DetailsDockRules.Grip, grip.Bounds.Height, precision: 0);
                Assert.Equal(WorkspaceMetrics.Space4, headerTop - (gripTop + grip.Bounds.Height), precision: 0);
            }
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(null, 140)]
    [InlineData(72, 72)]
    [InlineData(216, 216)]
    public void UpgradingDownloadsInfoKeepsExistingChoicesAndDefaultsOnlyTheMissingReadingHeight(int? saved, int expected)
    {
        using TempDirectory profile = new();
        Config previous = new() { DownloadsInfoLayout = new() { HeaderWidth = 848, ReplyLimit = 6 } };
        previous.SaveConfig(profile.Path);
        string path = Path.Combine(profile.Path, "settings.json");
        var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        var layout = document["DownloadsInfoLayout"]!.AsObject();
        if (saved is int height) layout["NoticeReadingHeight"] = height;
        else Assert.True(layout.Remove("NoticeReadingHeight"));
        File.WriteAllText(path, document.ToJsonString());

        Config upgraded = Config.LoadConfig(profile.Path);
        var expectedLayout = previous.DownloadsInfoLayout with { NoticeReadingHeight = expected };
        Assert.Equal(expectedLayout, upgraded.DownloadsInfoLayout);
        upgraded.SaveConfig(profile.Path);
        Assert.Equal(expectedLayout, Config.LoadConfig(profile.Path).DownloadsInfoLayout);
    }

    [Fact]
    public void HalfHeightDockKeepsReadingSpaceBelowAStorageWarning() => RunWithGrid(fixture =>
    {
        Config config = fixture.Window.SessionHost.Config;
        Assert.Equal(140, config.DownloadsInfoLayout.NoticeReadingHeight);
        Assert.Equal(72, (config.DownloadsInfoLayout with { NoticeReadingHeight = 1 }).NoticeReadingHeight);
        Assert.Equal(320, (config.DownloadsInfoLayout with { NoticeReadingHeight = 999 }).NoticeReadingHeight);
        config.DownloadsDetailsDockSize = DetailsDockSize.Half;
        fixture.Window.PlatformImpl!.Resize(new Size(960, 700), WindowResizeReason.Application);
        fixture.ShowThreads([Thread(1, status: MediaWorkStatus.NeedsIntervention), Thread(2)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorInfoTab");
        fixture.Layout();
        fixture.Layout();
        var body = fixture.Find<ScrollViewer>("InspectorInfoBody");
        var notice = fixture.Find<Control>("InspectorInfoNotice");
        Assert.True(notice.IsEffectivelyVisible && notice.Bounds.Height > 0);
        double after = notice.TranslatePoint(new Point(0, notice.Bounds.Height), body)!.Value.Y
            + fixture.Find<StackPanel>("InspectorInfoContent").Spacing;
        Assert.True(body.Bounds.Height - after >= config.DownloadsInfoLayout.NoticeReadingHeight - 1);
        Assert.True(fixture.Threads.Bounds.Height >= fixture.Threads.ColumnHeaderHeight
            + config.DownloadsDetailsListRows * fixture.Threads.RowHeight - 1);
        fixture.Select(2);
        fixture.Layout();
        Assert.False(notice.IsEffectivelyVisible);
        Assert.Equal(DetailsDockSize.Half, config.DownloadsDetailsDockSize);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(800, 600, DetailsDockSize.Compact)]
    [InlineData(960, 700, DetailsDockSize.Half)]
    [InlineData(1000, 730, DetailsDockSize.Half)]
    [InlineData(1120, 800, DetailsDockSize.Half)]
    public void BottomDockKeepsFourListRowsAndPutsCoreActionsInTheTitleRow(int width, int height, DetailsDockSize size) =>
        RunWithGrid(fixture =>
        {
            MainWindow window = fixture.Window;
            Config config = window.SessionHost.Config;
            config.DownloadsDetailsDockSize = size;
            if (width == 1120) config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
            Open(fixture, width, height);
            Grid body = fixture.Find<Grid>("WorkspaceContentGrid");
            Border dock = fixture.Find<Border>("WorkspaceInspector");
            Control grip = fixture.Find<PanelResizeGrip>("DownloadsDetailsGrip");
            Control title = fixture.Find<Control>("InspectorThreadTitleLink");
            Control content = fixture.Find<Control>("InspectorPreviewSlot");
            Assert.Same(body, dock.GetVisualParent());
            Assert.Equal(2, Grid.GetRow(dock));
            Assert.DoesNotContain(body.GetVisualDescendants(), child => child is BottomDockHost);
            Assert.Equal(DetailsDockRules.Grip, grip.Bounds.Height, 1);
            Control tabRow = fixture.Find<Control>("InspectorPreviewHeader");
            double tabsBottom = tabRow.TranslatePoint(new Point(0, tabRow.Bounds.Height), dock)!.Value.Y;
            double contentTop = content.TranslatePoint(default, dock)!.Value.Y;
            Assert.InRange(contentTop - tabsBottom, 0, 1);
            Assert.InRange(dock.Bounds.Height - (contentTop + content.Bounds.Height), 0, 1);
            // The size includes the grip. Half uses the space below the intake.
            Control intake = fixture.Find<Control>("DownloadsIntakeSection");
            double available = body.Bounds.Height - intake.Bounds.Height - intake.Margin.Bottom;
            double budget = size == DetailsDockSize.Compact ? DetailsDockRules.CompactHeight : Math.Floor(available / 2);
            Assert.Equal(budget, grip.Bounds.Height + dock.Bounds.Height, 1);
            const double header = 4 + 40, progressBar = 2, tabs = 40;
            Assert.Equal(budget - DetailsDockRules.Grip - header - progressBar - tabs, content.Bounds.Height, 1);
            Assert.True(fixture.Threads.Bounds.Height >= fixture.Threads.ColumnHeaderHeight + 4 * fixture.Threads.RowHeight - 1);
            Assert.False(fixture.Find<TextBlock>("InspectorHeading").IsHitTestVisible);
            Assert.True(fixture.Find<TabItem>("InspectorInfoTab").Bounds.Width < dock.Bounds.Width / 4);
            Assert.True(fixture.Find<Button>("InspectorMediaSettings").IsEffectivelyVisible);
            Panel statistics = fixture.Find<Panel>("InspectorTabStatistics");
            TextBlock progress = fixture.Find<TextBlock>("InspectorCondensedStatistics");
            Assert.Same(statistics, progress.Parent);
            Assert.True(progress.IsEffectivelyVisible);
            Assert.StartsWith("0/0", progress.Text);
            Assert.False(Assert.Single(progress.TextLayout.TextLines).HasCollapsed);
            Assert.InRange(progress.Bounds.Right, statistics.Bounds.Width - 1, statistics.Bounds.Width);
            foreach (string name in new[] { "InspectorActionRow", "InspectorCloseButton",
                "InspectorReadPosts", "InspectorCheckButton" })
            {
                Control control = fixture.Find<Control>(name);
                Assert.True(control.IsEffectivelyVisible, name);
                Assert.InRange(Math.Abs(CenterY(control, dock) - CenterY(title, dock)), 0, 2);
            }
            var headerButtons = fixture.Find<StackPanel>("InspectorHeaderButtons");
            Button read = fixture.Find<Button>("InspectorReadPosts");
            Assert.Same(headerButtons, read.Parent);
            Button inMedia = Assert.Single(headerButtons.Children.OfType<Button>(), button => button.Name == "DownloadsHeaderInMedia");
            Assert.All(new[] { inMedia, read }, button =>
            {
                Assert.True(button.IsEffectivelyVisible, button.Name);
                Assert.Equal(DockStageMetrics.CompactControl, button.Bounds.Height, 0);
                Assert.Equal(dock.Bounds.Width >= config.DownloadsInfoLayout.HeaderLabelsWidth,
                    Assert.IsAssignableFrom<IconLabel>(button.Content).ShowLabel);
            });
            Assert.True(inMedia.Bounds.Right <= read.Bounds.Left + 0.5);
            Assert.False(fixture.Find<Button>("DownloadsDockLayoutButton").IsEffectivelyVisible);
            Assert.True(read.Bounds.Right <= fixture.Find<Button>("InspectorCloseButton").Bounds.Left + 0.5);
            if (width == 960)
            {
                Assert.True(content.Bounds.Height >= Config.InspectorStageMinimumPaneHeight);
                MenuFlyout overflow = fixture.OpenInspectorMenu();
                MenuItem layout = Assert.Single(overflow.Items.OfType<MenuItem>(), item => item.Name == "DownloadsDockSubmenu");
                Assert.Contains(layout.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaLayoutMenu.PanelSideRightId));
                Assert.Contains(layout.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaLayoutMenu.LockId));
                overflow.Hide();
            }
            var status = fixture.Find<ThreadStatus>("InspectorThreadStatus");
            Assert.True(status.MenuButton.IsEffectivelyVisible && status.MenuButton.Bounds.Height >= 28);
            Assert.Equal(CenterY(fixture.Find<InlineLinkRow>("InspectorOriginLinks"), dock), CenterY(status.MenuButton, dock), 0);
            Assert.InRange(Math.Abs(CenterY(status.MenuButton, dock) - CenterY(title, dock)), 0, 2);
            if (width == 800)
            {
                // At the normal width each action must be available in exactly one place.
                MenuFlyout menu = Assert.IsType<MenuFlyout>(fixture.Find<Button>("InspectorMoreActions").Flyout);
                foreach (string action in new[] { "Folder", "Browser" })
                    Assert.NotEqual(fixture.Find<Button>($"Inspector{action}Action").IsEffectivelyVisible,
                        Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == $"InspectorOpen{action}Button").IsVisible);

                // Leave just enough room for the permanent icons to exercise overflow.
                ActionLabelRow actions = fixture.Find<ActionLabelRow>("InspectorActionRow");
                int standing = actions.Children.Count(child => child.IsVisible && !ActionLabelRow.GetOptional(child));
                actions.MaxWidth = standing * WorkspaceMetrics.InputHeight + ActionLabelRow.ItemGap * (standing - 1);
                fixture.Layout();
                Assert.Same(menu, fixture.OpenInspectorMenu());
                Assert.False(fixture.Find<Button>("InspectorFolderAction").IsEffectivelyVisible);
                Assert.False(fixture.Find<Button>("InspectorBrowserAction").IsEffectivelyVisible);
                Assert.All(new[] { "InspectorOpenFolderButton", "InspectorOpenBrowserButton" },
                    name => Assert.True(Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == name).IsVisible));
                menu.Hide();
            }
            return Task.CompletedTask;
        });

    [Fact]
    public void GripResizesAndBarAndFullHeightKeepSelectionAndPreviousSize() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        Open(fixture, 1000, 730);
        PanelResizeGrip grip = fixture.Find<PanelResizeGrip>("DownloadsDetailsGrip");
        Grid body = fixture.Find<Grid>("WorkspaceContentGrid");
        var dock = fixture.Find<Border>("WorkspaceInspector");
        Button collapse = fixture.Find<Button>("DownloadsDetailsCollapse");
        double initial = dock.Bounds.Height;
        Point start = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window)!.Value;
        Point dragged = new(start.X, start.Y + 32);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(dragged, RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        Assert.Equal(initial - 32, dock.Bounds.Height, 2);
        Point snapped = new(start.X, start.Y + 7);
        window.MouseMove(snapped, RawInputModifiers.LeftMouseButton);
        window.MouseUp(snapped, MouseButton.Left);
        fixture.Layout();
        Assert.Equal(initial, dock.Bounds.Height, 1);
        Assert.Equal(DetailsDockSize.Half, window.SessionHost.Config.DownloadsDetailsDockSize);
        Assert.True(grip.Focus());
        Press(grip, Key.Down);
        fixture.Layout();
        Assert.Equal(initial - 8, dock.Bounds.Height, 1);
        Assert.Equal(DetailsDockSize.Custom, window.SessionHost.Config.DownloadsDetailsDockSize);
        double custom = dock.Bounds.Height;

        Assert.True(fixture.Find<TabItem>("InspectorInfoTab").Focus());
        Click(collapse);
        fixture.Layout();
        Assert.True(collapse.IsFocused);
        Assert.False(fixture.Find<Control>("InspectorPreviewHeader").IsEffectivelyVisible);
        Assert.False(fixture.Find<Control>("InspectorPreviewSlot").IsEffectivelyVisible);
        TextBlock progress = fixture.Find<TextBlock>("InspectorCondensedStatistics");
        Assert.Same(fixture.Find<Panel>("InspectorBarStatistics"), progress.Parent);
        Assert.True(progress.IsEffectivelyVisible);
        Assert.StartsWith("0/0", progress.Text);
        Assert.False(Assert.Single(progress.TextLayout.TextLines).HasCollapsed);
        Assert.Equal(DetailsDockRules.BarHeight, dock.Bounds.Height + grip.Bounds.Height, 1);
        Click(collapse);
        fixture.Layout();
        Assert.Equal(custom, dock.Bounds.Height, 1);

        object[] ordered = fixture.Threads.CollectionView.Cast<object>().ToArray();
        fixture.Threads.SelectedItem = ordered[4];
        Click(fixture.Find<Button>("DownloadsDetailsFull"));
        fixture.Layout();
        Assert.False(fixture.Find<Border>("DownloadsPanel").IsEffectivelyVisible);
        Assert.True(fixture.Find<Control>("UrlInput").IsEffectivelyVisible);
        Click(fixture.Find<Button>("DownloadsDetailsNext"));
        fixture.Layout();
        Assert.Same(ordered[5], fixture.Threads.SelectedItem);
        Assert.Equal(MeowChan.Desktop.Localization.Texts.T("detail.dock.position", 6, ordered.Length),
            fixture.Find<TextBlock>("DownloadsDetailsPosition").Text);
        var full = fixture.Find<Button>("DownloadsDetailsFull");
        Assert.True(full.Focus());
        Press(full, Key.Escape);
        fixture.Layout();
        Assert.Equal(custom, dock.Bounds.Height, 1);
        Assert.True(fixture.Threads.IsEffectivelyVisible);
        Assert.Same(ordered[5], fixture.Threads.SelectedItem);
        Assert.Equal(DetailsDockSize.Custom, window.SessionHost.Config.DownloadsDetailsDockSize);

        Press(full, Key.Enter, KeyModifiers.Alt | KeyModifiers.Shift);
        fixture.Layout();
        Assert.False(fixture.Threads.IsEffectivelyVisible);
        Button close = fixture.Find<Button>("InspectorCloseButton");
        StackPanel headerButtons = fixture.Find<StackPanel>("InspectorHeaderButtons");
        Button[] following = headerButtons.Children.OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable && button.IsTabStop).ToArray();
        Assert.Same(close, following.Last());
        Assert.Contains(fixture.Find<Button>("DownloadsDockLayoutButton"), following);
        Button from = full;
        foreach (Button next in following)
        {
            ContextGestures.KeyStroke(from, Key.Tab, PhysicalKey.Tab);
            Assert.True(next.IsFocused, $"Tab from {from.Name} should reach {next.Name}, but focused {(window.FocusManager?.GetFocusedElement() as Control)?.Name}.");
            from = next;
        }
        Assert.True(close.IsFocused);
        Assert.Contains(":focus-visible", close.Classes);
        ContextGestures.KeyStroke(close, Key.Space, PhysicalKey.Space);
        fixture.Layout();
        Assert.Equal(new GridLength(0), body.RowDefinitions[1].Height);
        Assert.Equal(new GridLength(0), body.RowDefinitions[2].Height);
        Assert.True(fixture.Threads.IsEffectivelyVisible);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Assert.Equal(custom, dock.Bounds.Height, 1);
        Assert.True(fixture.Threads.IsEffectivelyVisible);
        window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
        fixture.CallWindow("UpdateWorkspaceLayout");
        fixture.Layout();
        Assert.False(grip.IsEffectivelyVisible);
        window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
        fixture.CallWindow("UpdateWorkspaceLayout");
        fixture.Layout();
        Assert.Equal(custom, dock.Bounds.Height, 1);
        return Task.CompletedTask;
    });

    [Fact]
    public void RightDockKeepsStatusWithTheSourceBesideTheTitle() => RunWithGrid(fixture =>
    {
        Open(fixture, 1240, 820);
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        Control title = fixture.Find<Control>("InspectorThreadTitleLink");
        Button close = fixture.Find<Button>("InspectorCloseButton");
        Control source = fixture.Find<InlineLinkRow>("InspectorOriginLinks");
        Button status = fixture.Find<ThreadStatus>("InspectorThreadStatus").MenuButton;
        Assert.Same(fixture.Find<Grid>("WorkspaceContentGrid"), panel.GetVisualParent());
        Assert.False(fixture.Find<Control>("DownloadsDetailsGrip").IsEffectivelyVisible);
        Assert.InRange(Math.Abs(CenterY(close, panel) - CenterY(title, panel)), 0, 7);
        Assert.InRange(Math.Abs(CenterY(source, panel) - CenterY(title, panel)), 0, 2);
        Assert.True(source.TranslatePoint(default, panel)!.Value.X >= title.TranslatePoint(default, panel)!.Value.X + title.Bounds.Width);
        Assert.InRange(Math.Abs(CenterY(status, panel) - CenterY(source, panel)), 0, 2);
        Assert.True(status.Bounds.Height >= 28);
        Assert.Contains("ghost", close.Classes);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(close.BorderBrush).Color);
        Assert.Equal("Close details", AutomationProperties.GetName(close));
        string tip = Assert.IsType<string>(ToolTip.GetTip(close));
        Assert.StartsWith("Close details · ", tip);
        Assert.Equal(tip, AutomationProperties.GetHelpText(close));
        ContextGestures.Click(close);
        Assert.False(panel.IsEffectivelyVisible);
        Assert.True(fixture.Find<ToggleButton>("DetailsToggleButton").IsFocused);
        return Task.CompletedTask;
    });

    private static double CenterY(Control control, Visual root) =>
        control.TranslatePoint(default, root)!.Value.Y + control.Bounds.Height / 2;

    private static void Open(DownloadWindowFixture fixture, int width, int height)
    {
        fixture.Window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.Application);
        fixture.ShowThreads(Enumerable.Range(1, 24).Select(id => Thread(id, directory: "downloads")).ToArray(), 6);
        fixture.Select(6);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        fixture.Layout();
    }

    private static void Click(Button control) => control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise, Func<string, Task>? seed = null) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), seed: seed);
}
