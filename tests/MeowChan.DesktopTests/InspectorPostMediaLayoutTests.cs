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
    [InlineData(643, false, false)]
    [InlineData(643, true, false)]
    [InlineData(644, false, false)]
    [InlineData(644, true, true)]
    [InlineData(659, false, false)]
    [InlineData(659, true, true)]
    [InlineData(660, false, true)]
    [InlineData(660, true, true)]
    public void ColumnsUseSixteenDipOfHysteresisAndReserveTextRoom(double width, bool wasBeside, bool expected)
    {
        bool beside = InspectorPostMediaLayout.PostTextBeside(width, wasBeside);
        Assert.Equal(expected, beside);
        if (beside)
        {
            double media = InspectorPostMediaLayout.PostMediaColumnLimit(width);
            Assert.True(media <= width * .6);
            Assert.True(width - InspectorPostMediaLayout.PostColumnGap - media >= 360);
        }
    }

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
    public void TwoImagesShowOneLargeAcrossThePostWidthAndAFilmstripOfBoth()
    {
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange(Aspects(2), 400, 600, 4);
        Assert.Equal(3, cells.Count);
        Assert.Equal(400, cells[0].Bounds.Width);
        Assert.All(cells.Skip(1), cell => Assert.True(cell.Bounds.Top >= cells[0].Bounds.Bottom && cell.Bounds.Width > 0 && cell.HiddenAfter == 0));
        Assert.Equal(new[] { 0, 1 }, cells.Skip(1).Select(cell => cell.Index).ToArray());
        Assert.Equal(InspectorPostMediaLayout.Gap, cells[2].Bounds.Left - cells[1].Bounds.Right, 3);
    }

    [Fact]
    public void ThreeImagesShowOneLargeAndAFilmstripOfAllThree()
    {
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange(Aspects(3), 456, 600, 4);
        Assert.Equal(4, cells.Count);
        Assert.Equal(456, cells[0].Bounds.Width);
        Assert.All(cells.Skip(1), cell => Assert.True(cell.Bounds.Top >= cells[0].Bounds.Bottom && cell.Bounds.Width > 0 && cell.HiddenAfter == 0));
        Assert.Equal(new[] { 0, 1, 2 }, cells.Skip(1).Select(cell => cell.Index).ToArray());
        Assert.Equal(InspectorPostMediaLayout.FilmstripHeightDefault, cells[1].Bounds.Height, 3);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(9)]
    public void TheFilmstripIncludesEveryMediumOfThePostWithoutTruncation(int images)
    {
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange(Aspects(images), 456, 600, 4);
        Assert.Equal(1 + images, cells.Count);
        Assert.Equal(456, cells[0].Bounds.Width);
        Assert.All(cells, cell => Assert.Equal(0, cell.HiddenAfter));
        Assert.Equal(Enumerable.Range(0, images).ToArray(), cells.Skip(1).Select(cell => cell.Index).ToArray());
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
    [InlineData(800, 40, 100, 760)]
    [InlineData(400, 40, 60, 216)]
    [InlineData(800, 40, 400, 760)]
    [InlineData(100, 20, 30, 24)]
    [InlineData(10, 20, 100, 0)]
    public void InlineHeightSubtractsPostChromeBeforeApplyingTheConfiguredShare(double viewport, double header,
        int percent, double expected) =>
        Assert.Equal(expected, InspectorPostMediaLayout.InlineHeight(viewport, header, percent), 3);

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
