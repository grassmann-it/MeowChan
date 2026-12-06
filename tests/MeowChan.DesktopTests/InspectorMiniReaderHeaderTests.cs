using Avalonia;
using System.Linq;
using Avalonia.Controls;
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
    public void TheCollapseArrowIsGoneAndTheHeaderStaysInItsShare() => RunWithGrid(fixture =>
    {
        fixture.Window.Height = 900;
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Assert.Null(fixture.Window.FindControl<Control>("InspectorPreviewToggle"));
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

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
