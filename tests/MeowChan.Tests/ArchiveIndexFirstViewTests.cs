using System.Runtime.InteropServices;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using static MeowChan.Tests.MediaLibraryIndexTests;

namespace MeowChan.Tests;

public sealed class ArchiveIndexFirstViewTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);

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

    [Theory]
    [InlineData(1)]
    [InlineData(63)]
    public async Task SharedColdIndexPublishesAfterSparseStartingPagesAndContinuesWithoutReopening(int firstEntries)
    {
        using TempDirectory temp = new();
        string first = Path.Combine(temp.Path, "media", "first"), rest = Path.Combine(temp.Path, "media", "rest");
        int metadata = ArchiveIndexPreviewLimits.DefaultColdPageSize + 1;
        await SeedMetadataThreadsAsync(temp.Path, metadata);
        await WriteManifestAsync(first, A, Enumerable.Range(0, firstEntries)
            .Select(index => new File_($"preview-{index}.png", $"media-{index}", BitConverter.GetBytes(index))).ToArray());
        await CaptureAsync(temp.Path, A, "First thread with media", first);
        await WriteManifestAsync(rest, B, new File_("rest.png", "rest", [1, 2, 3]));
        await CaptureAsync(temp.Path, B, "Remaining thread", rest);
        Execute(Path.Combine(temp.Path, "archive.db"), """
            UPDATE archive_threads SET first_seen_at='2026-12-01T00:00:00.0000000+00:00' WHERE source='metadata'
            """);
        using CancellationTokenSource lifetime = new(TestTimeout);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource readingRest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MediaLibrarySnapshot> firstTiles = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int opens = 0, firstReads = 0, publications = 0;
        ArchiveIndexSession index = Open(temp.Path, token =>
        {
            Interlocked.Increment(ref opens);
            return ArchiveReader.OpenAsync(temp.Path, token);
        }, lifetime.Token, new MediaManifestCache(ReadManifest));
        index.FirstTilesReady += snapshot =>
        {
            Interlocked.Increment(ref publications);
            firstTiles.TrySetResult(snapshot);
        };

        Task<MediaLibrarySnapshot> refresh = index.RefreshAsync();
        try
        {
            await readingRest.Task.WaitAsync(lifetime.Token);
            MediaLibrarySnapshot preview = await firstTiles.Task.WaitAsync(lifetime.Token);
            Assert.False(refresh.IsCompleted);
            Assert.Same(preview, index.FirstTiles);
            Assert.False(preview.Complete);
            Assert.Equal(firstEntries, preview.Entries.Count);
            Assert.All(preview.Entries, entry =>
            {
                Assert.Equal(A, entry.Thread);
                Assert.Equal(MediaLibraryPresence.Present, entry.Presence);
            });
        }
        finally
        {
            release.TrySetResult();
            await index.DrainAsync().WaitAsync(TestTimeout);
        }

        MediaLibrarySnapshot completed = await refresh;
        Assert.True(completed.Complete);
        Assert.Equal(metadata + 2, completed.ArchiveThreads.Count);
        Assert.Equal(firstEntries + 1, completed.Entries.Count);
        Assert.Equal(1, opens);
        Assert.Equal(1, firstReads);
        Assert.Equal(1, publications);

        async Task<MediaAssetSnapshot> ReadManifest(string directory, CancellationToken token)
        {
            if (directory == first) Interlocked.Increment(ref firstReads);
            if (directory == rest)
            {
                readingRest.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return await MediaAssetReader.OpenForPreviewAsync(directory, token);
        }
    }

    private static bool SupportsIdentity => OperatingSystem.IsWindows() ||
        ((OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) &&
            RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64);

    public sealed class FileIdentityFactAttribute : FactAttribute
    {
        public FileIdentityFactAttribute()
        {
            if (!SupportsIdentity) Skip = "Requires native profile file identity on Windows or Linux/macOS x64/arm64.";
        }
    }

    public sealed class FileIdentityTheoryAttribute : TheoryAttribute
    {
        public FileIdentityTheoryAttribute()
        {
            if (!SupportsIdentity) Skip = "Requires native profile file identity on Windows or Linux/macOS x64/arm64.";
        }
    }

    [FileIdentityFact]
    public async Task WarmPreviewAndBackgroundPollsDoNotOpenTheCacheBodyBeforeDemand()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        Assert.NotNull(RegularProfileFile.TryGetIdentity(Path.Combine(temp.Path, "archive.db")));
        MediaLibrarySnapshot saved = await Open(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token)).RefreshAsync();
        int reads = 0;
        ArchiveIndexSession restarted = Open(temp.Path, _ => throw new InvalidOperationException("The live catalog was opened."),
            beforeCacheBody: _ => Interlocked.Increment(ref reads));

        ArchiveIndexPreview preview = Assert.IsType<ArchiveIndexPreview>(await restarted.ReadCachePreviewAsync(default));
        for (int i = 0; i < 10; i++) await restarted.ReconcileAsync();
        restarted.MarkDirty([A]);
        await restarted.ReconcileAsync(checkExternal: false);
        Assert.Equal(0, reads);
        Assert.Null(restarted.Current);
        Assert.Same(preview, await restarted.ReadCachePreviewAsync(default));

        MediaLibrarySnapshot whole = Assert.IsType<MediaLibrarySnapshot>(await restarted.ReadAsync(default));
        Assert.True(whole.Complete);
        Assert.True(MediaLibrarySnapshot.SameContent(saved, whole));
        Assert.Equal(saved.ArchiveThreads, whole.ArchiveThreads);
        Assert.All(preview.Snapshot.Entries, entry => Assert.Contains(whole.Entries, loaded => ReferenceEquals(entry, loaded)));
        Assert.Same(whole, await restarted.RefreshAsync());
        Assert.Equal(1, reads);
        Assert.Equal(default(ArchiveIndexWork), restarted.Work);
    }

    [FileIdentityFact]
    public async Task DirtyThreadsSurviveReconciliationBeforeTheCacheBodyIsRead()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        Assert.NotNull(RegularProfileFile.TryGetIdentity(Path.Combine(temp.Path, "archive.db")));
        await Open(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token)).RefreshAsync();

        ArchiveIndexSession restarted = Open(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token));
        Assert.NotNull(await restarted.ReadCachePreviewAsync(default));
        await WriteManifestAsync(Path.Combine(temp.Path, "media", "a"), A, new File_("later.png", "new", [4, 5, 6]));
        restarted.MarkDirty([A]);
        await restarted.ReconcileAsync(checkExternal: false);
        Assert.Null(restarted.Current);
        Assert.Equal(default(ArchiveIndexWork), restarted.Work);

        Assert.NotNull(await restarted.ReadAsync(default));
        MediaLibrarySnapshot refreshed = await restarted.ReconcileAsync(checkExternal: false);
        Assert.Contains(refreshed.Entries, entry => entry.Thread == A && entry.Name == "later.png");
        Assert.Equal(new ArchiveIndexWork(0, 0, 0, 0, 1, 1), restarted.Work);
    }

    [FileIdentityTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartPublishesABoundedCheckedPrefixWhileTheCacheBodyIsHeld(bool damagedBody)
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        const int threads = ArchiveIndexPreviewLimits.DefaultThreadLimit;
        await SeedMetadataThreadsAsync(temp.Path, threads);
        string database = Path.Combine(temp.Path, "archive.db");
        Assert.NotNull(RegularProfileFile.TryGetIdentity(database));
        Execute(database, """
            UPDATE archive_threads SET first_seen_at='2026-12-01T00:00:00.0000000+00:00'
            WHERE source='metadata'
            """);

        MediaLibrarySnapshot saved = await Open(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token)).RefreshAsync();
        string cache = Path.Combine(temp.Path, "cache", ArchiveIndexCache.FileName);
        if (damagedBody) Execute(cache, "UPDATE threads SET digest=zeroblob(32) WHERE source='src' AND thread='100'");
        using CancellationTokenSource lifetime = new();
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ArchiveIndexSession restarted = Open(temp.Path, _ => throw new InvalidOperationException("Live catalog is unavailable."),
            lifetime.Token, beforeCacheBody: token =>
            {
                held.SetResult();
                release.Task.WaitAsync(token).GetAwaiter().GetResult();
            });
        int revocations = 0;
        restarted.Changed += () => Interlocked.Increment(ref revocations);
        Task<MediaLibrarySnapshot?> whole = restarted.ReadAsync(lifetime.Token);
        ArchiveIndexPreview preview;
        string phase = "waiting for the cache body";
        try
        {
            Assert.Same(held.Task, await Task.WhenAny(held.Task, whole).WaitAsync(TestTimeout));
            phase = "reading the preview while the body is held";
            preview = Assert.IsType<ArchiveIndexPreview>(await restarted.ReadCachePreviewAsync(default).WaitAsync(TestTimeout));
            Assert.Null(restarted.Current);
            Assert.False(whole.IsCompleted);
            Assert.False(preview.Snapshot.Complete);
            Assert.Equal(saved.ArchiveThreads.Count, preview.ThreadCount);
            Assert.Equal(threads, preview.Snapshot.ArchiveThreads.Count);
            Assert.All(preview.Snapshot.ArchiveThreads, summary => Assert.Equal("metadata", summary.Id.Source));
            Assert.InRange(preview.DecodedBytes, 1, ArchiveIndexPreviewLimits.DefaultPayloadKiB * 1024);
            Assert.NotEmpty(preview.Snapshot.Entries);
            Assert.InRange(preview.Snapshot.Entries.Count, 1, ArchiveIndexPreviewLimits.DefaultEntryLimit);
            Assert.All(preview.Snapshot.Entries, entry => Assert.Equal(MediaLibraryPresence.Present, entry.Presence));
        }
        catch (Exception error)
        {
            release.TrySetResult();
            lifetime.Cancel();
            try { await restarted.DrainAsync().WaitAsync(TestTimeout); }
            catch (Exception cleanup) { error.Data["DrainAsync"] = cleanup; }
            throw new InvalidOperationException($"Failed while {phase} (damagedBody={damagedBody}).", error);
        }

        release.SetResult();
        await whole.WaitAsync(TestTimeout);
        await restarted.DrainAsync().WaitAsync(TestTimeout);

        if (damagedBody)
        {
            Assert.Equal(1, revocations);
            Assert.Null(await whole);
            Assert.Null(await restarted.ReadCachePreviewAsync(default));
            Assert.False(File.Exists(cache));
            return;
        }
        Assert.Equal(0, revocations);
        MediaLibrarySnapshot loaded = Assert.IsType<MediaLibrarySnapshot>(await whole);
        Assert.True(loaded.Complete);
        Assert.Equal(loaded.ArchiveThreads.Take(threads), preview.Snapshot.ArchiveThreads);
        Assert.All(preview.Snapshot.Entries, entry => Assert.Contains(entry, loaded.Entries));
    }

    [FileIdentityTheory]
    [InlineData("UPDATE first_page SET digest=zeroblob(32)")]
    [InlineData("UPDATE first_page SET generation=zeroblob(16)")]
    [InlineData("UPDATE first_page SET entries=zeroblob(1024*1024)")]
    [InlineData("DROP TABLE first_page; ALTER TABLE snapshot DROP COLUMN generation; PRAGMA user_version=1")]
    public async Task InvalidOrOlderFirstPageIsDiscardedAndRebuilt(string damage)
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        Assert.NotNull(RegularProfileFile.TryGetIdentity(Path.Combine(temp.Path, "archive.db")));
        ArchiveIndexSession Start() => Open(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token));
        MediaLibrarySnapshot saved = await Start().RefreshAsync();
        string cache = Path.Combine(temp.Path, "cache", ArchiveIndexCache.FileName);
        ArchiveIndexSession original = Start();
        Assert.NotNull(await original.ReadCachePreviewAsync(default));
        Assert.NotNull(await original.ReadAsync(default));
        Execute(cache, damage);
        ArchiveIndexSession damaged = Start();
        Assert.Null(await damaged.ReadCachePreviewAsync(default));
        Assert.Null(await damaged.ReadAsync(default));
        Assert.Equal(saved.Entries, (await damaged.RefreshAsync()).Entries);
        ArchiveIndexSession rebuilt = Start();
        Assert.NotNull(await rebuilt.ReadCachePreviewAsync(default));
        Assert.NotNull(await rebuilt.ReadAsync(default));
    }

    [FileIdentityTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedFirstPageRemovesOnlyTheReservedOriginal(bool purged)
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        string directory = Path.Combine(temp.Path, "media", "a");
        Assert.NotNull(RegularProfileFile.TryGetIdentity(Path.Combine(temp.Path, "archive.db")));
        ArchiveIndexSession Start() => Open(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token));
        await Start().RefreshAsync();
        using ProfileLease owner = ProfileLease.Acquire(temp.Path);
        LegacyTrashMediaAccessTests.Reserve(owner, Path.Combine(directory, "shared.png"), [1, 2, 3],
            purged ? LegacyTrashPhase.Purged : LegacyTrashPhase.Parked);
        ArchiveIndexSession restarted = Start();
        ArchiveIndexPreview preview = Assert.IsType<ArchiveIndexPreview>(await restarted.ReadCachePreviewAsync(default));
        Assert.NotNull(await restarted.ReadAsync(default));
        Assert.Contains(preview.Snapshot.Entries, entry => entry.Thread == A && entry.Name == "shared.png");
        Assert.Contains(preview.Snapshot.Entries, entry => entry.Thread == A && entry.Name == "loose.webm");
        MediaLibrarySnapshot display = await new MediaManifestCache(profileDirectory: temp.Path)
            .ForCachedDisplayAsync(preview.Snapshot, default);
        Assert.DoesNotContain(display.Entries, entry => entry.Thread == A && entry.Name == "shared.png");
        Assert.Contains(display.Entries, entry => entry.Thread == A && entry.Name == "loose.webm");
        Assert.Single(display.Entries.Where(entry => entry.Thread == B));
    }

    [Fact]
    public async Task DirtyArchiveThreadReconcilesAChangedTrashReservationWithoutManifestChanges()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        using var lifetime = new CancellationTokenSource(TestTimeout);
        var index = Open(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token), lifetime.Token);
        Assert.True(IsPresent(await index.RefreshAsync()));
        using ProfileLease owner = ProfileLease.Acquire(temp.Path);
        var parked = LegacyTrashMediaAccessTests.Reserve(owner, Path.Combine(temp.Path, "media", "a", "shared.png"),
            [1, 2, 3], LegacyTrashPhase.Parked);
        index.MarkDirty([A]);
        Assert.False(IsPresent(await index.ReconcileAsync(checkExternal: false)));
        // Force a retry without changing files. Marking this thread again must bypass its backoff.
        index.MarkDirty([A]);
        Assert.False(IsPresent(await index.ReconcileAsync(checkExternal: false)));
        new LegacyTrashStore(owner).Remove(parked);
        index.MarkDirty([A]);
        Assert.True(IsPresent(await index.ReconcileAsync(checkExternal: false)));

        static bool IsPresent(MediaLibrarySnapshot view) =>
            view.Entries.Any(entry => entry.Thread == A && entry.Name == "shared.png" && entry.Presence == MediaLibraryPresence.Present);
    }

    private static ArchiveIndexSession Open(string profile, Func<CancellationToken, Task<ArchiveReader>> reader,
        CancellationToken token = default, MediaManifestCache? manifests = null, Action<CancellationToken>? beforeCacheBody = null) =>
        new(profile, reader, () => profile, () => (MediaLibraryIndexCache.DefaultLimitBytes, MediaLibraryIndexCache.DefaultEntryLimit,
            MediaLibraryIndexCache.DefaultThreadLimit), token, manifests, beforeCacheBody: beforeCacheBody);

    private static void Execute(string path, string sql)
    {
        using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
