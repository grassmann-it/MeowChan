using MeowChan.Archive;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

// P-084: the archive list reads the media directories of all uncached rows in one batch.
public partial class ArchiveProjectionDeltaTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArchiveListBatchedMediaDirectoriesEqualOneReadPerThread(bool legacySchema)
    {
        using TempDirectory profile = new();
        ResourceId[] threads = Enumerable.Range(0, 5).Select(index => new ResourceId("fixture", "g", "84" + index)).ToArray();
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease))
            foreach (ResourceId id in threads)
                await catalog.CaptureAsync(new(id, "https://fixture.invalid/" + id.Thread, "Thread " + id.Thread,
                    ThreadSourceState.Active, DateTimeOffset.UnixEpoch, Path.Combine(profile.Path, "media", id.Thread!),
                    [new CapturedPost("1", 1, PostFieldPresence.All, Html: "text")]));
        using (SqliteConnection connection = new($"Data Source={Path.Combine(profile.Path, "archive.db")};Pooling=False"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            // Thread 0 gains extra (relocated/merged) directories out of order; thread 4 loses all recorded rows.
            command.CommandText = """
                INSERT OR IGNORE INTO archive_media_directories(source,board,thread,directory) VALUES
                  ('fixture','g','840','/z/later'),('fixture','g','840','/a/earlier'),('fixture','g','842','/m/other');
                DELETE FROM archive_media_directories WHERE source='fixture' AND board='g' AND thread='844';
                """;
            command.ExecuteNonQuery();
            if (legacySchema)
            {
                command.CommandText = "PRAGMA user_version=1";
                command.ExecuteNonQuery();
            }
        }
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        ResourceId unknown = new("fixture", "g", "missing");
        ResourceId[] requested = [.. threads, unknown, threads[1]];
        IReadOnlyDictionary<ResourceId, IReadOnlyList<string>> batch = await reader.GetMediaDirectoriesBatchAsync(requested);
        Assert.Equal(threads.Length + 1, batch.Count);
        foreach (ResourceId id in threads.Append(unknown))
            Assert.Equal(await reader.GetMediaDirectoriesAsync(id), batch[id]);
        Assert.Contains("/a/earlier", batch[threads[0]]);
        Assert.Contains("/z/later", batch[threads[0]]);
        Assert.Empty(batch[threads[4]]);
        Assert.Empty(batch[unknown]);
        Assert.Empty(await reader.GetMediaDirectoriesBatchAsync(Array.Empty<ResourceId>()));
    }

    [Fact]
    public void ArchiveListBatchedMediaDirectoriesChunkBelowTheParameterLimit()
    {
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        using (SqliteCommand seed = connection.CreateCommand())
        {
            seed.CommandText = """
                CREATE TABLE archive_media_directories(source TEXT,board TEXT,thread TEXT,directory TEXT);
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM n WHERE i<699)
                INSERT INTO archive_media_directories SELECT 'A','x',printf('%04d',i),'/media/'||printf('%04d',i) FROM n;
                """;
            seed.ExecuteNonQuery();
        }
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        ResourceId[] ids = Enumerable.Range(0, 700).Select(index => new ResourceId("A", "x", index.ToString("D4"))).ToArray();
        IReadOnlyDictionary<ResourceId, IReadOnlyList<string>> batch =
            ArchiveSql.ReadMediaDirectoriesBatch(connection, transaction, ids, CancellationToken.None);
        Assert.Equal(700, batch.Count);
        foreach (ResourceId id in ids)
            Assert.Equal(ArchiveSql.ReadMediaDirectories(connection, transaction, id), batch[id]);
    }
}
