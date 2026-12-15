using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ProfileStorageClassificationTests
{
    [Theory]
    [InlineData(0x00004000u, "genericfs", "opaque mount source", "Network")]
    [InlineData(0x00001000u, "apfs", "/dev/disk3s1", "Local")]
    [InlineData(0x00005000u, "nfs", "server:/export", "Network")]
    [InlineData(0x00005000u, "macfuse", "sshfs#host:/share", "Network")]
    public void DarwinUsesMountLocalFlagAndRetainsKnownRemoteOverrides(uint flags, string type, string source, string expected)
        => Assert.Equal(expected, ProfileStorageClass.ClassifyDarwinMount(flags, type, source).ToString());

    [Fact]
    public void UnlistedNonlocalDarwinMountUsesDeleteEvenWhenWalWouldWork()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "store.sqlite");
        string connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using (SqliteConnection setup = OpenDatabase())
        using (SqliteCommand command = setup.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL";
            Assert.Equal("wal", command.ExecuteScalar());
        }

        ProfileStorageKind storage = ProfileStorageClass.ClassifyDarwinMount(0, "genericfs", "opaque mount source");
        using SqliteConnection writer = ProfileSqliteJournalPolicy.OpenWriter(OpenDatabase, storage, out string mode);
        using SqliteCommand check = writer.CreateCommand();
        Assert.Equal("delete", mode);
        check.CommandText = "PRAGMA journal_mode";
        Assert.Equal("delete", check.ExecuteScalar());
        check.CommandText = "PRAGMA synchronous";
        Assert.Equal(2L, check.ExecuteScalar());

        SqliteConnection OpenDatabase()
        {
            SqliteConnection database = new(connectionString);
            try
            {
                database.Open();
                return database;
            }
            catch
            {
                database.Dispose();
                throw;
            }
        }
    }
}
