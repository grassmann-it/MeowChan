using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

public sealed class InspectorPostProjectionTests
{
    [Fact]
    public void OpeningPostUsesReaderFormattingAndRecentLimitSkipsConcealedPosts()
    {
        ArchivedThreadView thread = Thread("100",
            Post("100", "Opening<br><span class='quote'>&gt;green</span><br>https://example.org"),
            Post("101", "Old reply"), Post("102", "Visible <span class='spoiler'>secret</span>"),
            Post("103", "Stubbed reply"), Post("104", "Hidden reply"), Post("105", "Latest reply"));
        ReaderPostVerdict[] verdicts = new ReaderPostVerdict[thread.PostCount];
        verdicts[3] = new(ReaderPostVisibility.Stub, ReaderPostMarks.None, null);
        verdicts[4] = new(ReaderPostVisibility.Hidden, ReaderPostMarks.None, null);

        InspectorPostProjection projection = InspectorPostProjection.Build(thread, verdicts, 2,
            ReaderDateStyle.System, ReaderSpoilerMode.Hide, CancellationToken.None);

        InspectorOpeningPost opening = Assert.IsType<InspectorOpeningPost>(projection.Opening);
        Assert.Equal("100", opening.Post.PostId);
        Assert.Contains(opening.Body.Segments, segment => segment.Kind == ReaderBodySegmentKind.Greentext);
        Assert.Contains(opening.Body.Segments, segment => segment.Link?.Host == "example.org");
        Assert.Equal(new[] { "105", "102" }, projection.Recent.Select(post => post.Id));
        Assert.Contains("Visible", projection.Recent[1].Excerpt);
        Assert.DoesNotContain("secret", projection.Recent[1].Excerpt);

        verdicts[0] = new(ReaderPostVisibility.Stub, ReaderPostMarks.None, null);
        Assert.Null(InspectorPostProjection.Build(thread, verdicts, 2, ReaderDateStyle.System,
            ReaderSpoilerMode.Hide, CancellationToken.None).Opening);
    }

    [Fact]
    public void PartialCaptureDoesNotPromoteAReplyToOpeningPost()
    {
        ArchivedThreadView thread = Thread("100", Post("101", "Reply"));
        InspectorPostProjection projection = InspectorPostProjection.Build(thread, null, 5,
            ReaderDateStyle.System, ReaderSpoilerMode.Hide, CancellationToken.None);

        Assert.Null(projection.Opening);
        Assert.Equal("101", Assert.Single(projection.Recent).Id);
    }

    [Fact]
    public void MediaOnlyKeepsTheOpeningPostAndExcludesTextOnlyRepliesFromJumps()
    {
        ArchivedThreadView thread = Thread("100", Post("100", "Opening"),
            Post("101", "Text only"), Post("102", "With media") with { Attachments = [new CapturedAttachment(0, "file")] });
        ReaderPostVerdict[]? verdicts = InspectorPostProjection.Classify(thread, CompiledPostFilters.Empty,
            CancellationToken.None, mediaOnly: true);

        InspectorPostProjection projection = InspectorPostProjection.Build(thread, verdicts, 5,
            ReaderDateStyle.System, ReaderSpoilerMode.Hide, CancellationToken.None);
        Assert.Equal("100", projection.Opening!.Post.PostId);
        Assert.Equal("102", Assert.Single(projection.Recent).Id);
        Assert.False(InspectorPostProjection.IsShown(verdicts, thread.FindPostIndex("101")));
    }

    [Fact]
    public void MediaCompletionChangesThumbnailInputsAndKeepsTheTextCapture()
    {
        MainWindow.InspectorThreadStamp first = new(new(42, new("4chan", "wg", "100"), 7), "/fixture", 0, 0);
        MainWindow.InspectorThreadStamp completed = first with { Saved = 1, Transferred = 1 };
        Assert.NotEqual(first, completed);
        Assert.Equal(first.Content, completed.Content);
        Assert.NotEqual(first.Content, completed.Content with { Revision = 8 });
    }

    [Fact]
    public async Task GalleryContentSnapshotRetriesAChangedGenerationOnTheWorker()
    {
        long generation = 0;
        int reads = 0;
        int caller = Environment.CurrentManagedThreadId;
        MainWindow.GalleryContentSnapshot? result = await MainWindow.GalleryContentSnapshot.ReadAsync(
            () => Interlocked.Read(ref generation), () =>
            {
                if (Interlocked.Increment(ref reads) == 1)
                {
                    Assert.NotEqual(caller, Environment.CurrentManagedThreadId);
                    Interlocked.Increment(ref generation);
                }
                return null;
            }, () => true);
        Assert.Equal(2, reads);
        Assert.Equal(1, result!.Generation);
    }

    private static ArchivedThreadView Thread(string id, params CapturedPost[] posts) =>
        new(new ArchiveThreadSummary(new("4chan", "wg", id), "https://boards.4chan.org/wg/thread/" + id, string.Empty,
            string.Empty, ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, posts.Length, 1), posts);

    private static CapturedPost Post(string id, string html) => new(id, 0, PostFieldPresence.All, Html: html);
}
