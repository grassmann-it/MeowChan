using Avalonia;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

// MR-02: an opened reply in the details panel shows every image of its post across the panel width.
public sealed class InspectorPostMediaLayoutTests
{
    private static IReadOnlyList<double?> Aspects(int count, double? aspect = 1.5) => Enumerable.Repeat(aspect, count).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InlinePortraitUsesTheFullHeightWithNoEmptyColumn(bool video)
    {
        double maximum = InspectorPostMediaLayout.InlineHeight(230, 30, 100);
        InspectorMediaCell item = Assert.Single(InspectorPostMediaLayout.ArrangeInline([0.5], 720, maximum, 4, _ => video));
        Assert.Equal(new Rect(0, 0, 100, 200), item.Bounds);
    }

    [Fact]
    public void OneImageTakesTheFullWidthInItsAspectRatio()
    {
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange(Aspects(1, 2), 456, 600, 4);
        InspectorMediaCell cell = Assert.Single(cells);
        Assert.Equal(new Rect(0, 0, 456, 228), cell.Bounds);
        Assert.True(cell.Bounds.Width >= 440);
    }

    [Fact]
    public void ATallImageStopsAtTheShareOfTheVisibleList()
    {
        InspectorMediaCell cell = Assert.Single(InspectorPostMediaLayout.Arrange(Aspects(1, .5), 456, 300, 4));
        Assert.Equal(300, cell.Bounds.Height);
        Assert.Equal(456, cell.Bounds.Width);
    }

    [Fact]
    public void TwoImagesShareTwoColumns()
    {
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange(Aspects(2), 400, 600, 4);
        Assert.Equal(2, cells.Count);
        Assert.Equal(cells[0].Bounds.Width, cells[1].Bounds.Width);
        Assert.Equal(cells[0].Bounds.Height, cells[1].Bounds.Height);
        Assert.Equal(400, cells[1].Bounds.Right, 3);
        Assert.Equal(InspectorPostMediaLayout.Gap, cells[1].Bounds.Left - cells[0].Bounds.Right, 3);
    }

    [Fact]
    public void ThreeImagesShowAllThreeALargeOneAndAStrip()
    {
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange(Aspects(3), 456, 600, 4);
        Assert.Equal(3, cells.Count);
        Assert.Equal(456, cells[0].Bounds.Width);
        Assert.All(cells.Skip(1), cell => Assert.True(cell.Bounds.Top >= cells[0].Bounds.Bottom && cell.Bounds.Width > 0 && cell.HiddenAfter == 0));
        Assert.Equal(cells[1].Bounds.Width, cells[1].Bounds.Height);
    }

    [Theory]
    [InlineData(9, 4, 4, 4)]   // 8 more than the large one: the strip holds 4 and the last tile says "+4"
    [InlineData(6, 4, 4, 1)]
    [InlineData(5, 4, 4, 0)]
    [InlineData(9, 2, 2, 6)]
    public void TheStripIsLimitedAndCountsTheRest(int images, int strip, int tiles, int hidden)
    {
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange(Aspects(images), 456, 600, strip);
        Assert.Equal(1 + tiles, cells.Count);
        Assert.Equal(hidden, cells[^1].HiddenAfter);
        Assert.All(cells.Take(cells.Count - 1), cell => Assert.Equal(0, cell.HiddenAfter));
        Assert.True(cells[^1].Bounds.Right <= 456 + .001);
    }

    [Fact]
    public void UnknownOrBrokenAspectsFallBackToADefaultShape()
    {
        foreach (double? aspect in new double?[] { null, 0, -1, double.NaN, double.PositiveInfinity })
        {
            InspectorMediaCell cell = Assert.Single(InspectorPostMediaLayout.Arrange(Aspects(1, aspect), 400, 600, 4));
            Assert.True(cell.Bounds.Height > 0 && double.IsFinite(cell.Bounds.Height));
        }
    }

    [Theory]
    [InlineData(0, 400)]
    [InlineData(400, 0)]
    [InlineData(-5, 400)]
    public void NoRoomMeansNoCells(double width, double maxHeight) =>
        Assert.Empty(InspectorPostMediaLayout.Arrange(Aspects(3), width, maxHeight, 4));

    [Fact]
    public void NoImagesMeansNoCellsAndNoHeight()
    {
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange([], 400, 400, 4);
        Assert.Empty(cells);
        Assert.Equal(0, InspectorPostMediaLayout.Height(cells));
    }

    [Theory]
    [InlineData(800, 60, 480)]
    [InlineData(800, 5, 240)]    // below the minimum (30 %) the minimum applies
    [InlineData(800, 400, 720)]  // above the maximum (90 %) the maximum applies
    [InlineData(100, 30, 120)]   // a tiny list still gets a usable image
    [InlineData(0, 60, 288)]     // not measured yet: a default viewport
    public void TheLargeImageMayTakeOnlyItsShareOfTheList(double viewport, int percent, double expected) =>
        Assert.Equal(expected, InspectorPostMediaLayout.MaximumHeight(viewport, percent), 3);

    [Fact]
    public void TheLimitsAreSettingsWithDefaultMinimumAndMaximum()
    {
        Assert.Equal(100, Config.InspectorMediaHeightPercentDefault);
        Assert.Equal(Config.InspectorMediaHeightPercentDefault, Config.InspectorMediaHeightPercentMaximum);
        Assert.True(Config.InspectorMediaStripMinimum < Config.InspectorMediaStripDefault
            && Config.InspectorMediaStripDefault < Config.InspectorMediaStripMaximum);
        Config config = new();
        Assert.Equal(Config.InspectorMediaHeightPercentDefault, config.InspectorMediaHeightPercent);
        Assert.Equal(Config.InspectorMediaStripDefault, config.InspectorMediaStrip);
        config.InspectorMediaHeightPercent = 1;
        config.InspectorMediaStrip = 0;
        Assert.Equal(Config.InspectorMediaHeightPercentMinimum, config.InspectorMediaHeightPercent);
        Assert.Equal(Config.InspectorMediaStripMinimum, config.InspectorMediaStrip);
        config.InspectorMediaHeightPercent = 500;
        config.InspectorMediaStrip = 99;
        Assert.Equal(Config.InspectorMediaHeightPercentMaximum, config.InspectorMediaHeightPercent);
        Assert.Equal(Config.InspectorMediaStripMaximum, config.InspectorMediaStrip);
        Config copy = config.Clone();
        Assert.Equal(config.InspectorMediaHeightPercent, copy.InspectorMediaHeightPercent);
        Assert.Equal(config.InspectorMediaStrip, copy.InspectorMediaStrip);
    }

    [Fact]
    public void AnOpenedReplyCarriesTheReadersDocumentWithClickableQuotes()
    {
        const string quote = "<a href=\"#p101\" class=\"quotelink\">&gt;&gt;101</a>";
        ArchivedThreadView thread = new(new ArchiveThreadSummary(new("4chan", "wg", "100"), "https://boards.4chan.org/wg/thread/100",
            string.Empty, string.Empty, ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 3, 1),
        [
            new("100", 0, PostFieldPresence.All, Html: "Opening"), new("101", 0, PostFieldPresence.All, Html: "First"),
            new("102", 0, PostFieldPresence.All, Html: quote + "<br>Reply text")
        ]);
        InspectorPostProjection projection = InspectorPostProjection.Build(thread, null, 5, ReaderDateStyle.System,
            ReaderSpoilerMode.Hide, CancellationToken.None);

        InspectorRecentPost reply = projection.Recent[0];
        Assert.Equal("102", reply.Id);
        Assert.NotNull(reply.Body);
        ReaderBodyDocument document = reply.Body!.Value;
        Assert.Contains(document.Segments, segment => segment.Kind == ReaderBodySegmentKind.Quote);
        Assert.Contains("Reply text", document.Text);
        // Built once, on demand.
        Assert.Same(document, reply.Body.Value);
    }
}
