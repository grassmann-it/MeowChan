using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;
using static MeowChan.Tests.MediaLibraryIndexTests;

namespace MeowChan.Tests;

public sealed class ArchiveIndexFirstViewTests
{
    [Fact]
    public async Task ColdMediaPublishesBeforeTheFullCatalogReadAndRechecksTheFirstThreads()
    {
        using TempDirectory temp = new();
        const int mediaCount = 70;
        string directory = Path.Combine(temp.Path, "media", "first");
        await WriteManifestAsync(directory, A, Enumerable.Range(0, mediaCount)
            .Select(index => new File_($"preview-{index}.png", $"media-{index}", BitConverter.GetBytes(index))).ToArray());
        await CaptureAsync(temp.Path, A, "First thread", directory);
        int opens = 0;
        int publications = 0;

        MediaLibrarySnapshot completed = await MediaLibraryIndexBuilder.BuildAsync(Open, new MediaManifestCache(),
            publishFirstTiles: async snapshot =>
            {
                Assert.Equal(1, opens);
                publications++;
                Assert.False(snapshot.Complete);
                Assert.Contains(snapshot.Entries, entry => entry.Thread == A);
                using ProfileLease lease = ProfileLease.Acquire(temp.Path);
                await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
                await catalog.UpdateObservedTitleAsync(A, "Renamed during opening");
            });

        Assert.Equal(1, publications);
        Assert.Equal(2, opens);
        Assert.True(completed.Complete);
        Assert.Equal(mediaCount, completed.Entries.Count);
        Assert.Contains(completed.ArchiveThreads, row => row.Id == A && row.Title == "Renamed during opening");
        Assert.All(completed.Entries.Where(entry => entry.Thread == A), entry => Assert.Equal("Renamed during opening", entry.ThreadTitle));

        Task<ArchiveReader> Open(CancellationToken token)
        {
            opens++;
            return ArchiveReader.OpenAsync(temp.Path, token);
        }
    }

    [Fact]
    public async Task RestartPublishesABoundedCheckedPrefixWithTheWholeArchiveCount()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        await SeedMetadataThreadsAsync(temp.Path, ArchiveIndexPreview.ThreadLimit);
        string database = Path.Combine(temp.Path, "archive.db");
        if (RegularProfileFile.TryGetIdentity(database) == null) return;
        Execute(database, """
            UPDATE archive_threads SET first_seen_at='2020-01-01T00:00:00.0000000+00:00'
            WHERE source='metadata'
            """);

        MediaLibrarySnapshot saved = await Open().RefreshAsync();
        ArchiveIndexSession restarted = Open();
        ArchiveIndexPreview preview = Assert.IsType<ArchiveIndexPreview>(await restarted.ReadCachePreviewAsync(default));
        MediaLibrarySnapshot loaded = Assert.IsType<MediaLibrarySnapshot>(await restarted.ReadAsync(default));
        Assert.False(preview.Snapshot.Complete);
        Assert.True(loaded.Complete);
        Assert.Equal(saved.ArchiveThreads.Count, preview.ThreadCount);
        Assert.Equal(ArchiveIndexPreview.ThreadLimit, preview.Snapshot.ArchiveThreads.Count);
        Assert.Equal(loaded.ArchiveThreads.Take(ArchiveIndexPreview.ThreadLimit), preview.Snapshot.ArchiveThreads);
        Assert.NotEmpty(preview.Snapshot.Entries);
        Assert.InRange(preview.Snapshot.Entries.Count, 1, ArchiveIndexPreview.EntryLimit);
        Assert.All(preview.Snapshot.Entries, entry => Assert.Contains(entry, loaded.Entries));

        string cache = Path.Combine(temp.Path, "cache", ArchiveIndexCache.FileName);
        Execute(cache, "UPDATE threads SET digest=zeroblob(32) WHERE source='src' AND thread='100'");
        ArchiveIndexSession damaged = Open();
        Assert.Null(await damaged.ReadCachePreviewAsync(default));
        Assert.Null(await damaged.ReadAsync(default));

        ArchiveIndexSession Open() => new(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token), () => temp.Path,
            () => (MediaLibraryIndexCache.DefaultLimitBytes, MediaLibraryIndexCache.DefaultEntryLimit,
                MediaLibraryIndexCache.DefaultThreadLimit), CancellationToken.None);
    }

    private static void Execute(string path, string sql)
    {
        using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
