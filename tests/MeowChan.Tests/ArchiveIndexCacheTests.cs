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
        Assert.Null(await first.ReadAsync(CancellationToken.None));
        await first.ReconcileAsync();
        Assert.Null(first.Current);
        Assert.Equal(0L, first.Work.FullBuilds);
        await first.RefreshAsync();
        ArchiveIndexSession restarted = Start(temp.Path);
        MediaLibrarySnapshot saved = Assert.IsType<MediaLibrarySnapshot>(await restarted.ReadAsync(CancellationToken.None));
        Assert.Equal(2, saved.ArchiveThreads.Count);
        Assert.Equal(4, saved.Entries.Count);

        MediaLibrarySnapshot unchanged = await restarted.RefreshAsync();
        Assert.Same(saved, unchanged);
        Assert.Equal(default(ArchiveIndexWork), restarted.Work);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Unchanged, restarted.CacheWrite?.Status);

        // A new receipt can change the raster independently of the catalog revision.
        await WriteManifestAsync(Path.Combine(temp.Path, "media", "a"), A, new File_("later.png", "new", [4, 5, 6]));
        MediaLibrarySnapshot receiptDelta = await restarted.ReconcileAsync();
        Assert.Equal(1L, restarted.Work.DeltaThreads);
        Assert.Equal(1L, restarted.Work.PointThreads);
        Assert.Same(saved.Threads.Single(row => row.Thread == B), receiptDelta.Threads.Single(row => row.Thread == B));
        Assert.Contains(receiptDelta.Entries, entry => entry.Thread == A && entry.Name == "later.png");

        ResourceId added = new("src", "g", "300");
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await catalog.UpdateObservedTitleAsync(A, "Renamed");
        ArchiveIndexWork beforeSignal = restarted.Work;
        restarted.MarkDirty([A, A]);
        MediaLibrarySnapshot named = await restarted.ReconcileAsync(checkExternal: false);
        Assert.Equal(new ArchiveIndexWork(0, 0, 0, 0, 1, 1), restarted.Work.Since(beforeSignal));
        Assert.Same(receiptDelta.Threads.Single(row => row.Thread == B), named.Threads.Single(row => row.Thread == B));

        await catalog.DeleteThreadsAsync([B]);
        await catalog.CaptureAsync(new(added, "https://offline.invalid/300", "Added", ThreadSourceState.Archived,
            DateTimeOffset.UtcNow, Path.Combine(temp.Path, "media", "new"), []));
        ArchiveIndexWork beforeExternal = restarted.Work;
        MediaLibrarySnapshot delta = await restarted.ReconcileAsync();
        Assert.Equal(1L, restarted.Work.Since(beforeExternal).DeltaThreads);
        Assert.Equal(0L, restarted.Work.FullBuilds);
        Assert.Contains(delta.ArchiveThreads, row => row.Id == A && row.Title == "Renamed");
        Assert.Contains(delta.ArchiveThreads, row => row.Id == added);
        Assert.DoesNotContain(delta.ArchiveThreads, row => row.Id == B);
        Assert.DoesNotContain(delta.Entries, row => row.Thread == B);

        MediaLibrarySnapshot persisted = Assert.IsType<MediaLibrarySnapshot>(await Start(temp.Path).ReadAsync(CancellationToken.None));
        Assert.Equal(delta.ArchiveThreads, persisted.ArchiveThreads);
        Assert.Equal(delta.Entries, persisted.Entries);

        MediaLibrarySnapshot forced = await restarted.RefreshAsync(force: true);
        Assert.Equal(1L, restarted.Work.FullBuilds);
        Assert.Equal(delta.ArchiveThreads, forced.ArchiveThreads);
        Assert.Equal(delta.Entries, forced.Entries);
    }

    [Fact]
    public async Task ReconcileDetectsChangesThatOnlyReachedTheWal()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;

        string path = Path.Combine(temp.Path, "archive.db");
        using SqliteConnection writer = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        writer.Open();
        using SqliteCommand command = writer.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL";
        Assert.Equal("wal", command.ExecuteScalar());
        command.CommandText = "PRAGMA wal_autocheckpoint=0";
        command.ExecuteNonQuery();

        ArchiveIndexSession index = Start(temp.Path);
        MediaLibrarySnapshot original = await index.RefreshAsync();
        var dbBefore = RegularProfileFile.TryGetIdentity(path);
        var walBefore = RegularProfileFile.TryGetIdentity(path + "-wal");
        command.CommandText = "UPDATE archive_threads SET title='WAL only', revision=revision+1 WHERE thread='100'";
        Assert.Equal(1, command.ExecuteNonQuery());
        Assert.Equal(dbBefore, RegularProfileFile.TryGetIdentity(path));
        Assert.NotEqual(walBefore, RegularProfileFile.TryGetIdentity(path + "-wal"));

        ArchiveIndexWork before = index.Work;
        MediaLibrarySnapshot delta = await index.ReconcileAsync();
        Assert.Equal(new ArchiveIndexWork(0, 1, 2, 2, 1, 1), index.Work.Since(before));
        Assert.Contains(delta.ArchiveThreads, row => row.Id == A && row.Title == "WAL only");
        Assert.Same(original.Entries.Single(entry => entry.Thread == B), delta.Entries.Single(entry => entry.Thread == B));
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
        MediaLibrarySnapshot cached = Assert.IsType<MediaLibrarySnapshot>(await Start(temp.Path).ReadAsync(CancellationToken.None));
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
        Assert.Null(await recovery.ReadAsync(CancellationToken.None));
        Assert.False(File.Exists(path));
        Assert.Contains((await recovery.RefreshAsync()).ArchiveThreads, row => row.Id == A);
        Assert.NotNull(await Start(temp.Path).ReadAsync(CancellationToken.None));

        Assert.Null(await Start(temp.Path, mediaRoot: Path.Combine(temp.Path, "moved")).ReadAsync(CancellationToken.None));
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
        Assert.Null(await small.ReadAsync(CancellationToken.None));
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
