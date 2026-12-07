using System.Runtime.CompilerServices;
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
        await first.RefreshAsync();
        ArchiveIndexSession restarted = Start(temp.Path);
        MediaLibrarySnapshot saved = Assert.IsType<MediaLibrarySnapshot>(await restarted.ReadAsync(CancellationToken.None));
        Assert.Equal(2, saved.ArchiveThreads.Count);
        Assert.Equal(4, saved.Entries.Count);

        MediaLibrarySnapshot unchanged = await restarted.RefreshAsync();
        Assert.Same(saved, unchanged);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Unchanged, restarted.CacheWrite?.Status);

        // A new receipt can change the raster independently of the catalog revision.
        ArchiveIndexWork beforeReceipt = restarted.Work;
        await WriteManifestAsync(Path.Combine(temp.Path, "media", "a"), A, new File_("later.png", "new", [4, 5, 6]));
        await restarted.PollAsync();
        MediaLibrarySnapshot receiptDelta = Assert.IsType<MediaLibrarySnapshot>(restarted.Current);
        Assert.Equal(beforeReceipt.FullBuilds, restarted.Work.FullBuilds);
        Assert.Equal(beforeReceipt.ThreadReads + 1, restarted.Work.ThreadReads);
        Assert.Same(saved.Threads.Single(row => row.Thread == B), receiptDelta.Threads.Single(row => row.Thread == B));
        Assert.Same(saved.Entries.Single(entry => entry.Thread == B), receiptDelta.Entries.Single(entry => entry.Thread == B));
        Assert.Contains(receiptDelta.Entries, entry => entry.Thread == A && entry.Name == "later.png");

        ResourceId added = new("src", "g", "300");
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
            ArchiveIndexWork beforeCatalog = restarted.Work;
            await catalog.UpdateObservedTitleAsync(A, "Renamed");
            await catalog.DeleteThreadsAsync([B]);
            await catalog.CaptureAsync(new(added, "https://offline.invalid/300", "Added", ThreadSourceState.Archived,
                DateTimeOffset.UtcNow, Path.Combine(temp.Path, "media", "new"), []));
            await restarted.PollAsync();
            Assert.Equal(beforeCatalog.FullBuilds, restarted.Work.FullBuilds);
            Assert.Equal(beforeCatalog.ThreadReads + 2, restarted.Work.ThreadReads);
        }
        MediaLibrarySnapshot delta = Assert.IsType<MediaLibrarySnapshot>(restarted.Current);
        Assert.Contains(delta.ArchiveThreads, row => row.Id == A && row.Title == "Renamed");
        Assert.Contains(delta.ArchiveThreads, row => row.Id == added);
        Assert.DoesNotContain(delta.ArchiveThreads, row => row.Id == B);
        Assert.DoesNotContain(delta.Entries, row => row.Thread == B);

        MediaLibrarySnapshot persisted = Assert.IsType<MediaLibrarySnapshot>(await Start(temp.Path).ReadAsync(CancellationToken.None));
        Assert.Equal(delta.ArchiveThreads, persisted.ArchiveThreads);
        Assert.Equal(delta.Entries, persisted.Entries);
    }

    [Fact]
    public async Task IdlePollingWaitsForDemandAndKeepsTheValidatedProjection()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await Start(temp.Path).RefreshAsync();
        ArchiveIndexSession restarted = Start(temp.Path);

        await restarted.PollAsync();
        Assert.Null(restarted.Current);
        Assert.Equal(default(ArchiveIndexWork), restarted.Work);

        MediaLibrarySnapshot snapshot = await restarted.RefreshAsync();
        ArchiveIndexWork settled = restarted.Work;
        for (int i = 0; i < 4; i++) await restarted.PollAsync();
        Assert.Same(snapshot, restarted.Current);
        Assert.Equal(settled.FullBuilds, restarted.Work.FullBuilds);
        Assert.Equal(settled.CatalogPages, restarted.Work.CatalogPages);
        Assert.Equal(settled.ThreadReads, restarted.Work.ThreadReads);
        Assert.Equal(settled.ManifestChecks + 8, restarted.Work.ManifestChecks);
    }

    [Fact]
    public async Task WarmStartAndRepeatedRebuildsReleaseReplacedEntries()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        ResourceId large = new("src", "g", "300");
        CapturedPost[] posts = Enumerable.Range(300, 8).Select(post => new CapturedPost(post.ToString(), post,
            PostFieldPresence.All, Attachments: Enumerable.Range(0, 64).Select(position =>
                Attachment(position, $"{post}-{position}", $"{post}-{position}.png")).ToArray())).ToArray();
        await CaptureAsync(temp.Path, large, "Large thread", Path.Combine(temp.Path, "media", "large"), posts);
        await Start(temp.Path).RefreshAsync();
        ArchiveIndexSession restarted = Start(temp.Path);
        await restarted.ReadAsync(CancellationToken.None);
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        for (int round = 0; round < 3; round++)
        {
            var (snapshot, entry) = ObserveGeneration(restarted, large);
            string title = "Replaced " + round;
            await catalog.UpdateObservedTitleAsync(large, title);
            if (round == 0) await restarted.RefreshAsync(force: true);
            else await restarted.PollAsync();
            await restarted.DrainAsync();
            Assert.Contains(restarted.Current!.Entries, row => row.Thread == large && row.ThreadTitle == title);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(snapshot.TryGetTarget(out _));
            Assert.False(entry.TryGetTarget(out _));
        }
        GC.KeepAlive(restarted);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<MediaLibrarySnapshot>, WeakReference<MediaLibraryEntry>) ObserveGeneration(
        ArchiveIndexSession index, ResourceId thread)
    {
        var snapshot = Assert.IsType<MediaLibrarySnapshot>(index.Current);
        return (new(snapshot), new(snapshot.Entries.First(entry => entry.Thread == thread)));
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
