using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

// Every check of a watch reads the journal row of each of its media and asks for the owner once per medium. Both
// point reads compiled their statement anew for every call and wrapped it in a transaction of its own. The session
// reader now keeps the two statements compiled; what they return, including later writes, is unchanged.
public sealed class WorkPointReadReuseTests
{
    private const string Url = "https://stub.test/g/thread/123";

    [Fact]
    public void MediaAndOwnerPointReadsCompileOncePerReaderAndSeeEveryLaterWrite()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(Watch(profile.Path, 1));
        MediaWork first = Media(profile.Path, "a"), second = Media(profile.Path, "b");
        Assert.True(work.CommitMedia(first));
        Assert.True(work.CommitMedia(second));
        IConditionalWorkStateStore reads = work;
        ProfileSqliteSession session = work.DatabaseSession;

        long reuses = session.ReaderCommandReuses;
        long points = work.QueryCounts.MediaPointReads;
        Assert.Equal("a", reads.FindMedia(MediaWorkKey.Of(first))?.MediaIdentifier);
        long afterFirst = session.ReaderCommandReuses, readers = session.Counters.ReaderOpens;
        Assert.Equal("b", reads.FindMedia(MediaWorkKey.Of(second))?.MediaIdentifier);
        Assert.Null(reads.FindMedia(MediaWorkKey.Of(Media(profile.Path, "missing"))));
        Assert.Equal("a", reads.FindMedia(MediaWorkKey.Of(first))?.MediaIdentifier);
        // The first read compiled the statement (unless an earlier read of this session already had); the others reused it.
        Assert.Equal(3, session.ReaderCommandReuses - afterFirst);
        Assert.InRange(afterFirst - reuses, 0, 1);
        Assert.Equal(4, work.QueryCounts.MediaPointReads - points);

        // A kept statement reads what the writer committed since, and a row that exists by now.
        Assert.True(work.CommitMedia(first with { Attempts = 3 }));
        Assert.Equal(3, reads.FindMedia(MediaWorkKey.Of(first))?.Attempts);
        MediaWork third = Media(profile.Path, "missing");
        Assert.True(work.CommitMedia(third));
        Assert.Equal("missing", reads.FindMedia(MediaWorkKey.Of(third))?.MediaIdentifier);
        // Another generation or target of the same medium is another row.
        Assert.Null(reads.FindMedia(MediaWorkKey.Of(first with { Generation = 2 })));
        Assert.Null(reads.FindMedia(MediaWorkKey.Of(first with { DestinationPath = first.DestinationPath + ".other" })));

        long ownerReuses = session.ReaderCommandReuses, facts = work.OwnerFactReads;
        Assert.Equal((WorkOwner?)new WorkOwner(1, WorkIntent.Watching), work.FindOwner(Url));
        long afterOwner = session.ReaderCommandReuses;
        Assert.Equal((WorkOwner?)new WorkOwner(1, WorkIntent.Watching), work.FindOwner(Url));
        Assert.Null(work.FindOwner("https://stub.test/g/thread/999"));
        Assert.InRange(afterOwner - ownerReuses, 0, 1);
        // The unknown watch reused the facts statement and then took the strict full read, which is not kept.
        Assert.Equal(2, session.ReaderCommandReuses - afterOwner);
        Assert.Equal(2, work.OwnerFactReads - facts);

        // The owner statement sees a new generation and a suppression at once.
        work.CommitIntent(Watch(profile.Path, 2) with { Intent = WorkIntent.Suppressed });
        Assert.Equal((WorkOwner?)new WorkOwner(2, WorkIntent.Suppressed), work.FindOwner(Url));
        // All of it ran on the one reader connection of the session.
        Assert.Equal(readers, session.Counters.ReaderOpens);
    }

    [Fact]
    public void ANewReaderConnectionCompilesItsOwnStatementsAndAnExternalWriteIsRead()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(Watch(profile.Path, 1));
        MediaWork media = Media(profile.Path, "a");
        Assert.True(work.CommitMedia(media));
        IConditionalWorkStateStore reads = work;
        ProfileSqliteSession session = work.DatabaseSession;
        Assert.Equal(0, reads.FindMedia(MediaWorkKey.Of(media))?.Attempts);
        Assert.Equal(0, reads.FindMedia(MediaWorkKey.Of(media))?.Attempts);

        // Closing the session connections releases the kept statements with their reader.
        long opens = session.Counters.ReaderOpens, reuses = session.ReaderCommandReuses;
        session.Quiesce(strict: true);
        Assert.Equal(0, reads.FindMedia(MediaWorkKey.Of(media))?.Attempts);
        Assert.Equal(opens + 1, session.Counters.ReaderOpens);
        Assert.Equal(reuses, session.ReaderCommandReuses);
        Assert.Equal(0, reads.FindMedia(MediaWorkKey.Of(media))?.Attempts);
        Assert.Equal(reuses + 1, session.ReaderCommandReuses);

        // A row deleted behind the store's back is gone for the kept statement as well.
        session.Quiesce(strict: true);
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(profile.Path, "work-state.sqlite"), Pooling = false }.ToString()))
        {
            db.Open();
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = "DELETE FROM work_media WHERE media_id='a'";
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        Assert.Null(reads.FindMedia(MediaWorkKey.Of(media)));
        Assert.Null(reads.FindMedia(MediaWorkKey.Of(media)));
    }

    private static WorkResource Watch(string root, long generation) => new()
    { Url = Url, OutputRoot = root, Generation = generation, Intent = WorkIntent.Watching, IsThread = true };

    private static MediaWork Media(string root, string id) => new()
    {
        ResourceUrl = Url, Generation = 1, MediaIdentifier = id, DestinationPath = Path.Combine(root, "media", id + ".png"),
        DownloadUrl = $"https://stub.test/{id}.png", Status = MediaWorkStatus.Waiting
    };
}
