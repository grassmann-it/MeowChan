using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

// P-056: the inspector's posts and media share one read per selection state, read the opening and latest posts as a
// point projection, and discard an answer that arrives after a faster selection.
public partial class ReaderAndRasterDeltaTests
{
    private static readonly ResourceId InspectorThreadA = new("4chan", "g", "100");
    private static readonly ResourceId InspectorThreadB = new("4chan", "g", "200");

    [Fact]
    public async Task InspectorPostsAndMediaShareOneCompleteReadPerSelectionState()
    {
        InspectorFakeArchive archive = new();
        using InspectorThreadReads reads = archive.Reads();
        long generation = reads.Select(InspectorStamp(InspectorThreadA, 7));

        // Filters need every post: posts and media ask together and the archive is read once.
        Task<InspectorPostSource?> posts = reads.ReadPostsAsync(generation, 24, needsFull: true, CancellationToken.None);
        Task<ArchivedThreadView?> media = reads.ReadThreadAsync(generation, CancellationToken.None);
        archive.ReleaseFull();
        InspectorPostSource source = Assert.IsType<InspectorPostSource>(await posts);
        Assert.True(source.Complete);
        Assert.Same(source.Thread, await media);
        Assert.Equal(1, reads.FullReads);
        Assert.Equal(0, reads.ExcerptReads);
        Assert.Equal(1, archive.FullCalls);

        // A media-state change of the same capture (one more saved file) keeps the read; posts without filters reuse it too.
        Assert.Equal(generation, reads.Select(InspectorStamp(InspectorThreadA, 7, saved: 1)));
        Assert.True((await reads.ReadPostsAsync(generation, 24, needsFull: false, CancellationToken.None))!.Complete);
        Assert.Same(source.Thread, await reads.ReadThreadAsync(generation, CancellationToken.None));
        Assert.Equal(1, archive.FullCalls);
        Assert.Equal(0, archive.ExcerptCalls);
        Assert.True(reads.SharedReads >= 3);

        // A new capture revision is a new selection state with its own single read.
        long next = reads.Select(InspectorStamp(InspectorThreadA, 8));
        Assert.NotEqual(generation, next);
        InspectorPostSource excerpt = (await reads.ReadPostsAsync(next, 24, needsFull: false, CancellationToken.None))!;
        Assert.False(excerpt.Complete);
        Assert.Equal(1, archive.ExcerptCalls);
        // A smaller post limit is served by the same point projection; the media tab then needs the complete thread once.
        Assert.False((await reads.ReadPostsAsync(next, 10, needsFull: false, CancellationToken.None))!.Complete);
        Assert.Equal(1, archive.ExcerptCalls);
        Assert.NotNull(await reads.ReadThreadAsync(next, CancellationToken.None));
        Assert.True((await reads.ReadPostsAsync(next, 24, needsFull: false, CancellationToken.None))!.Complete);
        Assert.Equal(2, archive.FullCalls);
        Assert.Equal(1, archive.ExcerptCalls);
    }

    [Fact]
    public async Task InspectorReplyGraphIsSharedOnlyWithinItsCaptureGeneration()
    {
        var archive = new InspectorFakeArchive();
        using InspectorThreadReads reads = archive.Reads();
        long first = reads.Select(InspectorStamp(InspectorThreadA, 7));
        ArchivedThreadView thread = (await reads.ReadThreadAsync(first, CancellationToken.None))!;
        Task<ReaderQuoteGraph> one = reads.ReadQuoteGraphAsync(first, thread, CancellationToken.None);
        Task<ReaderQuoteGraph> two = reads.ReadQuoteGraphAsync(first, thread, CancellationToken.None);
        Assert.Same(await one, await two);

        long second = reads.Select(InspectorStamp(InspectorThreadB, 8));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reads.ReadQuoteGraphAsync(first, thread, CancellationToken.None));
        ArchivedThreadView next = (await reads.ReadThreadAsync(second, CancellationToken.None))!;
        ReaderQuoteGraph graph = await reads.ReadQuoteGraphAsync(second, next, CancellationToken.None);
        Assert.NotSame(await one, graph);
        Assert.True(graph.Matches(next));
    }

    [Fact]
    public async Task InspectorLateAnswerOfAFasterSelectionIsDiscarded()
    {
        InspectorFakeArchive archive = new() { HoldFull = true };
        using InspectorThreadReads reads = archive.Reads();
        long first = reads.Select(InspectorStamp(InspectorThreadA, 1));
        Task<ArchivedThreadView?> late = reads.ReadThreadAsync(first, CancellationToken.None);
        await InspectorWaitAsync(() => archive.FullCalls == 1, "the first read to start");

        // The user selects another thread before the first read answers; the old read is cancelled and ends its generation.
        long second = reads.Select(InspectorStamp(InspectorThreadB, 1));
        archive.ReleaseFull(); // The fake ignores cancellation and still answers for thread A.
        ArchivedThreadView? answer = await late;
        Assert.Equal(InspectorThreadA, answer!.Summary.Id);
        Assert.False(reads.Accept(first));
        Assert.Equal(1, reads.Discarded);
        Assert.True(reads.Accept(second));
        Assert.Equal(1, reads.Discarded);
        // The old generation can start no read of its own any more.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reads.ReadThreadAsync(first, CancellationToken.None));

        archive.HoldFull = false;
        Assert.Equal(InspectorThreadB, (await reads.ReadThreadAsync(second, CancellationToken.None))!.Summary.Id);
        reads.Reset();
        Assert.False(reads.Accept(second));
        Assert.Equal(2, reads.Discarded);
    }

    [Fact]
    public async Task InspectorManifestsAreReadOncePerMediaStateAndAgainWhenIncomplete()
    {
        int calls = 0;
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InspectorFakeArchive archive = new();
        using InspectorThreadReads reads = new(archive.ReadFullAsync, archive.ReadExcerptAsync, async (directory, profile, token) =>
        {
            Interlocked.Increment(ref calls);
            await gate.Task.WaitAsync(token);
            throw new IOException("offline fixture directory");
        });
        MainWindow.InspectorThreadStamp stamp = InspectorStamp(InspectorThreadA, 3);
        long generation = reads.Select(stamp);
        string[] directories = ["/fixture/media"];
        Task<InspectorManifestSet> posts = reads.ReadManifestsAsync(generation, stamp, directories, null, CancellationToken.None);
        Task<InspectorManifestSet> media = reads.ReadManifestsAsync(generation, stamp, directories, null, CancellationToken.None);
        gate.SetResult();
        InspectorManifestSet set = await posts;
        Assert.Same(set, await media);
        Assert.False(set.Complete);
        Assert.IsType<IOException>(set.Failure);
        Assert.Equal(1, calls);
        Assert.Equal(1, reads.ManifestReads);

        // An incomplete set is not kept: the directory may come back, the next request reads again.
        await reads.ReadManifestsAsync(generation, stamp, directories, null, CancellationToken.None);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task InspectorPointProjectionOfFiveThousandPostsMatchesTheFullReadProjection()
    {
        using TempDirectory profile = new();
        string media = Path.Combine(profile.Path, "media");
        ResourceId thread = new("4chan", "g", "5000");
        CapturedPost Post(int index, string? html = null) => new((5000 + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
            index, PostFieldPresence.All, DateTimeOffset.UnixEpoch.AddMinutes(index), index == 0 ? "Opening" : null, "Anonymous",
            html ?? "<p>post " + index + " <span class='spoiler'>secret</span></p>", false,
            index % 3 == 0 ? new[] { new CapturedAttachment(0, "m" + index, Url: "https://i.4cdn.org/g/" + index + ".png") }
                : Array.Empty<CapturedAttachment>());
        CapturedThreadSnapshot Snapshot(IReadOnlyList<CapturedPost> posts) => new(thread, "https://boards.4chan.org/g/thread/5000",
            "Inspector", ThreadSourceState.Active, DateTimeOffset.UtcNow, media, posts);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            await catalog.CaptureAsync(Snapshot(Enumerable.Range(0, 5000).Select(index => Post(index)).ToArray()));
        }
        await InspectorAssertSameProjectionAsync(profile.Path, thread);

        // Edit of the opening and the latest post, a deleted reply: the projection follows them exactly.
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            await catalog.CaptureAsync(Snapshot([Post(0, "<p>edited opening</p>"), Post(4999, "<p>edited latest</p>"),
                Post(4995) with { IsDeleted = true }]) with { CapturedAt = DateTimeOffset.UtcNow.AddMinutes(1) });
        }
        InspectorPostProjection edited = await InspectorAssertSameProjectionAsync(profile.Path, thread);
        Assert.Equal("5000", edited.Opening!.Post.PostId);
        Assert.Equal("<p>edited opening</p>", edited.Opening.Post.Html);
        Assert.Equal("9999", edited.Recent[0].Id);
    }

    private static async Task<InspectorPostProjection> InspectorAssertSameProjectionAsync(string profile, ResourceId thread)
    {
        const int limit = Config.InspectorPostLimitDefault;
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile);
        ArchivedThreadView full = (await reader.ReadThreadAsync(thread))!;
        ArchivedThreadExcerpt excerpt = (await reader.ReadThreadExcerptAsync(thread, limit))!;
        Assert.Equal(limit + 1, excerpt.Posts.Count);
        InspectorPostProjection expected = InspectorPostProjection.Build(full, null, limit, ReaderDateStyle.System,
            ReaderSpoilerMode.Hide, CancellationToken.None);
        InspectorPostProjection actual = InspectorPostProjection.Build(excerpt.ToView(), null, limit, ReaderDateStyle.System,
            ReaderSpoilerMode.Hide, CancellationToken.None, complete: false);
        Assert.Equal(expected.Opening!.Post with { Attachments = null }, actual.Opening!.Post with { Attachments = null });
        Assert.Equal(expected.Opening.Post.Attachments!, actual.Opening.Post.Attachments!);
        Assert.Equal(expected.Opening.Body.Text, actual.Opening.Body.Text);
        Assert.Equal(expected.Opening.Metadata, actual.Opening.Metadata);
        Assert.Equal(expected.Opening.PostedFull, actual.Opening.PostedFull);
        Assert.Equal(expected.Recent.Select(post => post with { Body = null }), actual.Recent.Select(post => post with { Body = null }));
        foreach ((InspectorRecentPost expectedPost, InspectorRecentPost actualPost) in expected.Recent.Zip(actual.Recent))
        {
            ReaderBodyDocument expectedBody = expectedPost.Body!.Value, actualBody = actualPost.Body!.Value;
            Assert.Equal(expectedBody.Text, actualBody.Text);
            Assert.Equal(expectedBody.Segments.ToArray(), actualBody.Segments.ToArray());
        }
        Assert.Equal(full.MediaDirectories, excerpt.ToView().MediaDirectories);
        return actual;
    }

    private static async Task InspectorWaitAsync(Func<bool> condition, string what)
    {
        for (int attempt = 0; attempt < 1000 && !condition(); attempt++) await Task.Delay(10);
        Assert.True(condition(), "Timed out waiting for " + what + ".");
    }

    private static MainWindow.InspectorThreadStamp InspectorStamp(ResourceId thread, long revision, int saved = 0) =>
        new(new(42, thread, revision), "/fixture/media", saved, saved);

    private sealed class InspectorFakeArchive
    {
        private TaskCompletionSource _full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _fullCalls, _excerptCalls;
        internal bool HoldFull { get; set; }
        internal int FullCalls => Volatile.Read(ref _fullCalls);
        internal int ExcerptCalls => Volatile.Read(ref _excerptCalls);

        internal InspectorThreadReads Reads() => new(ReadFullAsync, ReadExcerptAsync);

        internal void ReleaseFull() => _full.TrySetResult();

        internal async Task<ArchivedThreadView?> ReadFullAsync(ResourceId thread, CancellationToken token)
        {
            Interlocked.Increment(ref _fullCalls);
            if (HoldFull)
            {
                await _full.Task; // Deliberately ignores the token: a late answer still arrives.
                _full = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            return new ArchivedThreadView(Summary(thread), Posts(thread, 30), ["/fixture/media"]);
        }

        internal Task<ArchivedThreadExcerpt?> ReadExcerptAsync(ResourceId thread, int recent, CancellationToken token)
        {
            Interlocked.Increment(ref _excerptCalls);
            CapturedPost[] all = Posts(thread, 30);
            int[] indexes = new[] { 0 }.Concat(Enumerable.Range(Math.Max(1, all.Length - recent), Math.Min(recent, all.Length - 1))).ToArray();
            return Task.FromResult<ArchivedThreadExcerpt?>(new ArchivedThreadExcerpt(Summary(thread), ["/fixture/media"], null, true, null,
                all.Length, thread.Thread, indexes, indexes.Select(index => all[index]).ToArray()));
        }

        private static ArchiveThreadSummary Summary(ResourceId thread) => new(thread, "https://boards.4chan.org/g/thread/" + thread.Thread,
            "Fixture", "/fixture/media", ThreadSourceState.Active, true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 30, 1);

        private static CapturedPost[] Posts(ResourceId thread, int count) => Enumerable.Range(0, count)
            .Select(index => new CapturedPost((long.Parse(thread.Thread!, System.Globalization.CultureInfo.InvariantCulture) + index)
                .ToString(System.Globalization.CultureInfo.InvariantCulture), index, PostFieldPresence.All, Html: "post " + index))
            .ToArray();
    }
}
