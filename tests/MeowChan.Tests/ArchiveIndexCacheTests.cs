using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;
using static MeowChan.Tests.MediaLibraryIndexTests;

namespace MeowChan.Tests;

public sealed class ArchiveIndexCacheTests
{
    [Fact]
    public async Task RestartReusesUnchangedRowsAndReconcilesCatalogAndReceiptChanges()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;

        ArchiveIndexSession first = Start(temp.Path);
        Assert.Null(await first.Initial);
        await first.RefreshAsync();
        ArchiveIndexSession restarted = Start(temp.Path);
        MediaLibrarySnapshot saved = Assert.IsType<MediaLibrarySnapshot>(await restarted.Initial);
        Assert.Equal(2, saved.ArchiveThreads.Count);
        Assert.Equal(4, saved.Entries.Count);

        MediaLibrarySnapshot unchanged = await restarted.RefreshAsync();
        Assert.Same(saved, unchanged);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Unchanged, restarted.CacheWrite?.Status);

        // A new receipt can change the raster independently of the catalog revision.
        await WriteManifestAsync(Path.Combine(temp.Path, "media", "a"), A, new File_("later.png", "new", [4, 5, 6]));
        MediaLibrarySnapshot receiptDelta = await restarted.RefreshAsync();
        Assert.Same(saved.Threads.Single(row => row.Thread == B), receiptDelta.Threads.Single(row => row.Thread == B));
        Assert.Contains(receiptDelta.Entries, entry => entry.Thread == A && entry.Name == "later.png");

        ResourceId added = new("src", "g", "300");
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
            await catalog.UpdateObservedTitleAsync(A, "Renamed");
            await catalog.DeleteThreadsAsync([B]);
            await catalog.CaptureAsync(new(added, "https://offline.invalid/300", "Added", ThreadSourceState.Archived,
                DateTimeOffset.UtcNow, Path.Combine(temp.Path, "media", "new"), []));
        }
        MediaLibrarySnapshot delta = await restarted.RefreshAsync();
        Assert.Contains(delta.ArchiveThreads, row => row.Id == A && row.Title == "Renamed");
        Assert.Contains(delta.ArchiveThreads, row => row.Id == added);
        Assert.DoesNotContain(delta.ArchiveThreads, row => row.Id == B);
        Assert.DoesNotContain(delta.Entries, row => row.Thread == B);

        MediaLibrarySnapshot persisted = Assert.IsType<MediaLibrarySnapshot>(await Start(temp.Path).Initial);
        Assert.Equal(delta.ArchiveThreads, persisted.ArchiveThreads);
        Assert.Equal(delta.Entries, persisted.Entries);
    }

    [Fact]
    public async Task ProviderNamespaceNeverReachesDiskAndDamagedRowsAreDiscarded()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        ResourceId provider = BooruMediaIdentity.Thread("999");
        await CaptureAsync(temp.Path, provider, "private provider marker", Path.Combine(temp.Path, "booru"));
        string path = CachePath(temp.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string old = Path.Combine(Path.GetDirectoryName(path)!, MediaLibraryIndexCache.FileName);
        await File.WriteAllTextAsync(old, "old cache");

        ArchiveIndexSession first = Start(temp.Path);
        MediaLibrarySnapshot live = await first.RefreshAsync();
        Assert.Contains(live.ArchiveThreads, row => row.Id == provider);
        Assert.False(File.Exists(old));
        MediaLibrarySnapshot cached = Assert.IsType<MediaLibrarySnapshot>(await Start(temp.Path).Initial);
        Assert.DoesNotContain(cached.ArchiveThreads, row => row.Id == provider);
        Assert.DoesNotContain("private provider marker", System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path)));

        using (SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE threads SET digest = zeroblob(32) WHERE thread='100'";
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        ArchiveIndexSession recovery = Start(temp.Path);
        Assert.Null(await recovery.Initial);
        Assert.False(File.Exists(path));
        Assert.Contains((await recovery.RefreshAsync()).ArchiveThreads, row => row.Id == A);
        Assert.NotNull(await Start(temp.Path).Initial);

        Assert.Null(await Start(temp.Path, mediaRoot: Path.Combine(temp.Path, "moved")).Initial);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SnapshotFileRespectsTheByteBudget()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        await Start(temp.Path).RefreshAsync();
        Assert.True(File.Exists(CachePath(temp.Path)));

        ArchiveIndexSession small = Start(temp.Path, bytes: 4096);
        Assert.Null(await small.Initial);
        Assert.NotEmpty((await small.RefreshAsync()).Entries);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.TooLarge, small.CacheWrite?.Status);
        Assert.False(File.Exists(CachePath(temp.Path)));
    }

    private static bool HasFileIdentity(string profile) =>
        RegularProfileFile.TryGetIdentity(Path.Combine(profile, "archive.db")) != null;

    private static string CachePath(string profile) => Path.Combine(profile, "cache", ArchiveIndexCache.FileName);

    private static ArchiveIndexSession Start(string profile, string? mediaRoot = null, long bytes = MediaLibraryIndexCache.DefaultLimitBytes) =>
        new(profile, token => ArchiveReader.OpenAsync(profile, token), () => mediaRoot ?? profile,
            () => (bytes, MediaLibraryIndexCache.DefaultEntryLimit, MediaLibraryIndexCache.DefaultThreadLimit), CancellationToken.None);
}
