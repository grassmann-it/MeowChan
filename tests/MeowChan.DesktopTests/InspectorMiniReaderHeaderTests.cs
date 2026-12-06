using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using Avalonia.VisualTree;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InspectorMiniReaderHeaderTests
{
    [Fact]
    public void TheHeaderLimitIsASettingWithDefaultMinimumAndMaximum()
    {
        Assert.Equal(30, Config.InspectorHeaderPercentDefault);
        Assert.True(Config.InspectorHeaderPercentMinimum < Config.InspectorHeaderPercentDefault
            && Config.InspectorHeaderPercentDefault < Config.InspectorHeaderPercentMaximum);
        Config config = new();
        Assert.Equal(Config.InspectorHeaderPercentDefault, config.InspectorHeaderPercent);
        config.InspectorHeaderPercent = 1;
        Assert.Equal(Config.InspectorHeaderPercentMinimum, config.InspectorHeaderPercent);
        config.InspectorHeaderPercent = 500;
        Assert.Equal(Config.InspectorHeaderPercentMaximum, config.InspectorHeaderPercent);
        config.InspectorHeaderPercent = 40.125;
        Assert.Equal(40.125, config.InspectorHeaderPercent);
        config.InspectorHeaderPercent = double.NaN;
        Assert.Equal(Config.InspectorHeaderPercentDefault, config.InspectorHeaderPercent);
    }

    [Fact]
    public void TheHeaderStaysInItsShareAndShowsThePreviewControls() => RunWithGrid(fixture =>
    {
        fixture.Window.Height = 900;
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.ExpandInspectorPreview();
        Assert.Null(fixture.Window.FindControl<Control>("InspectorPreviewToggle"));
        Assert.True(fixture.Find<Button>("InspectorPreviewCollapse").IsEffectivelyVisible);
        Assert.True(fixture.Find<PanelResizeGrip>("InspectorPreviewGrip").IsEffectivelyVisible);
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        ScrollViewer summary = fixture.Find<ScrollViewer>("InspectorSummaryScroll");
        Grid preview = fixture.Find<Grid>("InspectorPreviewSlot");
        double available = summary.Bounds.Height + preview.Bounds.Height;
        Assert.InRange(summary.Bounds.Height, available * .30 - 1, available * .30 + 1);
        Assert.Contains(fixture.Find<TabControl>("InspectorPreviewTabs"), panel.GetVisualDescendants());
        Assert.Contains(fixture.Find<Control>("InspectorRecentList"), panel.GetVisualDescendants());
        Assert.True(fixture.Find<Grid>("InspectorPostBody").Bounds.Height >= panel.Bounds.Height * .55);
        // URL and folder do not take header room until the "..." menu asks for them.
        Assert.False(fixture.Find<StackPanel>("InspectorSourceDetails").IsEffectivelyVisible);
        Assert.True(fixture.Find<SelectableTextBlock>("InspectorProgress").IsEffectivelyVisible);
        Assert.True(fixture.Find<ActionLabelRow>("InspectorActionRow").IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public void ThePreviewGripResizesAndPersistsTheShareWhileTheHeaderStaysComplete() => RunWithGrid(async fixture =>
    {
        MainWindow window = fixture.Window;
        window.PlatformImpl!.Resize(new Size(1240, 1000), WindowResizeReason.User);
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.ExpandInspectorPreview();
        Config config = window.SessionHost.Config;
        PanelResizeGrip grip = fixture.Find<PanelResizeGrip>("InspectorPreviewGrip");
        ScrollViewer summary = fixture.Find<ScrollViewer>("InspectorSummaryScroll");
        Grid preview = fixture.Find<Grid>("InspectorPreviewSlot");
        Grid postBody = fixture.Find<Grid>("InspectorPostBody");
        Point GripPoint() => grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, window)!.Value;
        double AvailableHeight() => summary.Bounds.Height + preview.Bounds.Height;
        void Check(double percent)
        {
            Assert.Equal(percent, config.InspectorHeaderPercent, 10);
            double expected = Math.Max(96, AvailableHeight() * percent / 100);
            Assert.InRange(summary.Bounds.Height, expected - 1, expected + 1);
            Assert.True(preview.Bounds.Height >= 96);
            double summaryEnd = summary.TranslatePoint(new Point(0, summary.Bounds.Height), window)!.Value.Y;
            double gripStart = grip.TranslatePoint(default, window)!.Value.Y;
            Assert.InRange(gripStart - summaryEnd, -1, 1);
        }
        void Press(Key key)
        {
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            fixture.Layout();
        }

        Check(30);
        Assert.True(grip.Focus());
        Press(Key.End);
        Check(50);
        fixture.Find<StackPanel>("InspectorSelection").MinHeight = 1200;
        fixture.Layout();
        double startSummary = summary.Bounds.Height;
        double startPreview = postBody.Bounds.Height;
        double available = AvailableHeight();
        Point start = GripPoint();
        Point end = start - new Vector(0, 200);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start - new Vector(0, 90), RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        window.MouseUp(end, MouseButton.Left);
        fixture.Layout();
        double resizedPercent = 100 * (startSummary - 200) / available;
        Check(resizedPercent);
        Assert.InRange(postBody.Bounds.Height - startPreview, 199, 201);
        Assert.True(summary.Extent.Height > summary.Viewport.Height);
        summary.Offset = new Vector(0, 100);
        Assert.Equal(100, summary.Offset.Y);
        await window.SessionHost.FlushPreferencesAsync();
        Assert.Equal(resizedPercent, Config.LoadConfig(config.ProfileDirectory!).InspectorHeaderPercent, 10);

        InspectorRecentPost post = new("1", "Post", "", "Excerpt", "Body", "");
        fixture.Find<InspectorRecentPostList>("InspectorRecentList").SetPosts([post], post);
        Assert.Equal(2, fixture.Find<TextBlock>("InspectorTitle").MaxLines);
        Assert.True(fixture.Find<SelectableTextBlock>("InspectorProgress").IsEffectivelyVisible);
        Check(resizedPercent);

        window.PlatformImpl!.Resize(new Size(1240, 840), WindowResizeReason.User);
        fixture.Layout();
        Assert.True(AvailableHeight() < available);
        Check(resizedPercent);

        Assert.True(grip.Focus());
        Press(Key.Down);
        Check(resizedPercent + 5);
        Press(Key.Up);
        Check(resizedPercent);
        Press(Key.Home);
        Check(20);
        Press(Key.End);
        Check(50);
        Press(Key.Enter);
        Check(30);
        Press(Key.Down);
        Check(35);
        Point point = GripPoint();
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        fixture.Layout();
        Check(30);
    });

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
