using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

public sealed class ReaderChangesAndTextBookmarkTests
{
    [Fact]
    public void ComparesObservedTextAndSeparatesBackfilledPostFromChanges()
    {
        ResourceId id = new("4chan", "g", "100");
        ArchivedThreadView View(long revision, params CapturedPost[] posts)
            => new(new(id, "", "", "", ThreadSourceState.Active, true, default, null, posts.Length, revision), posts);

        ArchivedThreadView baseline = View(10,
            new("100", 0, PostFieldPresence.Html, Html: "<p>before</p>"),
            new("102", 1, PostFieldPresence.Html, Html: "<b>same</b>"),
            new("103", 2, PostFieldPresence.None),
            new("104", 3, PostFieldPresence.Html, Html: "retained"),
            new("105", 4, PostFieldPresence.Subject, Subject: "previous title"),
            new("106", 5, PostFieldPresence.Html, Html: "was deleted"));

        ArchivedThreadView updated = View(11,
            new("100", 0, PostFieldPresence.Html, Html: "<p>after</p>"),
            new("101", 1, PostFieldPresence.Html, Html: "backfill"),
            new("102", 2, PostFieldPresence.Html, Html: "<i>same</i>"),
            new("103", 3, PostFieldPresence.Html, Html: "learned"),
            ArchiveCaptureMerge.MergePost(baseline.Posts[3], new("104", 4, PostFieldPresence.Author, Author: "someone")),
            new("105", 5, PostFieldPresence.Subject),
            new("106", 6, PostFieldPresence.IsDeleted | PostFieldPresence.Html, IsDeleted: true));

        Assert.Equal(new[]
        {
            new ReaderPostChange("100", false, ReaderChangedText.Body),
            new ReaderPostChange("101", true),
            new ReaderPostChange("105", false, ReaderChangedText.Subject)
        }, ReaderThreadChanges.Compare(baseline, updated));
        Assert.Equal("101", ReaderThreadChanges.NewPostForRefresh(baseline, updated, latest: false));
        Assert.Equal("101", ReaderThreadChanges.NewPostForRefresh(baseline, updated, latest: true));
        Assert.Empty(ReaderThreadChanges.Compare(updated, baseline));
        Assert.Empty(ReaderThreadChanges.Compare(baseline, baseline));
        Assert.Equal(new ReaderPostChange("100", false, ReaderChangedText.Body),
            Assert.Single(ReaderThreadChanges.Compare(baseline, View(12, updated.Posts[0]))));
    }

    [Fact]
    public void DisplayAnnotationsDoNotEnterTheFingerprintAndSpoilersCannotBeAnchored()
    {
        const string body = "Here >>1 then 🙂.";
        ReaderBodyDocument display = new("Here >>1 (OP) then 🙂.",
        [
            new(ReaderBodySegmentKind.Text, 0, 5),
            new(ReaderBodySegmentKind.Quote, 5, 3),
            new(ReaderBodySegmentKind.QuoteMarker, 8, 5),
            new(ReaderBodySegmentKind.Text, 13, 9)
        ], false);

        Assert.Equal((5, 8), ReaderBookmarkText.SourceRange(display, 5, 18));
        Assert.Null(ReaderBookmarkText.SourceRange(display, 8, 13));
        PostBookmarkTextAnchor anchor = PostBookmarkTextAnchor.Create(body, 5, 13)!;
        Assert.Equal(5, anchor.Locate(body));
        Assert.Equal(new[] { (5, 3), (13, 5) }, ReaderBookmarkText.DisplayRanges(display, 5, 8));

        ReaderBodyDocument hidden = display with
        {
            Segments = display.Segments.Select(segment => segment.Start == 13
                ? segment with { Style = ArchiveTextStyle.Spoiler } : segment).ToArray()
        };
        Assert.Null(ReaderBookmarkText.SourceRange(hidden, 5, 18));
        Assert.Empty(ReaderBookmarkText.DisplayRanges(hidden, 5, 8));
    }
}
