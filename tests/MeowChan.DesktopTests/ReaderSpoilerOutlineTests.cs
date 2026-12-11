using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

// Hidden spoilers need a 1-dip outline around the area each run paints. The reader smokes check
// the resolved brush, hidden run and visible outline against the card in the chosen scheme.
[Collection("Avalonia global state")]
public sealed class ReaderSpoilerOutlineTests
{
    private static readonly ResourceId Thread = new("4chan", "g", "100");

    private static ArchiveQuoteRow Quote(string label) => new(new ArchiveQuote(
        new ArchivePostId(Thread, "105"), new ArchivePostId(Thread, label.TrimStart('>')), label, null));

    private static List<(int Start, int End)> Ranges(ReaderBodyDocument document)
    {
        List<(int Start, int End)> ranges = [(99, 100)]; // Cleared first.
        ReaderSpoilerOutline.Ranges(document, ranges);
        return ranges;
    }

    [Fact]
    public void ASpoilerCutByAReferenceOrALinkIsOneRangeAndSeparateSpoilersStaySeparate()
    {
        const string text = "a >>101 b and c https://example.org/x d";
        ArchiveTextMark[] marks = [new(ArchiveTextMarkKind.Spoiler, 0, 9), new(ArchiveTextMarkKind.Spoiler, 14, 24)];
        ReaderBodyDocument document = ReaderBodyFormatting.Format(text, [Quote(">>101")], marks);
        Assert.True(document.Segments.Count(segment => segment.IsSpoiler) > 2); // The reference and the link cut the spoilers.
        Assert.Equal(new List<(int Start, int End)> { (0, 9), (14, 38) }, Ranges(document));
    }

    [Fact]
    public void ABodyWithoutFormattingOrSpoilersHasNoRanges()
    {
        Assert.Empty(Ranges(ReaderBodyFormatting.Format("plain text", [])));
        Assert.Empty(Ranges(ReaderBodyFormatting.Format(">green\nno spoiler", [])));
        List<(int Start, int End)> ranges = [(1, 2)];
        ReaderSpoilerOutline.Ranges(null, ranges);
        Assert.Empty(ranges);
    }

    [Fact]
    public void RunsThatTouchOnOneLineBecomeOneBoxButOtherLinesAndGapsStayApart()
    {
        List<Rect> areas = [new Rect(0, 0, 30, 18)]; // A box of the previous line: never merged.
        int lineFirst = areas.Count;
        ReaderSpoilerOutline.Add(areas, lineFirst, new Rect(10, 20, 20, 17));
        ReaderSpoilerOutline.Add(areas, lineFirst, new Rect(30.3, 19, 15, 19)); // The next run (other font height) touches it.
        ReaderSpoilerOutline.Add(areas, lineFirst, new Rect(60, 20, 10, 17)); // A gap: a second spoiler on the same line.
        ReaderSpoilerOutline.Add(areas, lineFirst, new Rect(45, 20, 15, 17)); // Bridges both boxes (right-to-left order).
        ReaderSpoilerOutline.Add(areas, lineFirst, new Rect(80, 20, 0.2, 17)); // A line break: no width, no box.
        Assert.Equal(new[] { new Rect(0, 0, 30, 18), new Rect(10, 19, 60, 19) }, areas);
    }

    [Theory]
    [InlineData(1.0, 10.5, 20.5, 29, 15)]
    [InlineData(2.0, 10.5, 21, 29.5, 14.5)]
    public void TheStrokeCoversTheOutermostDevicePixelsOfTheArea(double scale, double x, double y, double width, double height)
    {
        Rect stroke = ReaderSpoilerOutline.Stroke(new Rect(10.2, 20.4, 30.1, 15.7), scale);
        Assert.Equal(new Rect(x, y, width, height), stroke);
        Assert.Equal(new Rect(0.5, 0.5, 0, 0), ReaderSpoilerOutline.Stroke(new Rect(0, 0, 0.4, 0.4), double.NaN)); // Never negative.
    }

    // The outline is the theme's interactive outline colour, drawn only while the spoilers are hidden and after the text (so the
    // selection highlight and the hidden text colour stay as they were); the run background stays the spoiler area.
    [Fact]
    public void TheBodyStrokesEveryHiddenSpoilerBoxAfterTheText() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Color outlineColor = Colors.DeepPink;
        Color bookmarkColor = Colors.DodgerBlue;
        const string text = "before secret after";
        ReaderBodyTextBlock body = new()
        {
            Document = ReaderBodyFormatting.Format(text, [], [new(ArchiveTextMarkKind.Spoiler, 7, 6)])
        };
        body.SetBookmarkRanges([(0, 6)]);
        Window window = new() { Width = 400, Height = 200, Content = body };
        window.Resources["Reader.Link"] = new SolidColorBrush(bookmarkColor);
        window.Resources["Reader.Border"] = new SolidColorBrush(outlineColor);
        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(bookmarkColor, Assert.IsAssignableFrom<ISolidColorBrush>(body.SelectionBrush).Color);
            Assert.Equal(outlineColor, Assert.IsAssignableFrom<ISolidColorBrush>(body.SpoilerOutlineBrush).Color);

            IReadOnlyList<Rect> expectedBoxes = body.SpoilerOutlineAreas;
            Assert.NotEmpty(expectedBoxes);

            Drawing[] hiddenOps = RenderDrawings(body);
            int[] textOrFillIndices = Indices(hiddenOps, op => op is not GeometryDrawing
                || op is GeometryDrawing { Brush: not null, Pen: null });
            int[] bookmarkIndices = Indices(hiddenOps, op => op is GeometryDrawing { Brush: null, Pen: { Thickness: 2, Brush: ISolidColorBrush b } }
                && b.Color == bookmarkColor);
            int[] outlineIndices = Indices(hiddenOps, op => op is GeometryDrawing { Brush: null, Pen: { Thickness: 1, Brush: ISolidColorBrush b } }
                && b.Color == outlineColor);

            Assert.NotEmpty(textOrFillIndices);
            Assert.NotEmpty(bookmarkIndices);
            Assert.Equal(expectedBoxes.Count, outlineIndices.Length);
            Assert.True(textOrFillIndices.Max() < bookmarkIndices.Min(),
                "Bookmark underlines must be drawn after the text layout.");
            Assert.True(bookmarkIndices.Max() < outlineIndices.Min(),
                "Hidden spoiler outlines must be drawn after the text layout and bookmark underlines.");

            body.SpoilersRevealed = true;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(body.SpoilerOutlineAreas);

            Drawing[] revealedOps = RenderDrawings(body);
            int[] revealedOutlines = Indices(revealedOps, op => op is GeometryDrawing { Brush: null, Pen: { Thickness: 1, Brush: ISolidColorBrush b } }
                && b.Color == outlineColor);
            Assert.Empty(revealedOutlines);
            Assert.NotEmpty(Indices(revealedOps, op => op is not GeometryDrawing || op is GeometryDrawing { Brush: not null, Pen: null }));
        }
        finally { window.Close(); }

        static Drawing[] RenderDrawings(Control control)
        {
            DrawingGroup group = new();
            using (DrawingContext context = group.Open()) control.Render(context);
            return Flatten(group).ToArray();
        }

        static IEnumerable<Drawing> Flatten(DrawingGroup group)
        {
            foreach (Drawing child in group.Children)
            {
                if (child is DrawingGroup nested)
                {
                    foreach (Drawing inner in Flatten(nested)) yield return inner;
                }
                else yield return child;
            }
        }

        static int[] Indices(Drawing[] ops, Func<Drawing, bool> predicate) =>
            ops.Select((op, index) => (op, index)).Where(item => predicate(item.op)).Select(item => item.index).ToArray();
    });
}
