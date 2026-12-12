using System.Security.Cryptography;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>P53-PERF-V10: shared decodes, memory admission and the lifetimes of decoded previews.</summary>
[Collection("Avalonia global state")]
public sealed class PreviewCacheAndDecodeLifetimeTests
{
    private sealed class Preview(long bytes = 1) : IDisposable
    {
        internal long Bytes { get; } = bytes;
        internal int Disposals;
        public void Dispose() => Disposals++;
    }

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static MediaThumbnailCache<Preview> Cache(long budget = long.MaxValue) => new(preview => preview.Bytes, 16, budget);

    // ---- P-063: one running decode per key, independent leases and cancellation ----

    [Fact]
    public async Task ParallelMissesOfOneKeyRunOneDecodeAndGetOneLeaseEach()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int decodes = 0;
        Task<Preview?> Miss() => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => { Interlocked.Increment(ref decodes); return decoded.Task; }, CancellationToken.None);

        Task<Preview?>[] views = { Miss(), Miss(), Miss() };
        Assert.Equal(1, inflight.Running);
        using Preview result = new();
        decoded.SetResult(result);
        Preview?[] shown = await Task.WhenAll(views).WaitAsync(Wait);

        Assert.Equal(1, decodes);
        Assert.All(shown, preview => Assert.Same(result, preview));
        Assert.Equal(3, cache.LeasesOf(result));
        Assert.Equal(0, inflight.Running);
        foreach (Preview? preview in shown) cache.Release(preview!);
        Assert.Equal(0, cache.LeasesOf(result));
        Assert.Equal(0, result.Disposals); // still retained for the next view
    }

    [Fact]
    public async Task OneCancelledViewDoesNotCancelTheSharedDecodeOfTheOthers()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken decodeToken = default;
        using CancellationTokenSource first = new();
        Task<Preview?> Miss(CancellationToken token) => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image,
            "bytes", shared => { decodeToken = shared; return decoded.Task; }, token);

        Task<Preview?> cancelled = Miss(first.Token);
        Task<Preview?> remaining = Miss(CancellationToken.None);
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled).WaitAsync(Wait);
        Assert.False(decodeToken.IsCancellationRequested);

        using Preview result = new();
        decoded.SetResult(result);
        Assert.Same(result, await remaining.WaitAsync(Wait));
        Assert.Equal(1, cache.LeasesOf(result));
        cache.Release(result);
    }

    [Fact]
    public async Task TheLastCancelledViewCancelsTheDecodeAndALateBitmapIsDisposed()
    {
        MediaThumbnailCache<Preview> cache = Cache(budget: 0); // nothing is retained: the late bitmap must not leak
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken decodeToken = default;
        using CancellationTokenSource a = new(), b = new();
        Task<Preview?> Miss(CancellationToken token) => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image,
            "bytes", shared => { decodeToken = shared; return decoded.Task; }, token);

        Task<Preview?> first = Miss(a.Token), second = Miss(b.Token);
        a.Cancel();
        Assert.False(decodeToken.IsCancellationRequested);
        b.Cancel();
        Assert.True(decodeToken.IsCancellationRequested);
        Assert.Equal(0, inflight.Running);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first).WaitAsync(Wait);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second).WaitAsync(Wait);

        // The native decode ignored the token and still delivered a bitmap: it is freed, not kept alive by nobody.
        using Preview late = new();
        decoded.SetResult(late);
        await WaitUntil(() => late.Disposals == 1);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task AViewArrivingAfterTheLastCancellationStartsAFreshDecode()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> stuck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource gone = new();
        Task<Preview?> abandoned = MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => stuck.Task, gone.Token);
        gone.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned).WaitAsync(Wait);

        using Preview fresh = new();
        Preview? shown = await MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => Task.FromResult<Preview?>(fresh), CancellationToken.None).WaitAsync(Wait);
        Assert.Same(fresh, shown);
        cache.Release(fresh);
        stuck.SetResult(null);
    }

    [Fact]
    public async Task AnOversizedSharedDecodeIsLeasedToEveryViewAndDisposedByTheLastRelease()
    {
        MediaThumbnailCache<Preview> cache = Cache(budget: 4);
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Preview?> Miss() => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => decoded.Task, CancellationToken.None);
        Task<Preview?> a = Miss(), b = Miss();
        using Preview large = new(bytes: 100);
        decoded.SetResult(large);
        await Task.WhenAll(a, b).WaitAsync(Wait);

        Assert.Equal(0, cache.Count);
        Assert.Equal(2, cache.LeasesOf(large));
        cache.Release(large);
        Assert.Equal(0, large.Disposals);
        cache.Release(large);
        Assert.Equal(1, large.Disposals);
    }

    [Fact]
    public async Task AFailedSharedDecodeReachesEveryWaitingView()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Preview?> Miss() => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => decoded.Task, CancellationToken.None);
        Task<Preview?> a = Miss(), b = Miss();
        decoded.SetException(new InvalidDataException("broken"));
        await Assert.ThrowsAsync<InvalidDataException>(() => a).WaitAsync(Wait);
        await Assert.ThrowsAsync<InvalidDataException>(() => b).WaitAsync(Wait);
        Assert.Equal(0, inflight.Running);
    }

    [Fact]
    public async Task AVisibleViewJoiningAQueuedPrefetchMovesTheSharedDecodeAheadOfOtherPrefetches()
    {
        ThumbnailDecodeGate gate = new(1);
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task busy = gate.RunAsync(ThumbnailDecodePriority.Image, async () => { entered.SetResult(); await hold.Task; return 0; }, CancellationToken.None);
        await entered.Task.WaitAsync(Wait);

        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        List<string> order = new();
        Task<Preview?> Load(string key, ThumbnailDecodePriority priority) => MediaTileThumbnails.KeepGatedAsync(cache, inflight, gate, priority, key,
            _ => { lock (order) order.Add(key); return Task.FromResult<Preview?>(new()); }, CancellationToken.None);

        Task<Preview?> other = Load("other", ThumbnailDecodePriority.Prefetch);
        Task<Preview?> prefetch = Load("shared", ThumbnailDecodePriority.Prefetch);
        Task<Preview?> visible = Load("shared", ThumbnailDecodePriority.Image);
        hold.SetResult();
        await Task.WhenAll(busy, other, prefetch, visible).WaitAsync(Wait);

        Assert.Equal(new[] { "shared", "other" }, order);
        Assert.Same(prefetch.Result, visible.Result);
    }

    [Fact]
    public async Task MemoryAdmissionRunsDecodesTogetherOnlyWhileTheirBuffersFitTheBudget()
    {
        PixelDecodeAdmission admission = new(100);
        IDisposable first = await admission.AcquireAsync(60, CancellationToken.None);
        Task<IDisposable> second = admission.AcquireAsync(60, CancellationToken.None);
        Task<IDisposable> small = admission.AcquireAsync(10, CancellationToken.None);
        Assert.False(second.IsCompleted);
        Assert.False(small.IsCompleted); // arrival order: a small decode does not overtake a waiting large one
        first.Dispose();
        using IDisposable s = await second.WaitAsync(Wait);
        using IDisposable t = await small.WaitAsync(Wait);
        Assert.Equal(70, admission.BytesInUse);
    }

    [Fact]
    public async Task ADecodeLargerThanTheWholeBudgetRunsAloneAndCancellationLeavesTheQueue()
    {
        PixelDecodeAdmission admission = new(100);
        IDisposable huge = await admission.AcquireAsync(1_000, CancellationToken.None);
        Assert.Equal(1_000, admission.BytesInUse);
        using CancellationTokenSource cancel = new();
        Task<IDisposable> blocked = admission.AcquireAsync(50, cancel.Token);
        Task<IDisposable> next = admission.AcquireAsync(20, CancellationToken.None);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked).WaitAsync(Wait);
        Assert.Equal(1, admission.Waiting);
        huge.Dispose();
        huge.Dispose(); // a second dispose returns nothing twice
        using IDisposable granted = await next.WaitAsync(Wait);
        Assert.Equal(20, admission.BytesInUse);
    }

    [Fact]
    public async Task RaisingTheBudgetAdmitsWaitingDecodes()
    {
        PixelDecodeAdmission admission = new(50);
        using IDisposable first = await admission.AcquireAsync(40, CancellationToken.None);
        Task<IDisposable> second = admission.AcquireAsync(40, CancellationToken.None);
        Assert.False(second.IsCompleted);
        admission.BudgetBytes = 100;
        using IDisposable granted = await second.WaitAsync(Wait);
        Assert.Equal(80, admission.BytesInUse);
    }

    [Fact]
    public async Task HardRequestsRejectOversizeAndQueuedDowngradesWithoutFreeingActiveMemory()
    {
        PixelDecodeAdmission admission = new(100);
        Assert.Null(await admission.AcquireWithinBudgetAsync(101, CancellationToken.None));
        using var first = await admission.AcquireWithinBudgetAsync(80, CancellationToken.None);
        Assert.NotNull(first);
        Task<IDisposable?> second = admission.AcquireWithinBudgetAsync(60, CancellationToken.None);
        Assert.False(second.IsCompleted);
        admission.BudgetBytes = 50;
        Assert.Null(await second.WaitAsync(Wait));
        Assert.Equal(80, admission.BytesInUse);
        first.Dispose();
        Assert.Equal(0, admission.BytesInUse);
        Assert.Equal(0, admission.Waiting);
    }

    [Fact]
    public async Task VisibleDecodePassesQueuedSpeculativeWork()
    {
        PixelDecodeAdmission admission = new(100);
        using var first = await admission.AcquireAsync(70, CancellationToken.None);
        Task<IDisposable?> speculative = admission.AcquireWithinBudgetAsync(70, CancellationToken.None);
        Task<IDisposable> shown = admission.AcquireAsync(30, CancellationToken.None, foreground: true);
        using var shownLease = await shown.WaitAsync(Wait);
        Assert.False(speculative.IsCompleted);
        Assert.Equal(100, admission.BytesInUse);
        first.Dispose();
        using var next = await speculative.WaitAsync(Wait);
        Assert.NotNull(next);
        Assert.Equal(100, admission.BytesInUse);
    }

    [Fact]
    public void ClearingAVerificationMemoDiscardsItsBackingStorage()
    {
        VerifiedFileMemo memo = new();
        for (int i = 0; i < 2048; i++) memo.Remember(i.ToString(), default(MeowChan.Persistence.RegularProfileFileIdentity), "sha");
        Assert.Equal(2048, memo.Count);
        Assert.True(memo.BackingCapacityForTests >= 4096);
        memo.Clear();
        Assert.Equal(0, memo.Count);
        Assert.Equal(0, memo.BackingCapacityForTests);
    }

    // ---- P-042: persisted image tiles ----

    private static byte[] Png(int width, int height)
    {
        using SKBitmap bitmap = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.CornflowerBlue);
        using SKImage image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static MediaAssetReference Asset(string sha, long length = 1234) =>
        new("a1", "m", "original", "f.png", "/nowhere/f.png", length, sha, "", "f.png", true);

    [Fact]
    public void ATileIsKeyedByContentLengthAndBoxAndOnlyForTileSizes()
    {
        string sha = new('a', 64);
        string? path = ImageTileDiskCache.PathFor("/tiles", Asset(sha), 160, 120);
        Assert.Equal(Path.Combine("/tiles", sha + "-1234-160x120.png"), path);
        Assert.NotEqual(path, ImageTileDiskCache.PathFor("/tiles", Asset(sha, 1235), 160, 120));
        Assert.NotEqual(path, ImageTileDiskCache.PathFor("/tiles", Asset(sha), 240, 180));
        Assert.Null(ImageTileDiskCache.PathFor("/tiles", Asset("short"), 160, 120));
        Assert.Null(ImageTileDiskCache.PathFor("/tiles", Asset(new string('z', 64)), 160, 120));
        Assert.Null(ImageTileDiskCache.PathFor("/tiles", Asset(sha), ImageTileDiskCache.MaximumTileWidth + 1, 120));
    }

    [Fact]
    public void SavingATileWritesOnlyTheEncodedPngDespiteSpareBufferCapacity()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        using TempDirectory temp = new();
        ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault);
        string path = Path.Combine(temp.Path, "tile.png");
        using MemoryStream source = new(Png(16, 16));
        using Avalonia.Media.Imaging.Bitmap bitmap = new(source);
        using MemoryStream expected = new();
        bitmap.Save(expected);
        Assert.True(expected.Capacity > expected.Length);

        ImageTileDiskCache.TrySave(path, bitmap);

        Assert.Equal(expected.ToArray(), File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(temp.Path, ".tile-*.tmp"));
    }

    [Fact]
    public void TrimmingAtTheTargetStillRemovesStaleTemporaryFiles()
    {
        using TempDirectory temp = new();
        byte[] png = Png(16, 16);
        string tile = Path.Combine(temp.Path, "tile.png");
        string stale = Path.Combine(temp.Path, ".tile-old.tmp");
        string recent = Path.Combine(temp.Path, ".tile-new.tmp");
        File.WriteAllBytes(tile, png);
        File.WriteAllBytes(stale, png);
        File.WriteAllBytes(recent, png);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));

        Assert.Equal(png.LongLength, ImageTileDiskCache.Trim(temp.Path, png.Length, protectedPath: null));
        Assert.True(File.Exists(tile));
        Assert.True(File.Exists(recent));
        Assert.False(File.Exists(stale));
    }

    [Fact]
    public async Task AStoredTileIsReadBackAndADamagedOneIsDeleted()
    {
        using TempDirectory temp = new();
        ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault);
        string path = ImageTileDiskCache.PathFor(temp.Path, Asset(new string('b', 64)), 160, 120)!;
        byte[] png = Png(160, 90);
        ImageTileDiskCache.Publish(path, png);
        Assert.Equal(png, await ImageTileDiskCache.ReadAsync(path, 160, 120, CancellationToken.None));
        Assert.Empty(Directory.EnumerateFiles(temp.Path, ".tile-*.tmp")); // the write was atomic

        // A tile larger than its box (another decoder wrote it, or it was tampered with) is not used.
        ImageTileDiskCache.Publish(path, Png(320, 240));
        Assert.Null(await ImageTileDiskCache.ReadAsync(path, 160, 120, CancellationToken.None));
        Assert.False(File.Exists(path));

        // Truncated: deleted, so the next view decodes the original again.
        ImageTileDiskCache.Publish(path, png);
        await File.WriteAllBytesAsync(path, png.AsSpan(0, png.Length / 2).ToArray());
        Assert.Null(await ImageTileDiskCache.ReadAsync(path, 160, 120, CancellationToken.None));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task ReadingAnOldTileRefreshesItsTimestampWithoutTouchingItAgainImmediately()
    {
        using TempDirectory temp = new();
        ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault);
        string path = ImageTileDiskCache.PathFor(temp.Path, Asset(new string('e', 64)), 160, 120)!;
        byte[] png = Png(16, 16);
        ImageTileDiskCache.Publish(path, png);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
        DateTime old = File.GetLastWriteTimeUtc(path);

        Assert.Equal(png, await ImageTileDiskCache.ReadAsync(path, 160, 120, CancellationToken.None));
        DateTime refreshed = File.GetLastWriteTimeUtc(path);
        Assert.True(refreshed > old.AddDays(1));
        Assert.Equal(png, await ImageTileDiskCache.ReadAsync(path, 160, 120, CancellationToken.None));
        Assert.Equal(refreshed, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void PublishingIntoAFullCacheKeepsTheNewTile()
    {
        using TempDirectory temp = new();
        string old = Path.Combine(temp.Path, "old.png");
        string published = Path.Combine(temp.Path, "new.png");
        byte[] png = Png(16, 16);
        ImageTileDiskCache.Configure(1);
        try
        {
            using (FileStream file = File.Create(old)) file.SetLength(ImageTileDiskCache.BudgetBytes);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddMinutes(1)); // the published tile sorts first
            ImageTileDiskCache.Publish(published, png);
            Assert.False(File.Exists(old));
            Assert.Equal(png, File.ReadAllBytes(published));
        }
        finally { ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault); }
    }

    [Fact]
    public void TheDiskBudgetEvictsTheLeastRecentlyUsedTilesButNeverTheOneJustSaved()
    {
        using TempDirectory temp = new();
        byte[] png = Png(100, 100);
        string[] paths = Enumerable.Range(0, 4).Select(index =>
            ImageTileDiskCache.PathFor(temp.Path, Asset(new string((char)('a' + index), 64)), 160, 120)!).ToArray();
        ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault);
        for (int index = 0; index < paths.Length; index++)
        {
            ImageTileDiskCache.Publish(paths[index], png);
            File.SetLastWriteTimeUtc(paths[index], DateTime.UtcNow.AddMinutes(index - 10));
        }
        long remaining = ImageTileDiskCache.Trim(temp.Path, png.Length * 2L, protectedPath: paths[0]);
        Assert.Equal(png.Length * 2L, remaining);
        Assert.True(File.Exists(paths[0])); // protected although oldest
        Assert.False(File.Exists(paths[1]));
        Assert.False(File.Exists(paths[2]));
        Assert.True(File.Exists(paths[3]));
    }

    [Fact]
    public async Task ABudgetOfZeroTurnsTheCacheOffAndRemovesItsTiles()
    {
        using TempDirectory temp = new();
        ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault);
        string path = ImageTileDiskCache.PathFor(temp.Path, Asset(new string('c', 64)), 160, 120)!;
        ImageTileDiskCache.Publish(path, Png(16, 16));
        try
        {
            ImageTileDiskCache.Configure(0);
            Assert.Null(await ImageTileDiskCache.ReadAsync(path, 160, 120, CancellationToken.None));
            ImageTileDiskCache.ClearIfDisabled(temp.Path);
            Assert.False(File.Exists(path));
            ImageTileDiskCache.Publish(path, Png(16, 16));
            Assert.False(File.Exists(path)); // nothing is written while off
        }
        finally { ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault); }
    }

    [Fact]
    public async Task TileDiskCacheReadCountsBytesInTransferMeter()
    {
        using TempDirectory temp = new();
        ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault);
        string path = ImageTileDiskCache.PathFor(temp.Path, Asset(new string('d', 64)), 160, 120)!;
        byte[] png = Png(64, 48);
        ImageTileDiskCache.Publish(path, png);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        byte[]? read = await ImageTileDiskCache.ReadAsync(path, 160, 120, CancellationToken.None);
        Assert.Equal(png, read);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= png.Length);
    }

    // ---- P-064: warm poster path ----

    [Fact]
    public async Task AWarmPosterIsLeasedAfterTheOriginalCheckWithoutReadingThePosterPng()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        using Preview decodedKept = new();
        Preview kept = cache.Add("poster", decodedKept);
        cache.Release(kept);
        int pngReads = 0, originalChecks = 0, decodes = 0;
        Preview? shown = await MediaTileThumbnails.KeepVerifiedPosterAsync(cache, "poster",
            _ => { pngReads++; return Task.FromResult<byte[]?>(new byte[] { 1 }); },
            (_, _) => { decodes++; return Task.FromResult<Preview?>(new()); }, CancellationToken.None,
            verifiedOriginal: _ => { originalChecks++; return Task.FromResult(true); }, boundInput: true);

        Assert.Same(kept, shown);
        Assert.Equal(1, originalChecks);
        Assert.Equal(0, pngReads);
        Assert.Equal(0, decodes);
        cache.Release(kept);
    }

    [Fact]
    public async Task CancelledPosterKeepsItsInputReservationUntilTheWorkerReturns()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        long baseline = VideoPosterCache.PreviewInputs.BytesInUse;
        TaskCompletionSource readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource gone = new();
        int decoded = 0;
        Task<Preview?> pending = MediaTileThumbnails.KeepVerifiedPosterAsync(cache, "poster",
            _ => { readStarted.TrySetResult(); return late.Task; },
            (_, _) => { decoded++; return Task.FromResult<Preview?>(new()); }, gone.Token, boundInput: true, prioritizeInput: true);
        try
        {
            await readStarted.Task.WaitAsync(Wait);
            gone.Cancel();
            Assert.Equal(baseline + VideoPosterCache.MaximumPngBytes, VideoPosterCache.PreviewInputs.BytesInUse);
            late.SetResult([1, 2]);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Wait));
            Assert.Equal(baseline, VideoPosterCache.PreviewInputs.BytesInUse);
            Assert.Equal(0, cache.Count);
            Assert.Equal(0, decoded);
        }
        finally { late.TrySetResult(null); }
    }

    [Fact]
    public async Task AWarmPosterWhoseOriginalNoLongerVerifiesIsNotShown()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        using Preview decodedKept = new();
        Preview kept = cache.Add("poster", decodedKept);
        cache.Release(kept);
        int pngReads = 0;
        Preview? shown = await MediaTileThumbnails.KeepVerifiedPosterAsync(cache, "poster",
            _ => { pngReads++; return Task.FromResult<byte[]?>(new byte[] { 1 }); },
            (_, _) => Task.FromResult<Preview?>(new()), CancellationToken.None,
            verifiedOriginal: _ => Task.FromResult(false));
        Assert.Null(shown);
        Assert.Equal(0, pngReads);
        Assert.Equal(0, cache.LeasesOf(kept));
    }

    [Fact]
    public async Task AColdPosterStillGoesThroughTheVerifiedPosterPng()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        int pngReads = 0, originalChecks = 0;
        Preview? shown = await MediaTileThumbnails.KeepVerifiedPosterAsync(cache, "poster",
            _ => { pngReads++; return Task.FromResult<byte[]?>(new byte[] { 1 }); },
            (_, _) => Task.FromResult<Preview?>(new()), CancellationToken.None,
            verifiedOriginal: _ => { originalChecks++; return Task.FromResult(true); });
        Assert.NotNull(shown);
        Assert.Equal(1, pngReads); // the poster path verifies the original itself
        Assert.Equal(0, originalChecks);
        cache.Release(shown!);
    }

    [Fact]
    public async Task TheWarmCheckRefusesWhatThePosterPathWouldRefuse()
    {
        using TempDirectory temp = new();
        MediaAssetSnapshot empty = await MediaAssetReader.OpenAsync(temp.Path);
        MediaAssetReference foreign = Asset(new string('d', 64)) with { OriginalFileName = "clip.webm", Path = Path.Combine(temp.Path, "clip.webm") };
        Assert.False(await VideoPosterCache.VerifyOriginalForWarmHitAsync(empty, foreign, new VerifiedFileMemo(), CancellationToken.None));
    }

    // ---- P-065: unused pixel buffers ----

    [Fact]
    public void ReleasingUnusedPreviewsKeepsEveryLeasedOneValid()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        using Preview decodedShown = new();
        Preview shown = cache.Add("shown", decodedShown);
        using Preview decodedIdle = new();
        Preview idle = cache.Add("idle", decodedIdle);
        cache.Release(idle);

        Assert.Equal(1, cache.ReleaseUnused());
        Assert.Equal(1, idle.Disposals);
        Assert.Equal(0, shown.Disposals);
        Assert.Same(shown, cache.TryAcquire("shown")); // still kept: a leased preview stays in the set
        Assert.Equal(2, cache.OpenLeases);
        cache.Release(shown); cache.Release(shown);
        Assert.Equal(0, cache.OpenLeases);
    }

    [Fact]
    public void ASetWithoutLeasesIsReleasedAfterTheDelayAndALeaseRestartsTheWait()
    {
        long now = 0;
        PixelBufferRelease release = new(() => now);
        release.Configure(30);
        MediaThumbnailCache<Preview> cache = Cache();
        using IDisposable registration = release.Register(() => cache.OpenLeases, cache.ReleaseUnused);
        using Preview decodedA = new();
        Preview a = cache.Add("a", decodedA);
        cache.Release(a);

        Assert.Equal(0, release.Check()); // idle from now on
        now = 29_000;
        Assert.Equal(0, release.Check());
        Preview again = cache.TryAcquire("a")!; // used again: the wait starts over once it is given back
        Assert.Equal(0, release.Check());
        cache.Release(again);
        now = 40_000;
        Assert.Equal(0, release.Check());
        now = 70_000;
        Assert.Equal(1, release.Check());
        Assert.Equal(1, a.Disposals);
    }

    [Fact]
    public void AHiddenWindowReleasesUnleasedPreviewsOfSetsThatStillHaveLeases()
    {
        long now = 0;
        PixelBufferRelease release = new(() => now);
        release.Configure(30);
        MediaThumbnailCache<Preview> cache = Cache();
        using IDisposable registration = release.Register(() => cache.OpenLeases, cache.ReleaseUnused);
        using Preview decodedHeld = new();
        Preview held = cache.Add("held", decodedHeld);
        using Preview decodedSpare = new();
        Preview spare = cache.Add("spare", decodedSpare);
        cache.Release(spare);

        release.SetWindowHidden(true);
        now = 10_000;
        Assert.Equal(0, release.Check());
        now = 31_000;
        Assert.Equal(1, release.Check());
        Assert.Equal(1, spare.Disposals);
        Assert.Equal(0, held.Disposals);
        release.SetWindowHidden(false);
        using Preview decodedLate = new();
        Preview late = cache.Add("late", decodedLate);
        cache.Release(late);
        now = 100_000;
        Assert.Equal(0, release.Check()); // shown again and the set is in use: nothing goes
        cache.Release(held);
    }

    [Fact]
    public void ADelayOfZeroReleasesWhenTheWindowIsHidden()
    {
        PixelBufferRelease release = new(() => 0);
        release.Configure(0);
        MediaThumbnailCache<Preview> cache = Cache();
        using IDisposable registration = release.Register(() => cache.OpenLeases, cache.ReleaseUnused);
        using Preview decodedHeld = new();
        Preview held = cache.Add("held", decodedHeld);
        using Preview decodedSpare = new();
        Preview spare = cache.Add("spare", decodedSpare);
        cache.Release(spare);
        release.SetWindowHidden(true);
        Assert.Equal(1, spare.Disposals);
        Assert.Equal(0, held.Disposals);
        cache.Release(held);
    }

    [Fact]
    public void GalleryImagesAreReleasedTheSameWay()
    {
        GalleryImageCache<Preview> cache = new(_ => new Avalonia.PixelSize(10, 10), 1024 * 1024);
        GalleryImageInfo info = new(10, 10, "Png", false);
        using Preview decodedShown = new();
        Preview shown = cache.Add("shown", decodedShown, info);
        using Preview decodedIdle = new();
        Preview idle = cache.Add("idle", decodedIdle, info);
        cache.Release(idle);
        Assert.Equal(1, cache.ReleaseUnused());
        Assert.Equal(1, idle.Disposals);
        Assert.Equal(1, cache.OpenLeases);
        cache.Release(shown);
        Assert.Equal(0, shown.Disposals); // kept until the next release or budget trim
    }

    // ---- P-086: one engine and one private copy per scrub session ----

    private static async Task<VerifiedVideoFile> CopyAsync(byte[] bytes)
    {
        using MemoryStream source = new(bytes);
        return await VerifiedVideoFile.CreateAsync(source, ".webm", CancellationToken.None);
    }

    [Fact]
    public async Task TheSessionCopyIsMadeOnceAndReusedWhileItIsUnchanged()
    {
        VideoDecodeContext context = new();
        Assert.True(context.TryEnter());
        Assert.Null(context.TryGetFile());
        VerifiedVideoFile copy = await CopyAsync(new byte[] { 1, 2, 3 });
        string path = copy.Path;
        Assert.True(context.TryAdopt(copy));
        Assert.Equal(path, context.TryGetFile());
        VerifiedVideoFile second = await CopyAsync(new byte[] { 1, 2, 3 });
        Assert.False(context.TryAdopt(second)); // one copy per session; the caller keeps and deletes its own
        second.Dispose();
        context.Exit();

        await context.DisposeAsync().AsTask().WaitAsync(Wait);
        Assert.False(File.Exists(path)); // deleted with the session
        Assert.False(context.HasEngine); // no decode asked for one
    }

    [Fact]
    public async Task AChangedSessionCopyIsNotReused()
    {
        VideoDecodeContext context = new();
        VerifiedVideoFile copy = await CopyAsync(new byte[] { 1, 2, 3 });
        string path = copy.Path;
        Assert.True(context.TryAdopt(copy));
        await File.WriteAllBytesAsync(path, new byte[] { 9, 9, 9, 9 });
        Assert.Null(context.TryGetFile());
        await context.DisposeAsync().AsTask().WaitAsync(Wait);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SessionResourcesOutliveTheSessionUntilTheLastDecodeReturned()
    {
        VideoDecodeContext context = new();
        Assert.True(context.TryEnter()); // a native decode that outlived its timeout
        VerifiedVideoFile copy = await CopyAsync(new byte[] { 1, 2, 3 });
        string path = copy.Path;
        Assert.True(context.TryAdopt(copy));

        Task released = context.DisposeAsync().AsTask();
        Assert.False(context.TryEnter()); // a later decode uses resources of its own
        await Task.Delay(50);
        Assert.False(released.IsCompleted);
        Assert.True(File.Exists(path));

        context.Exit();
        await released.WaitAsync(Wait);
        Assert.False(File.Exists(path));
        Assert.Equal(0, context.Active);
    }

    // ---- P-087: animations reuse their buffers and frame plans ----

    private static Task<byte[]> ApngFixtureAsync(string name)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            string file = Path.Combine(directory.FullName, "tests", "Fixtures", "apng-playback", name);
            if (File.Exists(file)) return File.ReadAllBytesAsync(file);
        }
        throw new FileNotFoundException("APNG playback fixture was not found.", name);
    }

    private static string FrameHash(SKBitmap bitmap) => Convert.ToHexString(SHA256.HashData(bitmap.GetPixelSpan()));

    [Theory]
    [InlineData("finite.png")]
    [InlineData("separate-default.apng")]
    public async Task AnApngPlansEachFrameOnceAndRendersEveryLoopPixelIdentically(string name)
    {
        byte[] bytes = await ApngFixtureAsync(name);
        using ApngAnimation animation = ApngAnimation.Parse(bytes, CancellationToken.None)!;
        using SKBitmap canvas = new(new SKImageInfo(animation.Width, animation.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        List<string> first = new();
        for (int index = 0; index < animation.Count; index++)
        {
            animation.Render(index, canvas, CancellationToken.None);
            first.Add(FrameHash(canvas));
        }
        Assert.Equal(animation.Count, animation.PlannedFrames);

        // Second loop (restart from frame 0) and a backwards seek: same plans, same pixels as a fresh animation.
        using ApngAnimation fresh = ApngAnimation.Parse(bytes, CancellationToken.None)!;
        using SKBitmap reference = new(canvas.Info);
        foreach (int index in new[] { 0, 1, 2, 3, 4, 2, 0, 4 }.Where(index => index < animation.Count))
        {
            animation.Render(index, canvas, CancellationToken.None);
            fresh.Reset();
            for (int step = 0; step <= index; step++) fresh.Render(step, reference, CancellationToken.None);
            Assert.Equal(FrameHash(reference), FrameHash(canvas));
            Assert.Equal(first[index], FrameHash(canvas));
        }
        Assert.Equal(animation.Count, animation.PlannedFrames);
    }

    [Fact]
    public async Task AnAnimationPlayerReusesItsFrameBufferAndReleasesItOnClose()
    {
        using TempDirectory temp = new();
        byte[] bytes = await ApngFixtureAsync("finite.png");
        string path = Path.Combine(temp.Path, "finite.png");
        await File.WriteAllBytesAsync(path, bytes);
        MediaAssetReference asset = new("finite.png", "finite.png", "original", "finite.png", path, bytes.Length,
            Convert.ToHexStringLower(SHA256.HashData(bytes)), "", "finite.png", true);
        MediaAssetSnapshot snapshot = new(temp.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
        GalleryEntry entry = new(new(new("fixture", "b", "apng"), temp.Path, "finite.png"), snapshot, asset, null, null, false, false);
        GifFrameDecoder decoder = (await GifFrameDecoder.OpenApngAsync(entry, CancellationToken.None))!;

        byte[] firstBuffer;
        using (GifDecodedFrame first = await decoder.DecodeAsync(0, CancellationToken.None)) firstBuffer = first.Pixels;
        Assert.True(decoder.HasSpareBuffer);
        using (GifDecodedFrame second = await decoder.DecodeAsync(1, CancellationToken.None))
        {
            Assert.Same(firstBuffer, second.Pixels); // no new rent and no clear for the next frame
            Assert.False(decoder.HasSpareBuffer);
        }
        await decoder.DisposeAsync();
        Assert.False(decoder.HasSpareBuffer);
    }

    [Fact]
    public async Task DisposingADecodedFrameAfterDecoderDisposalNeverRetainsASpareBuffer()
    {
        using TempDirectory temp = new();
        byte[] bytes = await ApngFixtureAsync("finite.png");
        string path = Path.Combine(temp.Path, "finite.png");
        await File.WriteAllBytesAsync(path, bytes);
        MediaAssetReference asset = new("finite.png", "finite.png", "original", "finite.png", path, bytes.Length,
            Convert.ToHexStringLower(SHA256.HashData(bytes)), "", "finite.png", true);
        MediaAssetSnapshot snapshot = new(temp.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
        GalleryEntry entry = new(new(new("fixture", "b", "apng"), temp.Path, "finite.png"), snapshot, asset, null, null, false, false);
        await using GifFrameDecoder decoder = (await GifFrameDecoder.OpenApngAsync(entry, CancellationToken.None))!;

        using (GifDecodedFrame held = await decoder.DecodeAsync(0, CancellationToken.None))
        {
            await decoder.DisposeAsync();
        }
        Assert.False(decoder.HasSpareBuffer);

        string source = File.ReadAllText(ThemePaletteTests.Root("Desktop/GifFrameDecoder.cs")).Replace("\r\n", "\n");
        Assert.Contains("if (!_closed && _spare == null)\n            {\n                _spare = pixels;", source);
    }

    // ---- P-088: comparison panes decode at their physical size ----

    [Fact]
    public void AComparisonPaneIsFirstDecodedAtItsPhysicalSize()
    {
        Assert.Equal(new Avalonia.Size(900, 750), MediaComparisonDecode.Initial(new Avalonia.Size(600, 500), 1.5));
        Assert.Equal(new Avalonia.Size(600, 500), MediaComparisonDecode.Initial(new Avalonia.Size(600, 500), double.NaN));
        // Before layout the former fixed bound is kept.
        Assert.Equal(new Avalonia.Size(4096, 4096), MediaComparisonDecode.Initial(default, 2));
    }

    [Fact]
    public void ZoomingInAsksForASharperDecodeOnlyWhileTheDecodeIsBelowBothTheDrawnAndTheSourceSize()
    {
        MediaComparisonPane pane = new(new Avalonia.Size(600, 400), new Avalonia.Size(6000, 4000));
        Avalonia.PixelSize atFit = new(900, 600); // decoded at the pane's physical size, scaling 1.5
        Avalonia.Size fit = MediaComparisonDecode.Needed(pane, 1, 1.5);
        Assert.Equal(new Avalonia.Size(900, 600), fit);
        Assert.False(MediaComparisonDecode.NeedsSharper(atFit, pane.Image, fit));

        Avalonia.Size zoomed = MediaComparisonDecode.Needed(pane, 4, 1.5);
        Assert.True(MediaComparisonDecode.NeedsSharper(atFit, pane.Image, zoomed));
        // A source-sized decode cannot get sharper, whatever the zoom (1:1 and beyond).
        Assert.False(MediaComparisonDecode.NeedsSharper(new Avalonia.PixelSize(6000, 4000), pane.Image,
            MediaComparisonDecode.Needed(pane, MediaComparisonView.MaximumZoom, 2)));
        // Fractional DPI rounding is not a reason to decode again.
        Assert.False(MediaComparisonDecode.NeedsSharper(new Avalonia.PixelSize(899, 599), pane.Image, fit));

        // A >16 MP image already decoded at the Fit pixel budget cannot get sharper from another Fit decode (no pan/zoom re-decode loop).
        Avalonia.Size highZoom = MediaComparisonDecode.Needed(pane, MediaComparisonView.MaximumZoom, 2);
        Avalonia.PixelSize capped = MediaComparisonDecode.Target(pane.Image, highZoom);
        Assert.True((long)capped.Width * capped.Height <= GalleryFitTarget.MaximumPixels);
        Assert.True(capped.Width < pane.Image.Width && capped.Height < pane.Image.Height);
        Assert.False(MediaComparisonDecode.NeedsSharper(capped, pane.Image, highZoom));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime end = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            await Task.Delay(10);
        }
    }
}
