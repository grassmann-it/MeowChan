using System.Globalization;
using MeowChan.Archive;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ProfileSqliteTuningTests
{
    private static readonly ResourceId Thread = new("4chan", "g", "123");

    [Fact]
    public void TuningValidatesBoundsAtomicallyAndAdvancesVersionOnlyOnChange()
    {
        ProfileSqliteTuning tuning = new();
        Assert.Equal(ProfileSqliteTuning.DefaultArchiveCacheMiB, tuning.ArchiveCacheMiB);
        Assert.Equal(ProfileSqliteTuning.DefaultWorkCacheMiB, tuning.WorkCacheMiB);
        Assert.Equal(ProfileSqliteTuning.DefaultMmapMiB, tuning.MmapMiB);
        Assert.Equal(ProfileSqliteTuning.DefaultWalCheckpointMiB, tuning.WalCheckpointMiB);
        Assert.Equal(0L, tuning.Version);

        // No-op configure must not bump the version.
        tuning.Configure(tuning.ArchiveCacheMiB, tuning.WorkCacheMiB, tuning.MmapMiB, tuning.WalCheckpointMiB);
        Assert.Equal(0L, tuning.Version);

        // Out-of-range value leaves every existing setting untouched.
        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.Configure(
            ProfileSqliteTuning.MaximumArchiveCacheMiB,
            ProfileSqliteTuning.MaximumWorkCacheMiB,
            ProfileSqliteTuning.MaximumMmapMiB + 1,
            ProfileSqliteTuning.DefaultWalCheckpointMiB));
        Assert.Equal(ProfileSqliteTuning.DefaultArchiveCacheMiB, tuning.ArchiveCacheMiB);
        Assert.Equal(ProfileSqliteTuning.DefaultWorkCacheMiB, tuning.WorkCacheMiB);
        Assert.Equal(0L, tuning.Version);

        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.ArchiveCacheMiB = ProfileSqliteTuning.MinimumArchiveCacheMiB - 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.ArchiveCacheMiB = ProfileSqliteTuning.MaximumArchiveCacheMiB + 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.WorkCacheMiB = ProfileSqliteTuning.MinimumWorkCacheMiB - 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.WorkCacheMiB = ProfileSqliteTuning.MaximumWorkCacheMiB + 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.MmapMiB = ProfileSqliteTuning.MinimumMmapMiB - 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.MmapMiB = ProfileSqliteTuning.MaximumMmapMiB + 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.WalCheckpointMiB = ProfileSqliteTuning.MinimumWalCheckpointMiB - 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => tuning.WalCheckpointMiB = ProfileSqliteTuning.MaximumWalCheckpointMiB + 1);

        tuning.Configure(8, 4, 16, 16);
        Assert.Equal((8, 4, 16, 16, 1L),
            (tuning.ArchiveCacheMiB, tuning.WorkCacheMiB, tuning.MmapMiB, tuning.WalCheckpointMiB, tuning.Version));
    }

    [Fact]
    public async Task NewStoresUseRoleTunedPageSizesAndPreserveExistingDatabasePageSize()
    {
        using TempDirectory temp = new();
        string freshProfile = Path.Combine(temp.Path, "fresh");
        using (StorageOverride local = new(freshProfile, ProfileStorageKind.LocalFixed))
        using (ProfileLease lease = ProfileLease.Acquire(freshProfile))
        {
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(freshProfile, lease);
            WorkStateStore work = new(freshProfile, lease);
            work.CommitIntent(WorkResourceOf(freshProfile));

            using (var archiveWriter = archive.DatabaseSession.Write())
                Assert.Equal(8192L, PragmaLong(archiveWriter.Connection, "page_size"));
            using (var workWriter = work.DatabaseSession.Write())
                Assert.Equal(4096L, PragmaLong(workWriter.Connection, "page_size"));
        }

        // An existing 4 KiB archive.db must keep its 4 KiB page size without forcing a VACUUM on open.
        string legacyProfile = Directory.CreateDirectory(Path.Combine(temp.Path, "legacy4k")).FullName;
        string legacyArchive = Path.Combine(legacyProfile, "archive.db");
        using (SqliteConnection db = new(new SqliteConnectionStringBuilder { DataSource = legacyArchive, Pooling = false }.ToString()))
        {
            db.Open();
            using StreamReader fixture = new(typeof(ProfileSqliteTuningTests).Assembly
                .GetManifestResourceStream("MeowChan.Tests.Fixtures.archive-schema-1.sql")!);
            using SqliteCommand setup = db.CreateCommand();
            setup.CommandText = "PRAGMA page_size=4096;\n" + fixture.ReadToEnd();
            setup.ExecuteNonQuery();
        }
        Assert.Equal(4096L, ReadFilePragma(legacyArchive, "page_size"));

        using (ProfileLease lease = ProfileLease.Acquire(legacyProfile))
        {
            await using ArchiveCatalog migrated = await ArchiveCatalog.OpenAsync(legacyProfile, lease);
            using var writer = migrated.DatabaseSession.Write();
            Assert.Equal(4096L, PragmaLong(writer.Connection, "page_size"));
        }
    }

    [Fact]
    public async Task ArchiveAndWorkSessionsApplyExpectedPragmasPerRoleWhileKeepingWalAndFullSync()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using StorageOverride local = new(profile, ProfileStorageKind.LocalFixed);
        using ProfileLease lease = ProfileLease.Acquire(profile);

        await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile, lease);
        WorkStateStore work = new(profile, lease);
        work.CommitIntent(WorkResourceOf(profile));

        using (var writer = archive.DatabaseSession.Write())
        {
            Assert.Equal("wal", PragmaString(writer.Connection, "journal_mode"));
            Assert.Equal(2L, PragmaLong(writer.Connection, "synchronous"));
            Assert.Equal(-4096L, PragmaLong(writer.Connection, "cache_size"));
            Assert.Equal(2L, PragmaLong(writer.Connection, "temp_store")); // MEMORY
            Assert.Equal(0L, PragmaLong(writer.Connection, "mmap_size"));
            Assert.Equal(1024L, PragmaLong(writer.Connection, "wal_autocheckpoint")); // 8 MiB / 8 KiB
            Assert.Equal(32L * 1024 * 1024, PragmaLong(writer.Connection, "journal_size_limit"));
        }
        using (var reader = archive.DatabaseSession.Read())
        {
            Assert.Equal(-4096L, PragmaLong(reader.Connection, "cache_size"));
            Assert.Equal(2L, PragmaLong(reader.Connection, "temp_store")); // MEMORY
            Assert.Equal(0L, PragmaLong(reader.Connection, "mmap_size"));
        }

        using (var writer = work.DatabaseSession.Write())
        {
            Assert.Equal("wal", PragmaString(writer.Connection, "journal_mode"));
            Assert.Equal(2L, PragmaLong(writer.Connection, "synchronous"));
            Assert.Equal(5000L, PragmaLong(writer.Connection, "busy_timeout"));
            Assert.Equal(-2048L, PragmaLong(writer.Connection, "cache_size"));
            Assert.Equal(2L, PragmaLong(writer.Connection, "temp_store")); // MEMORY
            Assert.Equal(0L, PragmaLong(writer.Connection, "mmap_size"));
            Assert.Equal(2048L, PragmaLong(writer.Connection, "wal_autocheckpoint")); // 8 MiB / 4 KiB
            Assert.Equal(32L * 1024 * 1024, PragmaLong(writer.Connection, "journal_size_limit"));
        }
        using (var reader = work.DatabaseSession.Read())
        {
            Assert.Equal(5000L, PragmaLong(reader.Connection, "busy_timeout"));
            Assert.Equal(-2048L, PragmaLong(reader.Connection, "cache_size"));
            Assert.Equal(2L, PragmaLong(reader.Connection, "temp_store")); // MEMORY
            Assert.Equal(0L, PragmaLong(reader.Connection, "mmap_size"));
        }

        // Passive query connections cap their cache at 2 MiB and keep mmap disabled; maintenance connections spill temp to FILE.
        using (SqliteConnection passive = ArchiveSql.OpenConnection(archive.DatabasePath, SqliteOpenMode.ReadOnly))
        {
            Assert.Equal(-2048L, PragmaLong(passive, "cache_size"));
            Assert.Equal(2L, PragmaLong(passive, "temp_store")); // MEMORY
            Assert.Equal(0L, PragmaLong(passive, "mmap_size"));
        }
        using (SqliteConnection maintenance = ArchiveSql.OpenConnection(archive.DatabasePath, SqliteOpenMode.ReadOnly,
            role: ProfileSqliteConnectionRole.TransientMaintenance))
        {
            Assert.Equal(-1024L, PragmaLong(maintenance, "cache_size"));
            Assert.Equal(1L, PragmaLong(maintenance, "temp_store")); // FILE
            Assert.Equal(0L, PragmaLong(maintenance, "mmap_size"));
        }
    }

    [Fact]
    public async Task LiveTuningUpdatesApplyWithoutReopeningConnectionsAndKeepMmapReaderOnlyOnLocalStorage()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using StorageOverride local = new(profile, ProfileStorageKind.LocalFixed);
        using ProfileLease lease = ProfileLease.Acquire(profile);

        await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile, lease);
        WorkStateStore work = new(profile, lease);
        work.CommitIntent(WorkResourceOf(profile));
        Assert.Single(work.LoadResources());
        Assert.Null(await archive.GetCaptureEnabledAsync(Thread));

        // Update tuning live: open writer and reader must adapt in place without reopening.
        lease.SqliteTuning.Configure(archiveCacheMiB: 8, workCacheMiB: 4, mmapMiB: 16, walCheckpointMiB: 16);

        using (var writer = archive.DatabaseSession.Write())
        {
            Assert.Equal(-8192L, PragmaLong(writer.Connection, "cache_size"));
            Assert.Equal(0L, PragmaLong(writer.Connection, "mmap_size")); // writers never mmap
            Assert.Equal(2048L, PragmaLong(writer.Connection, "wal_autocheckpoint")); // 16 MiB / 8 KiB
            Assert.Equal(64L * 1024 * 1024, PragmaLong(writer.Connection, "journal_size_limit"));
            Assert.Equal(2L, PragmaLong(writer.Connection, "synchronous"));
        }
        using (var reader = archive.DatabaseSession.Read())
        {
            Assert.Equal(-8192L, PragmaLong(reader.Connection, "cache_size"));
            Assert.Equal(16L * 1024 * 1024, PragmaLong(reader.Connection, "mmap_size"));
        }
        using (var writer = work.DatabaseSession.Write())
        {
            Assert.Equal(-4096L, PragmaLong(writer.Connection, "cache_size"));
            Assert.Equal(0L, PragmaLong(writer.Connection, "mmap_size"));
            Assert.Equal(4096L, PragmaLong(writer.Connection, "wal_autocheckpoint")); // 16 MiB / 4 KiB
            Assert.Equal(2L, PragmaLong(writer.Connection, "synchronous"));
        }
        using (var reader = work.DatabaseSession.Read())
        {
            Assert.Equal(-4096L, PragmaLong(reader.Connection, "cache_size"));
            Assert.Equal(16L * 1024 * 1024, PragmaLong(reader.Connection, "mmap_size"));
        }

        Assert.Equal((1L, 1L), (archive.DatabaseSession.Counters.WriterOpens, archive.DatabaseSession.Counters.ReaderOpens));
        Assert.Equal((1L, 1L), (work.DatabaseSession.Counters.WriterOpens, work.DatabaseSession.Counters.ReaderOpens));
    }

    [Theory]
    [InlineData("Network")]
    [InlineData("Removable")]
    public void NonFixedOrRemoteStorageNeverEnablesMmap(string kind)
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using StorageOverride storage = new(profile, Enum.Parse<ProfileStorageKind>(kind));
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.SqliteTuning.MmapMiB = 32;

        WorkStateStore work = new(profile, lease);
        work.CommitIntent(WorkResourceOf(profile));
        using var reader = work.DatabaseSession.Read();
        Assert.Equal(0L, PragmaLong(reader.Connection, "mmap_size"));
    }

    [Fact]
    public async Task TrimDatabaseMemoryShrinksIdleSessionsAndSkipsBusyGatesWithoutBlocking()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        using StorageOverride local = new(profile, ProfileStorageKind.LocalFixed);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.SqliteTuning.MmapMiB = 8;

        WorkStateStore work = new(profile, lease);
        work.CommitIntent(WorkResourceOf(profile));
        Assert.Single(work.LoadResources());

        // When both gates are idle, trim shrinks both connections and resets reader mmap until next read.
        lease.TryTrimDatabaseMemory();
        Assert.Equal(1L, work.DatabaseSession.MemoryShrinks);

        // Next read restores configured mmap cleanly.
        using (var reader = work.DatabaseSession.Read())
            Assert.Equal(8L * 1024 * 1024, PragmaLong(reader.Connection, "mmap_size"));

        // Holding the writer gate must not block TryTrimDatabaseMemory on another thread.
        TimeSpan deadline = TimeSpan.FromSeconds(5);
        TaskCompletionSource writerHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseWriter = new();
        Task hold = Task.Run(() =>
        {
            using var writer = work.DatabaseSession.Write();
            writerHeld.SetResult();
            Assert.True(releaseWriter.Wait(deadline));
        });
        try
        {
            await writerHeld.Task.WaitAsync(deadline);
            await Task.Run(() => lease.TryTrimDatabaseMemory()).WaitAsync(deadline);
            Assert.Equal(2L, work.DatabaseSession.MemoryShrinks); // reader still shrunk while writer was busy
        }
        finally
        {
            releaseWriter.Set();
            await hold.WaitAsync(deadline);
        }
    }

    private sealed class StorageOverride : IDisposable
    {
        private readonly string _directory;

        internal StorageOverride(string directory, ProfileStorageKind kind)
        {
            _directory = ProfileLease.NormalizeDirectory(directory);
            ProfileStorageClass.OverridesForTests[_directory] = kind;
        }

        public void Dispose() => ProfileStorageClass.OverridesForTests.TryRemove(_directory, out _);
    }

    private static WorkResource WorkResourceOf(string directory) => new()
    {
        Url = "https://stub.test/g/thread/123", OutputRoot = directory, Generation = 1,
        Intent = WorkIntent.Watching, IsThread = true
    };

    private static long ReadFilePragma(string path, string name)
    {
        using SqliteConnection db = new(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        return PragmaLong(db, name);
    }

    private static long PragmaLong(SqliteConnection db, string name)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "PRAGMA " + name;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string PragmaString(SqliteConnection db, string name)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "PRAGMA " + name;
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture)!;
    }
}
