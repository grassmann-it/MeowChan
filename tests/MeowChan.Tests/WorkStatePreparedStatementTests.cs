using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class WorkStatePreparedStatementTests
{
    private const string Url = "https://stub.test/g/thread/700";

    [Fact]
    public void RepeatedWorkReadsAndWritesReusePreparedStatementsAcrossOperations()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        IConditionalWorkStateStore conditional = store;

        WorkResource initial = Resource(temp.Path, Url, generation: 1);
        store.CommitIntent(initial);
        WorkResource updated = initial with { Discovered = true };
        Assert.NotNull(store.CommitState(updated));

        List<MediaWork> seeded = new();
        for (int index = 0; index < 20; index++)
        {
            MediaWork item = Media(temp.Path, Url, generation: 1, id: "m-" + index, attempts: 0);
            Assert.True(store.CommitMedia(item));
            seeded.Add(item);
        }

        // Batch conditional update reuses prepared FindOwner/FindMedia/WriteMedia across all rows.
        List<(MediaWork Next, MediaWork Expected)> batch = seeded
            .Select(item => (item with { Attempts = 1 }, item))
            .ToList();
        List<MediaWork> committed = store.TryCommitMediaBatchCore(Url, 1, batch);
        Assert.Equal(20, committed.Count);

        // Repeated point reads, batch reads and projection checks hit the reader/writer prepared caches.
        for (int round = 0; round < 5; round++)
        {
            Assert.Equal(1L, store.FindOwner(Url)?.Generation);
            Assert.Equal(Url, conditional.FindResource(Url)?.Url);
            Assert.Equal(20, store.LoadMedia(Url, 1).Count);
            _ = store.ReadProjectionVersion();
            foreach (MediaWork item in committed)
            {
                MediaWork? found = conditional.FindMedia(MediaWorkKey.Of(item));
                Assert.NotNull(found);
                Assert.Equal(1, found!.Attempts);
            }
        }

        var counters = store.DatabaseSession.Counters;
        var prepared = store.DatabaseSession.PreparedStats;
        Assert.Equal((1L, 1L, 0L), (counters.WriterOpens, counters.ReaderOpens, counters.TransientOpens));
        Assert.True(prepared.Hits >= 150, $"Expected high prepared statement reuse, got {prepared}.");
        Assert.InRange(prepared.Misses, 1, 16);
        Assert.InRange(prepared.CachedCount, 1, ProfileSqliteSession.MaxPreparedCommandsPerConnection * 2);
    }

    [Fact]
    public void ReusedPreparedReadsObserveSubsequentWritesDifferentKeysAndExternalDeletes()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        IConditionalWorkStateStore conditional = store;

        store.CommitIntent(Resource(temp.Path, Url, generation: 1));
        MediaWork first = Media(temp.Path, Url, generation: 1, id: "a", attempts: 1);
        MediaWork second = Media(temp.Path, Url, generation: 1, id: "b", attempts: 2);
        MediaWorkKey firstKey = MediaWorkKey.Of(first);
        MediaWorkKey secondKey = MediaWorkKey.Of(second);

        Assert.Null(conditional.FindMedia(firstKey));
        Assert.True(store.CommitMedia(first));
        Assert.Equal(1, conditional.FindMedia(firstKey)?.Attempts);

        // Updating row and inserting another key must be immediately visible through the same prepared statement.
        MediaWork nextFirst = first with { Attempts = 4 };
        Assert.True(conditional.TryCommitMedia(nextFirst, first));
        Assert.True(store.CommitMedia(second));
        Assert.Equal(4, conditional.FindMedia(firstKey)?.Attempts);
        Assert.Equal(2, conditional.FindMedia(secondKey)?.Attempts);

        // Advancing generation keeps old generation rows isolated from the new generation lookup.
        store.CommitIntent(Resource(temp.Path, Url, generation: 2));
        Assert.Equal(2L, store.FindOwner(Url)?.Generation);
        Assert.Null(conditional.FindMedia(firstKey with { Generation = 2 }));

        // External deletion (after drain) is reflected without stale statement results.
        lease.RunExclusive(() => { using var drain = lease.DrainDatabaseSessions(); return true; });
        using (SqliteConnection external = new(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(temp.Path, "work-state.sqlite"), Pooling = false }.ToString()))
        {
            external.Open();
            using SqliteCommand delete = external.CreateCommand();
            delete.CommandText = "DELETE FROM work_media WHERE media_id='b'";
            Assert.Equal(1, delete.ExecuteNonQuery());
        }
        Assert.Null(conditional.FindMedia(secondKey));
        Assert.Equal(4, conditional.FindMedia(firstKey)?.Attempts);
    }

    [Fact]
    public void QuiesceDisposesPreparedStatementsAndShutdownReadsStayTransient()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            WorkStateStore store = new(profile, lease);
            IConditionalWorkStateStore conditional = store;
            store.CommitIntent(Resource(profile, Url, generation: 1));
            MediaWork item = Media(profile, Url, generation: 1, id: "m1", attempts: 2);
            Assert.True(store.CommitMedia(item));
            Assert.Equal(2, conditional.FindMedia(MediaWorkKey.Of(item))?.Attempts);
            Assert.True(store.DatabaseSession.PreparedStats.CachedCount > 0);

            // Draining must finalize every prepared statement before closing and checkpointing to DELETE.
            lease.RunExclusive(() => { using var drain = lease.DrainDatabaseSessions(); return true; });
            Assert.Equal(0L, store.DatabaseSession.PreparedStats.CachedCount);
            Assert.False(File.Exists(Path.Combine(profile, "work-state.sqlite-wal")));
            Assert.False(File.Exists(Path.Combine(profile, "work-state.sqlite-shm")));

            // Reopening after drain re-prepares cleanly and serves cached hits again.
            long missesBefore = store.DatabaseSession.PreparedStats.Misses;
            Assert.Equal(2, conditional.FindMedia(MediaWorkKey.Of(item))?.Attempts);
            Assert.Equal(2, conditional.FindMedia(MediaWorkKey.Of(item))?.Attempts);
            Assert.True(store.DatabaseSession.PreparedStats.Misses > missesBefore);
            Assert.True(store.DatabaseSession.PreparedStats.CachedCount > 0);

            // After shutdown, prepared cache is empty and transient reads still work.
            lease.Admission.CompleteStartup();
            lease.Admission.BeginShutdown();
            lease.Admission.CompleteShutdown();
            Assert.Equal(0L, store.DatabaseSession.PreparedStats.CachedCount);
            Assert.Equal(2, conditional.FindMedia(MediaWorkKey.Of(item))?.Attempts);
            Assert.Equal(0L, store.DatabaseSession.PreparedStats.CachedCount);
            Assert.Equal(1L, store.DatabaseSession.Counters.TransientOpens);
        }

        // No lingering native statements or handles block moving the closed profile directory.
        string moved = Path.Combine(temp.Path, "moved");
        Directory.Move(profile, moved);
        Assert.True(File.Exists(Path.Combine(moved, "work-state.sqlite")));
    }

    [Fact]
    public void UnreadableOwnerRowStillFailsStrictFallbackWithoutPoisoningPreparedReader()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore store = new(temp.Path, lease);
        string badUrl = "https://stub.test/g/thread/bad";
        store.CommitIntent(Resource(temp.Path, Url, generation: 1));
        Assert.Equal(1L, store.FindOwner(Url)?.Generation);

        using (var writer = store.DatabaseSession.Write())
        using (SqliteCommand insert = writer.CreateCommand())
        {
            insert.CommandText = "INSERT INTO work_resources(url,payload) VALUES($url,'not-json')";
            insert.Parameters.AddWithValue("$url", badUrl);
            insert.ExecuteNonQuery();
        }

        Assert.ThrowsAny<Exception>(() => store.FindOwnerSummary(badUrl));
        // Valid rows continue working through the prepared statement after a fallback failure.
        Assert.Equal(1L, store.FindOwnerSummary(Url)?.Generation);
    }

    private static WorkResource Resource(string directory, string url, long generation) => new()
    {
        Url = url, OutputRoot = directory, Generation = generation, Intent = WorkIntent.Watching, IsThread = true
    };

    private static MediaWork Media(string directory, string url, long generation, string id, int attempts) => new()
    {
        ResourceUrl = url, Generation = generation, MediaIdentifier = id,
        DestinationPath = Path.Combine(directory, id + ".bin"),
        DownloadUrl = "https://stub.test/" + id + ".bin", Status = MediaWorkStatus.Waiting, Attempts = attempts
    };
}
