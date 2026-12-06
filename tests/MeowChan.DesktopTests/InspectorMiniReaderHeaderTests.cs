using Avalonia;
using Avalonia.Controls;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

// MR-01: the details panel gives the post list the room. The header has a limit (percent of the panel, a setting with default,
// minimum and maximum), shrinks while a reply is open or the list has scrolled, and the old preview collapse arrow is gone.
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

    [Theory]
    [InlineData(700, 30, 210)]
    [InlineData(700, 50, 350)]
    [InlineData(700, 5, 140)]      // below the minimum the minimum applies
    [InlineData(700, 90, 350)]     // above the maximum the maximum applies
    [InlineData(200, 20, 96)]      // a very short panel still shows a usable header
    public void TheHeaderMayTakeOnlyItsShareOfThePanel(double panelHeight, int percent, double expected) =>
        Assert.Equal(expected, MainWindow.InspectorSummaryMaxHeight(panelHeight, percent));

    [Fact]
    public void TheHeaderShrinksForAnOpenReplyOrAScrolledListAndDoesNotFlipBack()
    {
        const double reserve = 120;
        // At the top of a list that scrolls, an expanded header stays expanded.
        Assert.False(MainWindow.InspectorHeaderShouldCompact(false, false, 0, 1200, 400, reserve));
        // An open reply shrinks it whatever the scroll state.
        Assert.True(MainWindow.InspectorHeaderShouldCompact(false, true, 0, 300, 400, reserve));
        // Scrolling shrinks it, but only a list that really scrolls.
        Assert.True(MainWindow.InspectorHeaderShouldCompact(false, false, 40, 1200, 400, reserve));
        Assert.False(MainWindow.InspectorHeaderShouldCompact(false, false, 40, 400, 400, reserve));
        // Back at the top with room to scroll: the header grows again.
        Assert.False(MainWindow.InspectorHeaderShouldCompact(true, false, 0, 1200, 400, reserve));
        // Back at the top but the list would fit once the header grew: it stays small instead of flipping back and forth.
        Assert.True(MainWindow.InspectorHeaderShouldCompact(true, false, 0, 480, 400, reserve));
        Assert.True(MainWindow.InspectorHeaderShouldCompact(true, false, 25, 1200, 400, reserve));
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
        Assert.True(summary.Bounds.Height <= panel.Bounds.Height * Config.InspectorHeaderPercentMaximum / 100d + 1);
        // URL and folder do not take header room until the "..." menu asks for them.
        Assert.False(fixture.Find<StackPanel>("InspectorSourceDetails").IsEffectivelyVisible);
        // The header details give way as one block.
        Assert.True(fixture.Find<StackPanel>("InspectorHeaderDetails").IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
