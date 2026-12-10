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
using MeowChan.Desktop.Controls.Docking;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsDetailsDockTests
{
    [Fact]
    public void DockGeometryAndToolbarSettleAcrossWidths() => RunWithGrid(fixture =>
    {
        using DockLayoutCycleProbe cycles = new();
        MainWindow window = fixture.Window;
        window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
        Open(fixture, 1920, 900);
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

    [Theory]
    [InlineData(760, 640, ThreadPreviewPlacement.Auto)]
    [InlineData(950, 1000, ThreadPreviewPlacement.Auto)]
    [InlineData(1280, 1000, ThreadPreviewPlacement.Bottom)]
    [InlineData(1920, 1000, ThreadPreviewPlacement.Bottom)]
    public void BottomDockHeaderStaysWithinTwelvePixelsOfTheGripWithAndWithoutBanner(int width, int height, ThreadPreviewPlacement placement) =>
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
                Assert.InRange(headerTop - gripTop, grip.Bounds.Height - 0.5, 12);
            }
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(800, 600, DetailsDockSize.Compact, 80)]
    [InlineData(1000, 730, DetailsDockSize.Half, 200)]
    [InlineData(1120, 800, DetailsDockSize.Half, 220)]
    public void BottomDockKeepsFourListRowsAndPutsCoreActionsInTheTitleRow(int width, int height, DetailsDockSize size, double minContent) =>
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
            Control title = fixture.Find<Control>("InspectorTitle");
            Control content = fixture.Find<Control>("InspectorPreviewSlot");
            Assert.Same(body, dock.GetVisualParent());
            Assert.Equal(2, Grid.GetRow(dock));
            Assert.DoesNotContain(body.GetVisualDescendants(), child => child is BottomDockHost);
            Assert.Equal(8, grip.Bounds.Height, 1);
            Assert.InRange(dock.Bounds.Height + grip.Bounds.Height - content.Bounds.Height, 0, 80);
            Assert.True(content.Bounds.Height >= minContent, content.Bounds.ToString());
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
            foreach (string name in new[] { "InspectorStatusChip", "InspectorActionRow", "InspectorCloseButton",
                "InspectorReadPosts", "InspectorPauseButton", "InspectorCheckButton" })
            {
                Control control = fixture.Find<Control>(name);
                Assert.True(control.IsEffectivelyVisible, name);
                Assert.InRange(Math.Abs(CenterY(control, dock) - CenterY(title, dock)), 0, 3);
            }
            Control pill = fixture.Find<Control>("InspectorStatusChip");
            Assert.InRange(pill.Bounds.Width - fixture.Find<Control>("InspectorStatus").DesiredSize.Width, 0, 20);
            if (width == 800)
            {
                MenuFlyout menu = fixture.OpenInspectorMenu();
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
        Assert.Equal(initial - 16, dock.Bounds.Height, 1);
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
        Assert.Equal(44, dock.Bounds.Height + grip.Bounds.Height, 1);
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
        ContextGestures.KeyStroke(full, Key.Tab, PhysicalKey.Tab);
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
    public void RightDockKeepsTheSourceStatusAndCloseButtonBesideItsTitle() => RunWithGrid(fixture =>
    {
        Open(fixture, 1240, 820);
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        Control title = fixture.Find<Control>("InspectorTitle");
        Button close = fixture.Find<Button>("InspectorCloseButton");
        Control source = fixture.Find<Control>("InspectorSource");
        Control status = fixture.Find<Control>("InspectorStatusChip");
        Assert.Same(fixture.Find<Grid>("WorkspaceContentGrid"), panel.GetVisualParent());
        Assert.False(fixture.Find<Control>("DownloadsDetailsGrip").IsEffectivelyVisible);
        Assert.InRange(Math.Abs(CenterY(close, panel) - CenterY(title, panel)), 0, 7);
        Assert.InRange(Math.Abs(CenterY(source, panel) - CenterY(title, panel)), 0, 2);
        Assert.InRange(Math.Abs(CenterY(status, panel) - CenterY(title, panel)), 0, 2);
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
        fixture.Window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        fixture.ShowThreads(Enumerable.Range(1, 24).Select(id => Thread(id, directory: "downloads")).ToArray(), 6);
        fixture.Select(6);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        fixture.Layout();
    }

    private static void Click(Button control) => control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
