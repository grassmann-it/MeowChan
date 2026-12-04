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

    private static void SeedJournal(WorkStateStore work, string root, int media)
    {
        work.CommitIntent(new WorkResource { Url = JournalUrl, OutputRoot = root, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        for (int index = 0; index < media; index++)
            Assert.True(work.CommitMedia(new MediaWork { ResourceUrl = JournalUrl, Generation = 1, MediaIdentifier = "m" + index,
                DestinationPath = Path.Combine(root, "media", $"m{index}.png"), DownloadUrl = $"https://stub.test/m{index}.png",
                Status = MediaWorkStatus.Waiting }));
    }
}
