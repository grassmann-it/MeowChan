using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

/// <summary>
/// P53-PERF-3 #2: the archive catalog reuses one writer and one reader per lease, validates its schema once per
/// connection instead of on every read and write, and leaves a single closed file when it is disposed.
/// </summary>
public sealed class ArchiveCatalogSqliteSessionTests
{
    private static readonly ResourceId Thread = new("4chan", "g", "123");

    [Fact]
    public async Task InventoryQueriesUseOneValidatedReaderAndSeeLaterCommits()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        string directory = Path.Combine(temp.Path, "media");
        var ct = CancellationToken.None;
        Assert.Empty((await catalog.ReadInventoryPageAsync(null, ct)).Items);
        await catalog.RegisterThreadAsync(new(Thread, "https://boards.4chan.org/g/thread/123", "First", directory, true));
        long validated = catalog.SchemaValidations;
        Assert.Equal(directory, Assert.Single(await catalog.ReadInventoryDirectoriesAsync(Thread, ct)));
        Assert.Equal("First", Assert.Single((await catalog.ReadInventoryPageAsync(null, ct)).Items).Title);
        await catalog.UpdateObservedTitleAsync(Thread, "Second");
        var claims = await catalog.ReadInventoryClaimsAsync(Thread, ct);
        Assert.Equal("Second", claims!.Summary.Title);
        Assert.Equal(validated, catalog.SchemaValidations);
        Assert.Equal(1L, catalog.DatabaseSession.Counters.ReaderOpens);

        lease.RunExclusive(() => { using var drain = lease.DrainDatabaseSessions(); return true; });
        Assert.Equal(Thread, Assert.Single((await catalog.ReadInventoryPageAsync(null, ct)).Items).Id);
        Assert.Equal(validated + 1, catalog.SchemaValidations);
    }

    [Fact]
    public async Task SecondStoresOnTheSameLeaseSeeCommittedDataAndKeepFirstStoresUsable()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog first = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await first.RegisterThreadAsync(new(Thread, "https://boards.4chan.org/g/thread/123",
            "Title", Path.Combine(temp.Path, "media"), true));
        WorkStateStore work = new(temp.Path, lease);
        var intent = work.CommitIntent(new WorkResource
        {
            Url = "https://boards.4chan.org/g/thread/123", OutputRoot = temp.Path, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true
        });
        long archiveQuiesces = first.DatabaseSession.Counters.Quiesces;
        long workQuiesces = work.DatabaseSession.Counters.Quiesces;
        await using ArchiveCatalog second = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        Assert.Equal(archiveQuiesces + 1, first.DatabaseSession.Counters.Quiesces);
        Assert.Equal(workQuiesces, work.DatabaseSession.Counters.Quiesces);
        WorkStateStore reopened = new(temp.Path, lease);
        Assert.Equal(archiveQuiesces + 1, first.DatabaseSession.Counters.Quiesces);
        Assert.Equal(workQuiesces + 1, work.DatabaseSession.Counters.Quiesces);
        Assert.True(await second.GetCaptureEnabledAsync(Thread));
        await second.SetCaptureEnabledAsync(Thread, false);
        Assert.False(await first.GetCaptureEnabledAsync(Thread));
        Assert.Equal(intent, Assert.Single(reopened.LoadResources()));
        Assert.Equal(intent, Assert.Single(work.LoadResources()));
    }

    [Fact]
    public async Task ReopeningAnExistingArchiveOnUnknownLocalStorageEnablesWalWithFullSync()
    {
        using TempDirectory temp = new();
        string profile = ProfileLease.NormalizeDirectory(temp.Path);
        using (ProfileLease first = ProfileLease.Acquire(profile))
        {
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile, first);
            await archive.RegisterThreadAsync(new ArchiveThreadRegistration(Thread, "https://boards.4chan.org/g/thread/123",
                "Title", Path.Combine(temp.Path, "media"), CaptureEnabled: true));
        }

        ProfileStorageClass.OverridesForTests[profile] = ProfileStorageKind.Unknown;
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile, lease);
            Assert.Equal("wal", archive.DatabaseSession.JournalMode);
            Assert.Equal(2L, archive.DatabaseSession.Synchronous);
            Assert.True(await archive.GetCaptureEnabledAsync(Thread));
        }
        finally { ProfileStorageClass.OverridesForTests.TryRemove(profile, out _); }
    }

    [Fact]
    public async Task HundredsOfOperationsReuseTheConnectionsAndValidateTheSchemaOncePerConnection()
    {
        using TempDirectory temp = new();
        string profile = ProfileLease.NormalizeDirectory(Path.Combine(temp.Path, "profile"));
        ProfileStorageClass.OverridesForTests[profile] = ProfileStorageKind.LocalFixed;
        try
        {
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(Thread, "https://boards.4chan.org/g/thread/123",
                "Title", Path.Combine(temp.Path, "media"), CaptureEnabled: false));
            for (int index = 0; index < 100; index++)
            {
                await catalog.SetCaptureEnabledAsync(Thread, index % 2 == 0);
                Assert.Equal(index % 2 == 0, await catalog.GetCaptureEnabledAsync(Thread));
            }

            var counters = catalog.DatabaseSession.Counters;
            Assert.Equal((1L, 1L), (counters.WriterOpens, counters.ReaderOpens));
            Assert.Equal(2, catalog.SchemaValidations); // the writer and the reader, once each
            Assert.Equal("wal", catalog.DatabaseSession.JournalMode);
            Assert.Equal(2L, catalog.DatabaseSession.Synchronous);
            Assert.True(File.Exists(catalog.DatabasePath + "-wal"));

            await catalog.DisposeAsync();
            Assert.False(File.Exists(catalog.DatabasePath + "-wal"));
            Assert.False(File.Exists(catalog.DatabasePath + "-shm"));
            using SqliteConnection check = ArchiveSql.OpenConnection(catalog.DatabasePath, SqliteOpenMode.ReadOnly);
            ArchiveSql.ValidateSchema(check);
            using SqliteCommand mode = check.CreateCommand();
            mode.CommandText = "PRAGMA journal_mode";
            Assert.Equal("delete", mode.ExecuteScalar());
        }
        finally { ProfileStorageClass.OverridesForTests.TryRemove(profile, out _); }
    }

    [Fact]
    public async Task JournalAndCatalogReadsDoNotWaitForTheLeaseMonitorHeldByAnotherStoresWrite()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(Thread, "https://boards.4chan.org/g/thread/123",
            "Title", Path.Combine(temp.Path, "media"), CaptureEnabled: true));
        WorkStateStore work = new(temp.Path, lease);
        WorkResource resource = work.CommitIntent(new WorkResource
        {
            Url = "https://boards.4chan.org/g/thread/123", OutputRoot = temp.Path, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true
        });
        using ManualResetEventSlim held = new(), release = new();
        Task writer = Task.Run(() => lease.RunExclusive(() =>
        {
            held.Set();
            return release.Wait(TimeSpan.FromSeconds(30));
        }));
        try
        {
            Assert.True(held.Wait(TimeSpan.FromSeconds(10)));
            // Both reads finish while the monitor is still held: they wait only for their own database session.
            Assert.Equal(resource, Assert.Single(work.LoadResources()));
            Assert.Equal(resource, WorkStateAccess.For(work).FindResource(resource.Url));
            Assert.True(await catalog.GetCaptureEnabledAsync(Thread).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(writer.IsCompleted);

            // Writes still queue behind the monitor.
            Task write = catalog.SetCaptureEnabledAsync(Thread, false);
            await Task.Delay(200);
            Assert.False(write.IsCompleted);
            release.Set();
            await write.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(await catalog.GetCaptureEnabledAsync(Thread));
        }
        finally
        {
            release.Set();
            await writer.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task AReopenedConnectionIsValidatedAgainAndAnExternalReaderSeesEveryCommit()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await catalog.RegisterThreadAsync(new ArchiveThreadRegistration(Thread, "https://boards.4chan.org/g/thread/123",
            "First title", Path.Combine(temp.Path, "media"), CaptureEnabled: true));
        long validated = catalog.SchemaValidations;

        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path))
            Assert.Equal("First title", Assert.Single((await reader.ListThreadsAsync()).Items).Title);

        lease.RunExclusive(() =>
        {
            using IDisposable drain = lease.DrainDatabaseSessions();
            return true;
        }); // e.g. a backup: the next write reopens and validates its new connection
        await catalog.UpdateObservedTitleAsync(Thread, "Second title");
        Assert.Equal(validated + 1, catalog.SchemaValidations);
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path))
            Assert.Equal("Second title", Assert.Single((await reader.ListThreadsAsync()).Items).Title);
    }
}
