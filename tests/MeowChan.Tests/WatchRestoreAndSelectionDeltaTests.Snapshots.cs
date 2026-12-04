using System.Reflection;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

// P-028: the fast in-memory snapshot drops reply HTML only after a confirmed archive commit.
public sealed partial class WatchRestoreAndSelectionDeltaTests
{
    [Fact]
    public async Task ConfirmedCommitReplacesReplyHtmlWithMarkerAndArchiveKeepsIt()
    {
        using TempDirectory profile = new();
        using StubImageBoard source = OfflineStub();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        SnapshotThread thread = new(source.Board);
        await runtime.BindAsync(thread, profile.Path, restored: false);

        await thread.ObserveAsync(BindingSnapshot(profile.Path));
        CapturedThreadSnapshot latest = ContentOf(thread).LatestForTests!;
        Assert.All(latest.Posts.Where(post => post.PostId != "123"), post =>
        {
            Assert.Null(post.Html);
            Assert.False(post.Fields.HasFlag(PostFieldPresence.Html));
        });
        Assert.Equal("<b>Opening</b> words", latest.Posts.Single(post => post.PostId == "123").Html);
        Assert.Equal(3, latest.Posts.Count);
        Assert.Equal(2, latest.Posts.Single(post => post.PostId == "125").Attachments!.Count);

        // Replaying the marker writes no HTML loss: missing fields are retained by the archive merge.
        await ContentOf(thread).CaptureAsync(null, default, forceLatest: true);
        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        ArchivedThreadView stored = (await reader.ReadThreadAsync(BindThread))!;
        Assert.Equal(new string('r', 4096), stored.Posts.Single(post => post.PostId == "124").Html);
        Assert.Equal("reply with media", stored.Posts.Single(post => post.PostId == "125").Html);
    }

    [Fact]
    public async Task FailedOrDisabledCaptureKeepsTheFullPictureUntilACommitSucceeds()
    {
        using TempDirectory profile = new();
        using StubImageBoard source = OfflineStub();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync();
        SnapshotThread thread = new(source.Board);
        await runtime.BindAsync(thread, profile.Path, restored: true); // capture disabled

        await thread.ObserveAsync(BindingSnapshot(profile.Path));
        Assert.Equal("reply with media", ContentOf(thread).LatestForTests!.Posts.Single(post => post.PostId == "125").Html);

        using SqliteConnection connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = runtime.Catalog.DatabasePath, Pooling = false
        }.ToString());
        connection.Open();
        using (SqliteCommand trigger = connection.CreateCommand())
        {
            trigger.CommandText = "CREATE TRIGGER fail_capture BEFORE INSERT ON archive_posts BEGIN SELECT RAISE(ABORT,'capture failure'); END";
            trigger.ExecuteNonQuery();
        }
        // Late activation with a failing commit: the full observation must survive for the retry.
        await thread.SetCaptureEnabledAsync(true);
        Assert.NotNull(thread.GetSnapshot(new()).Content!.CaptureFailure);
        Assert.Equal("reply with media", ContentOf(thread).LatestForTests!.Posts.Single(post => post.PostId == "125").Html);

        using (SqliteCommand drop = connection.CreateCommand())
        {
            drop.CommandText = "DROP TRIGGER fail_capture";
            drop.ExecuteNonQuery();
        }
        await thread.ObserveAsync(null);
        Assert.Null(thread.GetSnapshot(new()).Content!.CaptureFailure);
        Assert.Null(ContentOf(thread).LatestForTests!.Posts.Single(post => post.PostId == "125").Html);
        await using ArchiveReader reader = await runtime.OpenReaderAsync();
        Assert.Equal("reply with media", (await reader.ReadThreadAsync(BindThread))!.Posts.Single(post => post.PostId == "125").Html);
    }

    [Fact]
    public void CompactFormKeepsOpeningHtmlIdentityOrderAndAttachments()
    {
        CapturedThreadSnapshot full = BindingSnapshot("/tmp/compact");
        CapturedThreadSnapshot compact = ThreadContentContext.CompactCommitted(full);
        Assert.Equal(full.Posts.Select(post => (post.PostId, post.Ordinal)), compact.Posts.Select(post => (post.PostId, post.Ordinal)));
        Assert.Equal(full.Posts[0], compact.Posts[0]);
        for (int index = 0; index < full.Posts.Count; index++)
            Assert.Equal(full.Posts[index].Attachments!, compact.Posts[index].Attachments!);
        Assert.Same(compact, ThreadContentContext.CompactCommitted(compact));
        CapturedPost merged = ArchiveCaptureMerge.MergePost(full.Posts[1], compact.Posts[1]);
        Assert.Equal(full.Posts[1].Html, merged.Html);
        Assert.Equal(full.Posts[1].Fields, merged.Fields);
    }

    private static ThreadContentContext ContentOf(BaseThread thread) => (ThreadContentContext)typeof(BaseThread)
        .GetField("_content", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(thread)!;

    private static StubImageBoard OfflineStub() => new(new DelegateHandler((_, _) =>
        throw new InvalidOperationException("Snapshot fixture must not access the network.")));

    private sealed class SnapshotThread(IBoard board) : BaseThread
    {
        public override IBoard Board => board;
        public override string ThreadId => "123";
        public override string NiceName => Title;
        public override Uri ThreadUri => new("https://stub.test/g/thread/123");
        public override bool SupportsContent => true;
        internal Task ObserveAsync(CapturedThreadSnapshot? observation, CancellationToken token = default) => CaptureContentAsync(observation, token);
    }
}
