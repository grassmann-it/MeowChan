using System.Diagnostics;
using System.Runtime.CompilerServices;
using MeowChan.Archive;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;
using static MeowChan.Tests.MediaLibraryIndexTests;

namespace MeowChan.Tests;

public sealed class ArchiveIndexCacheTests(ITestOutputHelper output)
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
        ArchiveIndexWork beforeReceipt = restarted.Work;
        await WriteManifestAsync(Path.Combine(temp.Path, "media", "a"), A, new File_("later.png", "new", [4, 5, 6]));
        MediaLibrarySnapshot receiptDelta = await restarted.ReconcileAsync();
        ArchiveIndexWork receiptWork = restarted.Work.Since(beforeReceipt);
        Assert.Equal(0L, receiptWork.FullBuilds);
        Assert.Equal(1L, receiptWork.DeltaThreads);
        Assert.Equal(1L, receiptWork.PointThreads);
        Assert.Same(saved.Threads.Single(row => row.Thread == B), receiptDelta.Threads.Single(row => row.Thread == B));
        Assert.Same(saved.Entries.Single(entry => entry.Thread == B), receiptDelta.Entries.Single(entry => entry.Thread == B));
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

        ArchiveIndexSession persistedSession = Start(temp.Path);
        MediaLibrarySnapshot persisted = Assert.IsType<MediaLibrarySnapshot>(await persistedSession.ReadAsync(CancellationToken.None));
        Assert.Equal(delta.ArchiveThreads, persisted.ArchiveThreads);
        Assert.Equal(delta.Entries, persisted.Entries);
        ArchiveIndexPreview preview = Assert.IsType<ArchiveIndexPreview>(await persistedSession.ReadCachePreviewAsync(default));
        Assert.Equal(persisted.ArchiveThreads, preview.Snapshot.ArchiveThreads);
        Assert.Contains(preview.Snapshot.Entries, entry => entry.Thread == A && entry.ThreadTitle == "Renamed");
        Assert.DoesNotContain(preview.Snapshot.Entries, entry => entry.Thread == B);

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
    public async Task IdlePollingWaitsForDemandAndKeepsTheValidatedProjection()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        ArchiveIndexSession index = Start(temp.Path);

        await index.ReconcileAsync();
        Assert.Null(index.Current);
        Assert.Equal(default(ArchiveIndexWork), index.Work);

        MediaLibrarySnapshot snapshot = await index.RefreshAsync();
        ArchiveIndexWork settled = index.Work;
        for (int i = 0; i < 4; i++) await index.ReconcileAsync();
        Assert.Same(snapshot, index.Current);
        Assert.Equal(new ArchiveIndexWork(0, 0, 0, 8, 0, 0), index.Work.Since(settled));
    }

    [Theory]
    [InlineData("poll")]
    [InlineData("dirty")]
    [InlineData("refresh")]
    public async Task UnchangedUnconfirmedBlocksBackOffAndRecover(string trigger)
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        string manifest = Path.Combine(temp.Path, "media", "a", MediaStore.ManifestFileName);
        string parked = manifest + ".parked";
        File.Move(manifest, parked);
        await File.WriteAllTextAsync(manifest, "{ invalid");
        BudgetTime clock = new();
        ArchiveIndexSession index = new(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token), () => temp.Path,
            () => (MediaLibraryIndexCache.DefaultLimitBytes, MediaLibraryIndexCache.DefaultEntryLimit,
                MediaLibraryIndexCache.DefaultThreadLimit), CancellationToken.None, retryClock: clock);

        MediaLibrarySnapshot broken = await index.RefreshAsync();
        Assert.False(broken.Complete);
        Assert.DoesNotContain(broken.Entries, entry => entry.Thread == A && entry.Presence == MediaLibraryPresence.Present);
        MediaLibraryEntry healthy = broken.Entries.Single(entry => entry.Thread == B);
        await AssertDeltaAsync(1);
        for (int delay = 2; delay <= 1800; delay *= 2)
        {
            clock.Advance(TimeSpan.FromSeconds(delay - 1));
            await AssertDeltaAsync(0);
            clock.Advance(TimeSpan.FromSeconds(1));
            await AssertDeltaAsync(1);
        }
        // The next failure waits 1800 seconds, and so does the one after it.
        clock.Advance(TimeSpan.FromSeconds(1799));
        await AssertDeltaAsync(0);
        clock.Advance(TimeSpan.FromSeconds(1));
        await AssertDeltaAsync(1);

        File.Move(parked, manifest, overwrite: true);
        await AssertDeltaAsync(0);
        MediaLibrarySnapshot repaired;
        if (trigger == "dirty")
        {
            index.MarkDirty([A]);
            repaired = await index.ReconcileAsync(checkExternal: false);
        }
        else if (trigger == "refresh") repaired = await index.RefreshAsync(force: true);
        else
        {
            clock.Advance(TimeSpan.FromSeconds(1799));
            await AssertDeltaAsync(0);
            clock.Advance(TimeSpan.FromSeconds(1));
            repaired = await index.ReconcileAsync();
        }
        Assert.True(repaired.Complete);
        Assert.Contains(repaired.Entries, entry => entry.Thread == A && entry.Presence == MediaLibraryPresence.Present);
        Assert.Same(healthy, repaired.Entries.Single(entry => entry.Thread == B));
        await AssertDeltaAsync(0);

        async Task AssertDeltaAsync(long expected)
        {
            ArchiveIndexWork before = index.Work;
            await index.ReconcileAsync();
            ArchiveIndexWork work = index.Work.Since(before);
            Assert.Equal(expected, work.DeltaThreads);
            Assert.Equal(expected, work.PointThreads);
        }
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
        await Task.Run(() => WaitForSnapshotOperation(() => Start(temp.Path).RefreshAsync()));
        ArchiveIndexSession restarted = Start(temp.Path);
        var previousResult = await Task.Run(() => WaitForSnapshotOperation(() => restarted.ReadAsync(CancellationToken.None)));
        MediaLibraryEntry unchanged = ObserveUnchangedEntry(restarted);
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        for (int round = 0; round < 3; round++)
        {
            var (snapshot, entry) = ObserveGeneration(restarted, large);
            var before = restarted.Generations;
            output.WriteLine($"Round {round + 1} observed={before.Current}, before={before}");
            string title = "Replaced " + round;
            await catalog.UpdateObservedTitleAsync(large, title);
            bool force = round == 0;
            var nextResult = await Task.Run(() => WaitForSnapshotOperation(() =>
                force ? restarted.RefreshAsync(force: true) : restarted.ReconcileAsync()));
            await restarted.DrainAsync();
            var after = restarted.Generations;
            output.WriteLine($"Round {round + 1} observed={before.Current}, current={after.Current}, saved={after.Saved}, "
                + $"refused={after.Refused}, task result={after.LastResult}");
            Assert.NotEqual(before.Current, after.Current);
            Assert.Equal(after.Current, after.LastResult);
            AssertGeneration(restarted, large, title, unchanged);
            AssertCollected(before.Current, snapshot, entry, previousResult);
            previousResult = nextResult;
        }
        GC.KeepAlive(restarted);
    }

    // Let the result-bearing task leave the stack before the fixture can start another round.
    // The test awaits the pool task, whose result is only a weak reference to the operation.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Task> WaitForSnapshotOperation(Func<Task> start)
    {
        Task work = start();
        work.GetAwaiter().GetResult();
        return new(work);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MediaLibraryEntry ObserveUnchangedEntry(ArchiveIndexSession index) =>
        Assert.IsType<MediaLibrarySnapshot>(index.Current).Entries.Single(entry => entry.Thread == B);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertGeneration(ArchiveIndexSession index, ResourceId thread, string title, MediaLibraryEntry unchanged)
    {
        var current = Assert.IsType<MediaLibrarySnapshot>(index.Current);
        Assert.Contains(current.Entries, row => row.Thread == thread && row.ThreadTitle == title);
        Assert.Same(unchanged, current.Entries.Single(entry => entry.Thread == B));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AssertCollected(long generation, WeakReference<MediaLibrarySnapshot> snapshot,
        WeakReference<MediaLibraryEntry> entry, WeakReference<Task> result)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        bool snapshotAlive = IsAlive(snapshot);
        bool entryAlive = IsAlive(entry);
        bool resultAlive = IsAlive(result);
        bool resultHoldsSnapshot = ResultHoldsSnapshot(result, snapshot);
        output.WriteLine($"Retired generation {generation} after GC: snapshot alive={snapshotAlive}, entry alive={entryAlive}, "
            + $"result task alive={resultAlive}, result task holds snapshot={resultHoldsSnapshot}");
        // Give an attached debugger the first survivor with no strong reference from the test's probe.
        if (Debugger.IsAttached && (snapshotAlive || entryAlive)) Debugger.Break();
        Assert.False(snapshotAlive);
        Assert.False(entryAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsAlive<T>(WeakReference<T> reference) where T : class => reference.TryGetTarget(out _);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ResultHoldsSnapshot(WeakReference<Task> result, WeakReference<MediaLibrarySnapshot> snapshot) =>
        result.TryGetTarget(out var task) && task is Task<MediaLibrarySnapshot> { IsCompletedSuccessfully: true } completed
        && snapshot.TryGetTarget(out var target) && ReferenceEquals(completed.Result, target);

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
        ArchiveIndexSession restarted = Start(temp.Path);
        MediaLibrarySnapshot cached = Assert.IsType<MediaLibrarySnapshot>(await restarted.ReadAsync(CancellationToken.None));
        Assert.DoesNotContain(cached.ArchiveThreads, row => row.Id == provider);
        ArchiveIndexPreview preview = Assert.IsType<ArchiveIndexPreview>(await restarted.ReadCachePreviewAsync(default));
        Assert.DoesNotContain(preview.Snapshot.ArchiveThreads, row => row.Id == provider);
        Assert.DoesNotContain(preview.Snapshot.Entries, row => row.Thread == provider);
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
    public async Task PagerReadsAreEstimatedSeparatelyForIndexJournalAndArchiveCatalog()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        await Start(temp.Path).RefreshAsync();

        using IDisposable recording = PerformanceWorkCounters.ActivateShared();
        MediaReadTotals before = MediaReadAttribution.Capture();
        ArchiveIndexSession restarted = Start(temp.Path);
        Assert.NotNull(await restarted.ReadCachePreviewAsync(default));
        MediaReadTotals preview = MediaReadAttribution.Capture().Since(before);
        Assert.True(preview.ArchiveIndexPagerEstimate > 0);
        Assert.NotNull(await restarted.ReadAsync(default));
        Assert.True(MediaReadAttribution.Capture().Since(before).ArchiveIndexPagerEstimate > preview.ArchiveIndexPagerEstimate);

        before = MediaReadAttribution.Capture();
        await using (ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path))
            Assert.Equal(2, (await reader.ListThreadsAsync()).Items.Count);
        Assert.True(MediaReadAttribution.Capture().Since(before).ArchivePagerEstimate > 0);

        before = MediaReadAttribution.Capture();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        WorkStateStore journal = new(temp.Path, lease);
        journal.CommitIntent(new WorkResource { Url = "https://offline.invalid/100", OutputRoot = temp.Path,
            Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        Assert.Single(journal.LoadResources());
        Assert.True(MediaReadAttribution.Capture().Since(before).JournalPagerEstimate > 0);
    }

    [Fact]
    public async Task FirstSnapshotRespectsTheByteBudget()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        ArchiveIndexSession small = Start(temp.Path, bytes: 4096);
        Assert.Null(await small.ReadAsync(CancellationToken.None));
        Assert.NotEmpty((await small.RefreshAsync()).Entries);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.TooLarge, small.CacheWrite?.Status);
        Assert.False(File.Exists(CachePath(temp.Path)));
    }

    [Fact]
    public async Task OnlyTheFixedReadCeilingRejectsAnOtherwiseValidSnapshotForSize()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        await Start(temp.Path).RefreshAsync();
        string path = CachePath(temp.Path);
        // Sparse padding leaves the SQLite pages and their checksums intact.
        using (var file = File.OpenWrite(path)) file.SetLength(MediaLibraryIndexCache.MaximumBytes);
        var atLimit = Start(temp.Path);
        Assert.NotNull(await atLimit.ReadCachePreviewAsync(default));
        Assert.NotNull(await atLimit.ReadAsync(default));

        using (var file = File.OpenWrite(path)) file.SetLength(MediaLibraryIndexCache.MaximumBytes + 1);
        var over = Start(temp.Path);
        Assert.Null(await over.ReadCachePreviewAsync(default));
        Assert.Null(await over.ReadAsync(default));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task LoweringTheWriteBudgetKeepsThePreviewAndBodyUntilAnUpdateFits()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        var saved = await Start(temp.Path).RefreshAsync();
        string path = CachePath(temp.Path);
        byte[] original = await File.ReadAllBytesAsync(path);
        long budget = 4096;
        Assert.True(original.Length > budget);
        ArchiveIndexSession index = new(temp.Path, token => ArchiveReader.OpenAsync(temp.Path, token), () => temp.Path,
            () => (budget, MediaLibraryIndexCache.DefaultEntryLimit, MediaLibraryIndexCache.DefaultThreadLimit), default);

        var preview = Assert.IsType<ArchiveIndexPreview>(await index.ReadCachePreviewAsync(default));
        Assert.Equal(saved.ArchiveThreads, preview.Snapshot.ArchiveThreads);
        Assert.Null(index.Current);
        var loaded = Assert.IsType<MediaLibrarySnapshot>(await index.ReadAsync(default));
        Assert.True(MediaLibrarySnapshot.SameContent(saved, loaded));
        Assert.Same(loaded, await index.RefreshAsync());
        Assert.Equal(default(ArchiveIndexWork), index.Work);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.TooLarge, index.CacheWrite?.Status);
        Assert.Equal(original.Length, index.CacheWrite?.Bytes);
        Assert.Equal(budget, index.CacheWrite?.LimitBytes);

        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await catalog.UpdateObservedTitleAsync(A, "New title");
        index.MarkDirty([A]);
        var changed = await index.ReconcileAsync(checkExternal: false);
        Assert.Contains(changed.ArchiveThreads, row => row.Id == A && row.Title == "New title");
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.TooLarge, index.CacheWrite?.Status);
        Assert.Equal(index.Generations.Current, index.Generations.Refused);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.Equal(saved.ArchiveThreads, (await Start(temp.Path, bytes: budget).ReadAsync(default))?.ArchiveThreads);

        budget = MediaLibraryIndexCache.DefaultLimitBytes;
        Assert.Same(changed, await index.RefreshAsync());
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Written, index.CacheWrite?.Status);
        Assert.Equal(changed.ArchiveThreads, (await Start(temp.Path).ReadAsync(default))?.ArchiveThreads);
    }

    [Fact]
    public async Task FullDatabaseRollsBackGrowthAndASmallerReplacementCanFitAfterDeletion()
    {
        using TempDirectory temp = new();
        await SeedAsync(temp.Path);
        if (!HasFileIdentity(temp.Path)) return;
        var saved = await Start(temp.Path).RefreshAsync();
        string path = CachePath(temp.Path);
        long budget = new FileInfo(path).Length;
        var index = Start(temp.Path, bytes: budget);
        Assert.NotNull(await index.ReadAsync(default));

        ResourceId added = new("src", "g", "300");
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await catalog.CaptureAsync(new(added, "https://offline.invalid/300", "More", ThreadSourceState.Archived,
            DateTimeOffset.UtcNow, Path.Combine(temp.Path, "media", "more"),
            [new CapturedPost("300", 0, PostFieldPresence.All, Attachments: Enumerable.Range(0, 32)
                .Select(i => Attachment(i, $"media-{i}", $"{i}.png")).ToArray())]));
        var larger = await index.ReconcileAsync();
        Assert.Equal(0L, index.Work.FullBuilds);
        Assert.Contains(larger.ArchiveThreads, row => row.Id == added);
        Assert.True(MediaLibraryIndexCache.PlainLowerBoundBytes(larger.Entries) < budget);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.TooLarge, index.CacheWrite?.Status);
        Assert.Equal(saved.ArchiveThreads, (await Start(temp.Path).ReadAsync(default))?.ArchiveThreads);

        await Start(temp.Path).RefreshAsync(force: true);
        Assert.True(new FileInfo(path).Length > budget);
        var lowered = Start(temp.Path, bytes: budget);
        Assert.Equal(larger.ArchiveThreads, (await lowered.ReadAsync(default))?.ArchiveThreads);
        await catalog.DeleteThreadsAsync([added]);
        await lowered.ReconcileAsync();
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Written, lowered.CacheWrite?.Status);
        Assert.True(new FileInfo(path).Length <= budget);
        Assert.Equal(saved.ArchiveThreads, (await Start(temp.Path).ReadAsync(default))?.ArchiveThreads);
    }

    private static bool HasFileIdentity(string profile) =>
        RegularProfileFile.TryGetIdentity(Path.Combine(profile, "archive.db")) != null;

    private static string CachePath(string profile) => Path.Combine(profile, "cache", ArchiveIndexCache.FileName);

    private static ArchiveIndexSession Start(string profile, string? mediaRoot = null, long bytes = MediaLibraryIndexCache.DefaultLimitBytes) =>
        new(profile, token => ArchiveReader.OpenAsync(profile, token), () => mediaRoot ?? profile,
            () => (bytes, MediaLibraryIndexCache.DefaultEntryLimit, MediaLibraryIndexCache.DefaultThreadLimit), CancellationToken.None);
}
