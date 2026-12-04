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
            Assert.Equal(1L, catalog.DatabaseSession.Synchronous);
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

        lease.QuiesceDatabaseSessions(); // e.g. a backup: the next write reopens and validates its new connection
        await catalog.UpdateObservedTitleAsync(Thread, "Second title");
        Assert.Equal(validated + 1, catalog.SchemaValidations);
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path))
            Assert.Equal("Second title", Assert.Single((await reader.ListThreadsAsync()).Items).Title);
    }
}
