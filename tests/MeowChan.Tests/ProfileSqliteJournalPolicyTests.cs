using MeowChan.Archive;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ProfileSqliteJournalPolicyTests
{
    [Theory]
    [InlineData("/sys/devices/platform/soc/usb2/2-1/host0/block/sda", "0", "Removable")]
    [InlineData("/sys/devices/pci0000:00/usb4/4-1/host0/block/sda", "0", "Removable")]
    [InlineData("/sys/devices/pci0000:00/nvme/nvme0/nvme0n1", "0", "Unknown")]
    [InlineData("/sys/devices/virtual/block/dm-0", "0", "Unknown")]
    [InlineData("/sys/devices/platform/soc/mmc_host/mmc0/mmc0:0001/block/mmcblk0", "1", "Removable")]
    public void ClassificationDoesNotTreatRemovableZeroAsProofOfInternalStorage(string sysfs, string removable, string expected)
        => Assert.Equal(expected, ProfileStorageClass.ClassifyLinuxBlockDevice(sysfs, removable).ToString());

    [Fact]
    public void NetworkWriterIsNotPublishedWhenSQLiteCannotLeaveWalEvenAfterCheckpoint()
    {
        using TempDirectory temp = new();
        string directory = ProfileLease.NormalizeDirectory(temp.Path);
        string path = Path.Combine(directory, "work-state.sqlite");
        using ProfileLease lease = ProfileLease.Acquire(directory);
        ProfileStorageClass.OverridesForTests[directory] = ProfileStorageKind.Network;
        try
        {
            using (SqliteConnection foreign = Open())
            {
                Assert.Equal("wal", Execute(foreign, "PRAGMA journal_mode=WAL"));
                Execute(foreign, "CREATE TABLE t(v INTEGER); INSERT INTO t VALUES (42)");
                Assert.Equal(42L, Execute(foreign, "SELECT v FROM t"));
                // This connection holds WAL mode open, without a read transaction blocking the checkpoint itself.
                ProfileSqliteSession session = lease.GetDatabaseSession(path, (_, _) => Open());
                Exception? failure = Record.Exception(() => { using var rejected = session.Write(); });
                Assert.True(failure is IOException or SqliteException, failure?.ToString());
                Assert.Null(session.JournalMode);
                Assert.Equal("wal", Execute(foreign, "PRAGMA journal_mode"));
            }
            using var writer = lease.GetDatabaseSession(path).Write();
            Assert.Equal("delete", Execute(writer.Connection, "PRAGMA journal_mode"));
            Assert.Equal(2L, Execute(writer.Connection, "PRAGMA synchronous"));
            Assert.Equal(42L, Execute(writer.Connection, "SELECT v FROM t"));
        }
        finally { ProfileStorageClass.OverridesForTests.TryRemove(directory, out _); }

        SqliteConnection Open()
        {
            SqliteConnection db = new(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false, DefaultTimeout = 1 }.ToString());
            db.Open();
            return db;
        }
    }

    [Fact]
    public void WorkJournalBootstrapDoesNotRewriteAnUnrecognizedWalDatabase()
    {
        using TempDirectory temp = new();
        string directory = ProfileLease.NormalizeDirectory(temp.Path);
        string path = Path.Combine(directory, "work-state.sqlite");
        using ProfileLease lease = ProfileLease.Acquire(directory);
        ProfileStorageClass.OverridesForTests[directory] = ProfileStorageKind.Unknown;
        try
        {
            using SqliteConnection foreign = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            foreign.Open();
            Assert.Equal("wal", Execute(foreign, "PRAGMA journal_mode=WAL"));
            Execute(foreign, "CREATE TABLE foreign_data(v INTEGER); INSERT INTO foreign_data VALUES (42)");
            Assert.Throws<SqliteException>(() => new WorkStateStore(directory, lease));
            Assert.Equal("wal", Execute(foreign, "PRAGMA journal_mode"));
            Assert.Equal(42L, Execute(foreign, "SELECT v FROM foreign_data"));
            Assert.Equal(0L, Execute(foreign, "SELECT count(*) FROM sqlite_master WHERE name IN ('work_resources','work_media')"));
        }
        finally { ProfileStorageClass.OverridesForTests.TryRemove(directory, out _); }
    }

    [Fact]
    public async Task ArchiveBootstrapRejectsForeignWalWithoutChangingItsJournal()
    {
        using TempDirectory temp = new();
        string directory = ProfileLease.NormalizeDirectory(temp.Path);
        string path = Path.Combine(directory, "archive.db");
        using ProfileLease lease = ProfileLease.Acquire(directory);
        ProfileStorageClass.OverridesForTests[directory] = ProfileStorageKind.Network;
        try
        {
            using SqliteConnection foreign = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            foreign.Open();
            Assert.Equal("wal", Execute(foreign, "PRAGMA journal_mode=WAL"));
            Execute(foreign, "CREATE TABLE foreign_data(v INTEGER); INSERT INTO foreign_data VALUES (42)");
            await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.OpenAsync(directory, lease));
            Assert.Equal("wal", Execute(foreign, "PRAGMA journal_mode"));
            Assert.Equal(42L, Execute(foreign, "SELECT v FROM foreign_data"));
            Assert.Equal(0L, Execute(foreign, "PRAGMA application_id"));
        }
        finally { ProfileStorageClass.OverridesForTests.TryRemove(directory, out _); }
    }

    private static object? Execute(SqliteConnection db, string sql)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
