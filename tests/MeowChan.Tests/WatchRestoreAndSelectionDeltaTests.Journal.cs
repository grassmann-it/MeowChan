using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

// P-029: during startup each stable journal row is parsed and validated once; changed or damaged rows are not shared.
public sealed partial class WatchRestoreAndSelectionDeltaTests
{
    private const string JournalUrl = "https://stub.test/g/thread/123";

    [Fact]
    public void SharingScopeParsesEachStableJournalRowOnce()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        SeedJournal(work, profile.Path, 10);

        using (work.ShareValidatedPayloads())
        {
            long before = work.PayloadParses;
            Assert.Single(work.LoadResources());
            IReadOnlyList<MediaWork> first = work.LoadMedia(JournalUrl, 1);
            Assert.Equal(11, work.PayloadParses - before); // one resource + ten media rows

            // Prune, restore, BindWork and activation read again: no further parse for identical payloads.
            Assert.Single(work.LoadResources());
            IReadOnlyList<MediaWork> second = work.LoadMedia(JournalUrl, 1);
            Assert.Equal(11, work.PayloadParses - before);
            Assert.True(work.SharedPayloadHits >= 11);
            for (int index = 0; index < first.Count; index++) Assert.Same(first[index], second[index]);
        }

        // Outside the scope nothing is retained and every read parses again.
        long outside = work.PayloadParses;
        work.LoadMedia(JournalUrl, 1);
        Assert.Equal(10, work.PayloadParses - outside);
    }

    [Fact]
    public void RowChangedSinceRestoreIsReparsedAndNeverServedFromItsOldPayload()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        SeedJournal(work, profile.Path, 2);
        using IDisposable scope = work.ShareValidatedPayloads();
        MediaWork original = work.LoadMedia(JournalUrl, 1)[0];

        Assert.True(work.CommitMedia(original with { Attempts = 3, Failure = "changed since restore" }));
        long before = work.PayloadParses;
        MediaWork reloaded = work.LoadMedia(JournalUrl, 1)[0];
        Assert.Equal(1, work.PayloadParses - before); // only the changed row is parsed again
        Assert.Equal(3, reloaded.Attempts);
        Assert.Equal("changed since restore", reloaded.Failure);
    }

    [Fact]
    public void DamagedResourceRowStaysIsolatedAndIsNeverCached()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        SeedJournal(work, profile.Path, 1);
        using (SqliteConnection connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(profile.Path, "work-state.sqlite"), Pooling = false
        }.ToString()))
        {
            connection.Open();
            using SqliteCommand damage = connection.CreateCommand();
            damage.CommandText = "INSERT INTO work_resources(url,payload) VALUES('https://stub.test/g/thread/999','{not json')";
            damage.ExecuteNonQuery();
        }
        using IDisposable scope = work.ShareValidatedPayloads();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            WorkResourceLoad load = WorkStateAccess.For(work).LoadReadableResources();
            Assert.Equal(JournalUrl, Assert.Single(load.Resources).Url);
            Assert.Equal("https://stub.test/g/thread/999", Assert.Single(load.Unreadable).Url);
        }
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => work.LoadResources());
    }

    [Fact]
    public void NestedSharingScopesEndOnlyWithTheOutermostAndDoubleDisposeIsHarmless()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        SeedJournal(work, profile.Path, 1);
        IDisposable outer = work.ShareValidatedPayloads();
        IDisposable inner = work.ShareValidatedPayloads();
        work.LoadMedia(JournalUrl, 1);
        inner.Dispose();
        inner.Dispose();
        long before = work.PayloadParses;
        work.LoadMedia(JournalUrl, 1);
        Assert.Equal(0, work.PayloadParses - before);
        outer.Dispose();
        work.LoadMedia(JournalUrl, 1);
        Assert.Equal(1, work.PayloadParses - before);
    }

    [Fact]
    public void ResourceAndMediaCompeteForOneBudgetAndOversizedRowsStillLoad()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        SeedJournal(work, profile.Path, 5);
        var resource = Assert.Single(work.LoadResources());
        var rows = work.LoadMedia(JournalUrl, 1);
        Assert.NotNull(work.CommitState(resource with { FinalSnapshotJson = new string('r', 55 * 1024) }));
        for (int index = 0; index < 4; index++)
            Assert.True(work.CommitMedia(rows[index] with { Failure = new string('m', 55 * 1024) }));
        // This row fits in a fresh budget but exceeds the per-row text limit.
        Assert.True(work.CommitMedia(rows[4] with { Failure = new string('x', 65 * 1024) }));

        const long budget = 1024L * 1024;
        using (work.ShareValidatedPayloads(1))
        using (work.ShareValidatedPayloads(256))
        {
            var cached = Assert.Single(work.LoadResources());
            long bytes = work.SharedPayloadBytes;
            Assert.InRange(bytes, 220L * 1024, 240L * 1024);
            var first = work.LoadMedia(JournalUrl, 1);
            var second = work.LoadMedia(JournalUrl, 1);
            Assert.Same(cached, Assert.Single(work.LoadResources()));
            Assert.InRange(work.SharedPayloadBytes, 880L * 1024, budget);
            Assert.Same(first[0], second[0]);
            Assert.NotSame(first[3], second[3]);
            Assert.NotSame(first[4], second[4]);
            Assert.Equal(65 * 1024, second[4].Failure!.Length);
        }
        Assert.Equal(0, work.SharedPayloadBytes);

        using (work.ShareValidatedPayloads(1))
        {
            var first = work.LoadMedia(JournalUrl, 1);
            var second = work.LoadMedia(JournalUrl, 1);
            Assert.Same(first[0], second[0]);
            Assert.NotSame(first[4], second[4]);
            Assert.InRange(work.SharedPayloadBytes, 880L * 1024, budget);
            Assert.NotSame(Assert.Single(work.LoadResources()), Assert.Single(work.LoadResources()));
        }
        Assert.Equal(0, work.SharedPayloadBytes);
    }

    [Fact]
    public void ScanValidatesRowsAfterFirstMatchAndScopeIsReleasedOnFailure()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        SeedJournal(work, profile.Path, 2);
        using (SqliteConnection connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(profile.Path, "work-state.sqlite"), Pooling = false
        }.ToString()))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE work_media SET payload=json_set(payload,'$.mediaIdentifier','wrong') WHERE media_id='m1'";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        Assert.Throws<InvalidDataException>(() =>
        {
            using var scope = work.ShareValidatedPayloads();
            Assert.Throws<InvalidDataException>(() => work.ScanMedia(JournalUrl, 1, _ => true));
            long bytes = work.SharedPayloadBytes;
            Assert.True(bytes > 0);
            long hits = work.SharedPayloadHits;
            Assert.Throws<InvalidDataException>(() => work.ScanMedia(JournalUrl, 1, _ => true));
            Assert.Equal(hits + 1, work.SharedPayloadHits); // only the correctly keyed row can hit
            Assert.Equal(bytes, work.SharedPayloadBytes);
            work.ScanMedia(JournalUrl, 1, _ => true);
        });
        Assert.Equal(0, work.SharedPayloadBytes);
    }

    private static void SeedJournal(WorkStateStore work, string root, int media)
    {
        work.CommitIntent(new WorkResource { Url = JournalUrl, OutputRoot = root, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        for (int index = 0; index < media; index++)
            Assert.True(work.CommitMedia(new MediaWork { ResourceUrl = JournalUrl, Generation = 1, MediaIdentifier = "m" + index,
                DestinationPath = Path.Combine(root, "media", $"m{index}.png"), DownloadUrl = $"https://stub.test/m{index}.png",
                Status = MediaWorkStatus.Waiting }));
    }
}
