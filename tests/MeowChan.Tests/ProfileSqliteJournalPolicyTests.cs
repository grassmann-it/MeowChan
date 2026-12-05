using MeowChan.Archive;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ProfileSqliteJournalPolicyTests
{
    [Theory]
    [InlineData(DriveType.Fixed, "LocalFixed")]
    [InlineData(DriveType.Removable, "Removable")]
    [InlineData(DriveType.Unknown, "Unknown")]
    [InlineData(DriveType.Network, "Network")]
    public void WindowsDriveTypeIdentifiesNetworkStorageWithoutABusProbe(DriveType type, string expected)
        => Assert.Equal(expected, ProfileStorageClass.ClassifyWindowsDriveType(type).ToString());

    [Theory]
    [InlineData(@"\\server.invalid\share\profile", true)]
    [InlineData(@"\\?\UNC\server.invalid\share\profile", true)]
    [InlineData(@"C:\profile", false)]
    [InlineData(@"\\?\C:\profile", false)]
    [InlineData(@"\\?\Volume{d7f0eb27-23d2-48cb-b8f8-f7779267d1ef}\profile", false)]
    public void WindowsUncPathsAreRemoteWithoutOpeningTheShare(string path, bool remote)
    {
        Assert.Equal(remote, ProfileStorageClass.IsWindowsUncPath(path));
        if (remote && OperatingSystem.IsWindows()) Assert.Equal(ProfileStorageKind.Network, ProfileStorageClass.Classify(path));
    }

    [Theory]
    [InlineData("smbfs", true)]
    [InlineData("CIFS", true)]
    [InlineData("nfs4", true)]
    [InlineData("fuse.sshfs", true)]
    [InlineData("9p", true)]
    [InlineData("apfs", false)]
    [InlineData("overlay", false)]
    public void NetworkMountFormatsAreRecognized(string format, bool remote)
        => Assert.Equal(remote, ProfileStorageClass.IsRemoteFileSystem(format));

    [Theory]
    [InlineData("/sys/devices/platform/soc/usb2/2-1/host0/block/sda", "0", "Removable")]
    [InlineData("/sys/devices/pci0000:00/usb4/4-1/host0/block/sda", "0", "Removable")]
    [InlineData("/sys/devices/pci0000:00/nvme/nvme0/nvme0n1", "0", "Unknown")]
    [InlineData("/sys/devices/virtual/block/dm-0", "0", "Unknown")]
    [InlineData("/sys/devices/platform/soc/mmc_host/mmc0/mmc0:0001/block/mmcblk0", "1", "Removable")]
    public void ClassificationDoesNotTreatRemovableZeroAsProofOfInternalStorage(string sysfs, string removable, string expected)
        => Assert.Equal(expected, ProfileStorageClass.ClassifyLinuxBlockDevice(sysfs, removable).ToString());

    [Fact]
    public void WriterRequiresSQLiteToConfirmItsJournalMode()
    {
        var error = Assert.Throws<IOException>(() =>
            ProfileSqliteJournalPolicy.OpenWriter(() => OpenDatabase(":memory:"), ProfileStorageKind.Unknown, out _).Dispose());
        Assert.Contains("DELETE journal mode", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VfsWithoutSharedMemoryUsesDeleteWithFullSync(bool inheritedWal)
    {
        if (!OperatingSystem.IsLinux()) return; // unix-dotfile is the Unix VFS without WAL shared-memory support.
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "store.sqlite");
        using (SqliteConnection db = OpenDatabase(path))
        {
            Execute(db, "CREATE TABLE t(v INTEGER); INSERT INTO t VALUES (42)");
            if (inheritedWal) Assert.Equal("wal", Execute(db, "PRAGMA journal_mode=WAL"));
        }

        string uri = new Uri(path).AbsoluteUri + "?vfs=unix-dotfile";
        using SqliteConnection writer = ProfileSqliteJournalPolicy.OpenWriter(
            () => ArchiveSql.OpenConnection(uri, SqliteOpenMode.ReadWrite, setFullSync: false),
            ProfileStorageKind.Unknown, out string mode);
        Assert.Equal("delete", mode);
        Assert.Equal("delete", Execute(writer, "PRAGMA journal_mode"));
        Assert.Equal(2L, Execute(writer, "PRAGMA synchronous"));
        Assert.Equal(42L, Execute(writer, "SELECT v FROM t"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnusableSharedMemoryFallsBackToDeleteAndPreservesCommittedRows(bool inheritedWal)
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "store.sqlite");
        if (inheritedWal)
        {
            string source = Path.Combine(temp.Path, "source.sqlite");
            using SqliteConnection db = OpenDatabase(source);
            Assert.Equal("wal", Execute(db, "PRAGMA journal_mode=WAL"));
            Execute(db, "PRAGMA synchronous=FULL; PRAGMA wal_autocheckpoint=0");
            Execute(db, "CREATE TABLE t(v INTEGER); INSERT INTO t VALUES (42)");
            File.Copy(source, path);
            File.Copy(source + "-wal", path + "-wal");
        }
        else
        {
            using SqliteConnection db = OpenDatabase(path);
            Execute(db, "CREATE TABLE t(v INTEGER); INSERT INTO t VALUES (42)");
        }
        Directory.CreateDirectory(path + "-shm");

        using SqliteConnection writer = ProfileSqliteJournalPolicy.OpenWriter(() => OpenDatabase(path),
            ProfileStorageKind.Unknown, out string mode);
        Assert.Equal("delete", mode);
        // A separate reader must be able to open while the recovered writer is still alive.
        using SqliteConnection reader = OpenDatabase(path);
        Assert.Equal("delete", Execute(reader, "PRAGMA journal_mode"));
        Assert.Equal(42L, Execute(reader, "SELECT v FROM t"));
        Assert.Equal(2L, Execute(writer, "PRAGMA synchronous"));
        Execute(writer, "UPDATE t SET v=43");
        Assert.Equal(43L, Execute(reader, "SELECT v FROM t"));
    }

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
            using (SqliteConnection foreign = OpenDatabase(path))
            {
                Assert.Equal("wal", Execute(foreign, "PRAGMA journal_mode=WAL"));
                Execute(foreign, "CREATE TABLE t(v INTEGER); INSERT INTO t VALUES (42)");
                Assert.Equal(42L, Execute(foreign, "SELECT v FROM t"));
                // This connection holds WAL mode open, without a read transaction blocking the checkpoint itself.
                ProfileSqliteSession session = lease.GetDatabaseSession(path, (_, _) => OpenDatabase(path));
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

    private static SqliteConnection OpenDatabase(string path)
    {
        SqliteConnection db = new(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false, DefaultTimeout = 1 }.ToString());
        try
        {
            db.Open();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
}
