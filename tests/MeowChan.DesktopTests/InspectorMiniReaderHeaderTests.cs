using Avalonia;
using System.Linq;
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
        config.InspectorHeaderPercent = 40;
        Assert.Equal(40, config.InspectorHeaderPercent);
    }

    [Fact]
    public void TheHeaderStaysInItsShareAndShowsThePreviewControls() => RunWithGrid(fixture =>
    {
        fixture.Window.Height = 900;
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Assert.Null(fixture.Window.FindControl<Control>("InspectorPreviewToggle"));
        Assert.True(fixture.Find<Button>("InspectorPreviewCollapse").IsEffectivelyVisible);
        Assert.True(fixture.Find<PanelResizeGrip>("InspectorPreviewGrip").IsEffectivelyVisible);
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        ScrollViewer summary = fixture.Find<ScrollViewer>("InspectorSummaryScroll");
        Assert.True(summary.Bounds.Height <= panel.Bounds.Height * .30 + 1);
        Assert.Contains(fixture.Find<TabControl>("InspectorPreviewTabs"), panel.GetVisualDescendants());
        Assert.Contains(fixture.Find<Control>("InspectorRecentList"), panel.GetVisualDescendants());
        Assert.True(fixture.Find<Grid>("InspectorPostBody").Bounds.Height >= panel.Bounds.Height * .55);
        // URL and folder do not take header room until the "..." menu asks for them.
        Assert.False(fixture.Find<StackPanel>("InspectorSourceDetails").IsEffectivelyVisible);
        // The header details give way as one block.
        Assert.True(fixture.Find<StackPanel>("InspectorHeaderDetails").IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public void ThePreviewGripResizesAndPersistsTheShareEvenWithACompactHeader() => RunWithGrid(async fixture =>
    {
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        MainWindow window = fixture.Window;
        Config config = window.SessionHost.Config;
        PanelResizeGrip grip = fixture.Find<PanelResizeGrip>("InspectorPreviewGrip");
        Border panel = fixture.Find<Border>("WorkspaceInspector");
        ScrollViewer summary = fixture.Find<ScrollViewer>("InspectorSummaryScroll");
        Point GripPoint() => grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, window)!.Value;
        void Check(int percent)
        {
            Assert.Equal(percent, config.InspectorHeaderPercent);
            Assert.Equal(panel.Bounds.Height * percent / 100, summary.MaxHeight, 5);
        }
        void Press(Key key)
        {
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            fixture.Layout();
        }

        Check(30);
        Point start = GripPoint();
        Point end = start + new Vector(0, panel.Bounds.Height * .10);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        fixture.Layout();
        Check(40);
        window.MouseUp(end, MouseButton.Left);
        await window.SessionHost.FlushPreferencesAsync();
        Assert.Equal(40, Config.LoadConfig(config.ProfileDirectory!).InspectorHeaderPercent);

        InspectorRecentPost post = new("1", "Post", "", "Excerpt", "Body", "");
        fixture.Find<InspectorRecentPostList>("InspectorRecentList").SetPosts([post], post);
        Assert.Equal(1, fixture.Find<TextBlock>("InspectorTitle").MaxLines);
        Check(40);

        Assert.True(grip.Focus());
        Press(Key.Up);
        Check(35);
        Press(Key.Down);
        Check(40);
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
