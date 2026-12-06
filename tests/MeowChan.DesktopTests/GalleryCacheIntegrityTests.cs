using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class GalleryCacheIntegrityTests
{
    private sealed class Img(int width, int height) : IDisposable
    {
        internal PixelSize Size { get; } = new(width, height);
        internal bool Disposed;
        public void Dispose() => Disposed = true;
    }

    private static readonly GalleryDecodeRequest.Fit Fit = new(100, 100);
    private static readonly GalleryImageInfo Info = new(1000, 1000, "Png", false);
    private const long Budget = 100 * 100 * 4 * 4;

    [Fact]
    public async Task SameLengthRewriteWithRestoredWriteTimeInvalidatesTheCapturedIdentity()
    {
        using TempDirectory temp = new();
        GalleryEntry entry = await EntryAsync(Path.Combine(temp.Path, "one"), "image.png", "original image"u8.ToArray());
        Func<bool> valid = Assert.IsType<Func<bool>>(GalleryImageCache.Validity(entry));
        DateTime writeTime = File.GetLastWriteTimeUtc(entry.Asset.Path);
        await File.WriteAllBytesAsync(entry.Asset.Path, "replaced image"u8.ToArray());
        File.SetLastWriteTimeUtc(entry.Asset.Path, writeTime);

        Assert.Equal(entry.Asset.Length, new FileInfo(entry.Asset.Path).Length);
        Assert.Equal(writeTime, File.GetLastWriteTimeUtc(entry.Asset.Path));
        // Unix ctime changes for an in-place rewrite. Windows can expose the same file identity and stale change time immediately
        // after a same-length rewrite; the gallery cache therefore uses a full hash on Windows for warm hits instead of relying on
        // this identity-only predicate.
        if (!OperatingSystem.IsWindows()) Assert.False(valid());

        // A rename-over has a new regular-file identity too, even when its bytes and timestamps look like the old file.
        await File.WriteAllBytesAsync(entry.Asset.Path, "original image"u8.ToArray());
        File.SetLastWriteTimeUtc(entry.Asset.Path, writeTime);
        Func<bool> renameValid = Assert.IsType<Func<bool>>(GalleryImageCache.Validity(entry));
        string replacement = entry.Asset.Path + ".replacement";
        await File.WriteAllBytesAsync(replacement, "replaced image"u8.ToArray());
        File.SetLastWriteTimeUtc(replacement, writeTime);
        File.Move(replacement, entry.Asset.Path, overwrite: true);

        Assert.False(renameValid());
    }

    [Fact]
    public async Task AWarmBytesHitProvesTheCurrentOccurrenceBeforeSharingAcrossFolders()
    {
        using TempDirectory temp = new();
        byte[] bytes = "same image bytes"u8.ToArray();
        GalleryEntry firstEntry = await EntryAsync(Path.Combine(temp.Path, "first"), "image.png", bytes);
        GalleryEntry secondEntry = await EntryAsync(Path.Combine(temp.Path, "second"), "image.png", bytes);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget);
        int decodes = 0;

        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry entry, GalleryDecodeRequest _, CancellationToken token)
        {
            decodes++;
            await using Stream verified = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, firstEntry, Fit, CancellationToken.None);
        cache.Release(first);
        (Img shared, _) = await GalleryImageCache.DecodeThrough(cache, Decode, secondEntry, Fit, CancellationToken.None);

        Assert.Same(first, shared);
        Assert.Equal(1, decodes);
        cache.Release(shared);
    }

    [Fact]
    public async Task AChangedOtherOccurrenceCannotUseTheWarmBytesHit()
    {
        using TempDirectory temp = new();
        byte[] bytes = "same image bytes"u8.ToArray();
        GalleryEntry firstEntry = await EntryAsync(Path.Combine(temp.Path, "first"), "image.png", bytes);
        GalleryEntry secondEntry = await EntryAsync(Path.Combine(temp.Path, "second"), "image.png", bytes);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget);
        int decodes = 0;

        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry entry, GalleryDecodeRequest _, CancellationToken token)
        {
            decodes++;
            await using Stream verified = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, firstEntry, Fit, CancellationToken.None);
        cache.Release(first);
        DateTime writeTime = File.GetLastWriteTimeUtc(secondEntry.Asset.Path);
        await File.WriteAllBytesAsync(secondEntry.Asset.Path, "changed image!!!"u8.ToArray());
        File.SetLastWriteTimeUtc(secondEntry.Asset.Path, writeTime);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GalleryImageCache.DecodeThrough(cache, Decode, secondEntry, Fit, CancellationToken.None));
        Assert.Equal(2, decodes);
        Assert.Equal(1, cache.Count); // The valid first occurrence remains available; the failed second one took no lease.
        Assert.False(first.Disposed);
        (Img stillShared, _) = await GalleryImageCache.DecodeThrough(cache, Decode, firstEntry, Fit, CancellationToken.None);
        Assert.Same(first, stillShared);
        Assert.Equal(2, decodes);
        cache.Release(stillShared);
    }

    [Fact]
    public async Task MissingOrSymlinkedOccurrenceNeverBecomesAWarmHit()
    {
        using TempDirectory temp = new();
        byte[] bytes = "same image bytes"u8.ToArray();
        GalleryEntry firstEntry = await EntryAsync(Path.Combine(temp.Path, "first"), "image.png", bytes);
        GalleryEntry secondEntry = await EntryAsync(Path.Combine(temp.Path, "second"), "image.png", bytes);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget);
        int decodes = 0;

        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry entry, GalleryDecodeRequest _, CancellationToken token)
        {
            decodes++;
            await using Stream verified = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, firstEntry, Fit, CancellationToken.None);
        cache.Release(first);
        File.Delete(secondEntry.Asset.Path);
        Assert.Null(GalleryImageCache.Validity(secondEntry));
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            GalleryImageCache.DecodeThrough(cache, Decode, secondEntry, Fit, CancellationToken.None));
        Assert.Equal(2, decodes);

        // A final symlink is rejected by the regular-file identity before the cache can even attempt a warm hit.
        if (OperatingSystem.IsWindows()) return;
        File.CreateSymbolicLink(secondEntry.Asset.Path, firstEntry.Asset.Path);
        Assert.Null(GalleryImageCache.Validity(secondEntry));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GalleryImageCache.DecodeThrough(cache, Decode, secondEntry, Fit, CancellationToken.None));
        Assert.Equal(3, decodes);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = "The test returns the acquired lease to the cache and clears the owning cache.")]
    public async Task CancelledWarmVerificationAcquiresNoLease()
    {
        using TempDirectory temp = new();
        byte[] bytes = "same image bytes"u8.ToArray();
        GalleryEntry firstEntry = await EntryAsync(Path.Combine(temp.Path, "first"), "image.png", bytes);
        GalleryEntry secondEntry = await EntryAsync(Path.Combine(temp.Path, "second"), "image.png", bytes);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget);
        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry entry, GalleryDecodeRequest _, CancellationToken token)
        {
            await using Stream verified = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, firstEntry, Fit, CancellationToken.None);
        cache.Release(first);
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await AssertCanceledAsync(GalleryImageCache.DecodeThrough(cache, Decode, secondEntry, Fit, canceled.Token));

        Assert.True(cache.TryAcquire(GalleryImageCache.KeyOf(firstEntry)!, Fit, out Img? stillThere, out _));
        Assert.Same(first, stillThere);
        cache.Release(stillThere);
        cache.Clear();
    }

    [Fact]
    public async Task PreloaderTouchProvesAnOtherFolderBeforeKeepingItsWarmImage()
    {
        using TempDirectory temp = new();
        byte[] bytes = "same image bytes"u8.ToArray();
        GalleryEntry firstEntry = await EntryAsync(Path.Combine(temp.Path, "first"), "image.png", bytes);
        GalleryEntry secondEntry = await EntryAsync(Path.Combine(temp.Path, "second"), "image.png", bytes);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget);
        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry entry, GalleryDecodeRequest _, CancellationToken token)
        {
            await using Stream verified = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, firstEntry, Fit, CancellationToken.None);
        cache.Release(first);
        int preloaded = 0;
        GalleryPreloader<Img> preloader = new(cache, (_, _, _, _) =>
        {
            preloaded++;
            return Task.FromResult((new Img(100, 100), Info));
        }, TimeSpan.Zero);

        await preloader.Schedule(new[] { firstEntry, secondEntry }, 0, Fit, ahead: 1, behind: 0);

        Assert.Equal(0, preloaded);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public async Task AStaleSharedCacheCandidateDoesNotMakePreloadReadTheReplacementSourceTwice()
    {
        using TempDirectory temp = new();
        byte[] bytes = "identical image bytes"u8.ToArray();
        GalleryEntry stale = await EntryAsync(Path.Combine(temp.Path, "stale"), "image.png", bytes);
        GalleryEntry neighbor = await EntryAsync(Path.Combine(temp.Path, "neighbor"), "image.png", bytes);
        GalleryEntry shown = await EntryAsync(Path.Combine(temp.Path, "shown"), "image.png", "different bytes"u8.ToArray());
        GalleryImageCache<Img> cache = new(image => image.Size, Budget);
        using Img cached = new(100, 100);
        cache.Release(cache.Add(GalleryImageCache.KeyOf(stale)!, cached, Info, GalleryImageCache.Capture(stale)!));
        File.Delete(stale.Asset.Path);

        byte[] observed = new byte[bytes.Length];
        GalleryPreloader<Img> preloader = new(cache, (_, source, _, _) =>
        {
            source.ReadExactly(observed);
            return Task.FromResult((new Img(100, 100), Info));
        }, TimeSpan.Zero);
        IntegrityReadMeter.Scope? reads = null;
        try
        {
            await preloader.Schedule(GalleryPreloadWindow.Capture([shown, neighbor], 0, 1, 0), Fit,
                measureBackgroundReads: () => reads = IntegrityReadMeter.Measure(new BandwidthLimiter(long.MaxValue)));
            Assert.Equal(1, preloader.Decoded);
            Assert.Equal(bytes, observed);
            Assert.True(cached.Disposed);
            Assert.Equal(bytes.Length, Assert.IsType<IntegrityReadMeter.Scope>(reads).Bytes);
        }
        finally { cache.Clear(); }
    }

    [Fact]
    public async Task ARepeatedWarmPreloadCacheHitReadsNoOriginalBytes()
    {
        using TempDirectory temp = new();
        byte[] bytes = new byte[128 * 1024 + 17];
        new Random(42).NextBytes(bytes);
        GalleryEntry shown = await EntryAsync(Path.Combine(temp.Path, "shown"), "image.png", "shown image"u8.ToArray());
        GalleryEntry neighbor = await EntryAsync(Path.Combine(temp.Path, "neighbor"), "image.png", bytes);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget);
        int decodes = 0;
        GalleryPreloader<Img> preloader = new(cache, (_, source, _, _) =>
        {
            decodes++;
            byte[] copy = new byte[bytes.Length];
            source.ReadExactly(copy);
            Assert.Equal(bytes, copy);
            return Task.FromResult((new Img(100, 100), Info));
        }, TimeSpan.Zero);
        GalleryPreloadWindow window = GalleryPreloadWindow.Capture([shown, neighbor], 0, ahead: 1, behind: 0);
        IntegrityReadMeter.Scope? coldReads = null;
        IntegrityReadMeter.Scope? warmReads = null;
        try
        {
            await preloader.Schedule(window, Fit, measureBackgroundReads: () =>
                coldReads = IntegrityReadMeter.Measure(new BandwidthLimiter(long.MaxValue)));
            Assert.Equal(1, decodes);
            Assert.Equal(bytes.Length, Assert.IsType<IntegrityReadMeter.Scope>(coldReads).Bytes);

            await preloader.Schedule(window, Fit, measureBackgroundReads: () =>
                warmReads = IntegrityReadMeter.Measure(new BandwidthLimiter(long.MaxValue)));
            Assert.Equal(1, decodes);
            Assert.Equal(0L, Assert.IsType<IntegrityReadMeter.Scope>(warmReads).Bytes);
            Assert.Equal(1, cache.Count);
        }
        finally { cache.Clear(); }
    }

    [Fact]
    public Task ZeroDelayPreloadWithCompletedWarmVerificationRunsFileChecksOffTheCallerContext() => OnUiContextAsync(async ui =>
    {
        using TempDirectory temp = new();
        GalleryEntry firstEntry = await EntryAsync(Path.Combine(temp.Path, "first"), "image.png", "first image"u8.ToArray());
        GalleryEntry secondEntry = await EntryAsync(Path.Combine(temp.Path, "second"), "image.png", "second image"u8.ToArray());
        IdentityProbe probe = new(ui);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget) { IdentityOf = probe.Read };
        int decodes = 0;

        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry decoded, GalleryDecodeRequest _, CancellationToken token)
        {
            Interlocked.Increment(ref decodes);
            await using Stream verified = await decoded.Manifest.OpenVerifiedReadAsync(decoded.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, firstEntry, Fit, CancellationToken.None);
        cache.Release(first);
        probe.Close();

        GalleryPreloader<Img> preloader = new(cache, (_, _, _, _) =>
        {
            Interlocked.Increment(ref decodes);
            return Task.FromResult((new Img(100, 100), Info));
        }, TimeSpan.Zero);
        Task preload = preloader.Schedule(new[] { firstEntry, secondEntry }, 0, Fit, ahead: 1, behind: 0);

        // The first warm verification is already completed by the memo, so a direct RunAsync call would reach Capture/Touch
        // synchronously here. The closed gate proves that the explicit runner hop happens before any identity read.
        Assert.False(preload.IsCompleted);
        Assert.Equal(0, probe.OnUi);
        probe.Open();
        await preload.WaitAsync(Patience);

        Assert.Equal(0, probe.OnUi);
        Assert.Equal(2, decodes); // initial display plus the cold neighbor; the warm displayed image was reused
    });

    // S02: the viewer's decode queue starts DecodeThrough on the UI thread. Reading an original's identity can stall on a sleeping
    // disk or a network share, so it must never run there, not even for an image that is already in memory.

    [Fact]
    public Task AWarmHitStartedOnTheUiContextReadsTheOriginalOnlyOffItAndOnce() => OnUiContextAsync(async ui =>
    {
        using TempDirectory temp = new();
        GalleryEntry entry = await EntryAsync(Path.Combine(temp.Path, "one"), "image.png", "original image"u8.ToArray());
        IdentityProbe probe = new(ui);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget) { IdentityOf = probe.Read };
        int decodes = 0;
        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry decoded, GalleryDecodeRequest _, CancellationToken token)
        {
            Interlocked.Increment(ref decodes);
            await using Stream verified = await decoded.Manifest.OpenVerifiedReadAsync(decoded.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None);
        cache.Release(first);
        Assert.Equal(2, probe.Calls); // cold: captured before the decode and confirmed after it

        probe.Close();
        Task<(Img Bitmap, GalleryImageInfo Info)> warm = GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None);
        // The call is back on the UI thread while the identity read of the original still waits at the closed gate on the pool.
        Assert.False(warm.IsCompleted);
        probe.Open();
        (Img hit, _) = await warm.WaitAsync(Patience);

        Assert.Same(first, hit);
        Assert.Equal(1, decodes);
        // Unix uses the remembered identity fast path (one fresh capture). Windows deliberately hashes the occurrence and then
        // performs the post-read identity fence, so the probe sees the capture plus that fence.
        Assert.Equal(OperatingSystem.IsWindows() ? 4 : 3, probe.Calls);
        Assert.Equal(0, probe.OnUi);
        cache.Release(hit);
    });

    [Fact]
    public Task AColdDecodeThatCompletesOnTheUiContextConfirmsItsOriginalOffIt() => OnUiContextAsync(async ui =>
    {
        using TempDirectory temp = new();
        GalleryEntry entry = await EntryAsync(Path.Combine(temp.Path, "one"), "image.png", "original image"u8.ToArray());
        IdentityProbe probe = new(ui);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget) { IdentityOf = probe.Read };
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<(Img Bitmap, GalleryImageInfo Info)> decoded = new(); // continuations run on the completing thread
        Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry _, GalleryDecodeRequest __, CancellationToken ___)
        {
            started.TrySetResult();
            return decoded.Task;
        }

        Task<(Img Bitmap, GalleryImageInfo Info)> cold = GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None);
        await started.Task.WaitAsync(Patience);
        Img image = new(100, 100);
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try { decoded.SetResult((image, Info)); } // UI thread without a context: presence is not a safe ownership test
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        (Img shown, _) = await cold.WaitAsync(Patience);

        Assert.Same(image, shown);
        Assert.Equal(2, probe.Calls);
        Assert.Equal(0, probe.OnUi);
        Assert.Equal(1, cache.Count); // the confirmation after the decode passed: kept
        cache.Release(shown);
    });

    [Fact]
    public Task CancellingAWarmHitWhileItsSlotIsCheckedHandsOutNothingAndKeepsNoLease() => OnUiContextAsync(async ui =>
    {
        using TempDirectory temp = new();
        byte[] bytes = "same image bytes"u8.ToArray();
        GalleryEntry firstEntry = await EntryAsync(Path.Combine(temp.Path, "first"), "image.png", bytes);
        GalleryEntry secondEntry = await EntryAsync(Path.Combine(temp.Path, "second"), "image.png", bytes);
        IdentityProbe probe = new(ui);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget) { IdentityOf = probe.Read };
        int decodes = 0;
        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry decoded, GalleryDecodeRequest _, CancellationToken token)
        {
            Interlocked.Increment(ref decodes);
            await using Stream verified = await decoded.Manifest.OpenVerifiedReadAsync(decoded.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, firstEntry, Fit, CancellationToken.None);
        cache.Release(first);
        (Img shared, _) = await GalleryImageCache.DecodeThrough(cache, Decode, secondEntry, Fit, CancellationToken.None);
        Assert.Same(first, shared); // the second folder is proven once and remembered
        cache.Release(shared);

        // The kept image belongs to the first folder, so a hit for the second still checks the first original. The viewer moves on
        // exactly then: the hit is already leased when the request learns about it.
        using CancellationTokenSource moved = new();
        probe.OnRead = path => { if (path == firstEntry.Asset.Path) moved.Cancel(); };
        await AssertCanceledAsync(GalleryImageCache.DecodeThrough(cache, Decode, secondEntry, Fit, moved.Token));
        probe.OnRead = null;

        Assert.Equal(1, decodes);
        Assert.Equal(0, probe.OnUi);
        Assert.False(first.Disposed);
        cache.BudgetBytes = 0; // a leftover lease would keep the pushed-out image alive
        Assert.True(first.Disposed);
    });

    [Fact]
    public Task CancellingAColdDecodeWhileItsOriginalIsConfirmedHandsOutNothingAndKeepsNoLease() => OnUiContextAsync(async ui =>
    {
        using TempDirectory temp = new();
        GalleryEntry entry = await EntryAsync(Path.Combine(temp.Path, "one"), "image.png", "original image"u8.ToArray());
        IdentityProbe probe = new(ui);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget) { IdentityOf = probe.Read };
        Img image = new(100, 100);
        Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry _, GalleryDecodeRequest __, CancellationToken ___) =>
            Task.FromResult((image, Info));

        using CancellationTokenSource moved = new();
        int reads = 0;
        probe.OnRead = _ => { if (Interlocked.Increment(ref reads) == 2) moved.Cancel(); }; // the read after the decode
        await AssertCanceledAsync(GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, moved.Token));

        Assert.Equal(0, probe.OnUi);
        Assert.Equal(1, cache.Count); // the verified decode stays available to the next request
        Assert.False(image.Disposed);
        cache.BudgetBytes = 0;
        Assert.True(image.Disposed); // but the cancelled request holds no lease on it
    });

    [Fact]
    public Task CancellingAColdDecodeAfterItsOriginalBecomesInvalidHandsOutNothing() => OnUiContextAsync(async ui =>
    {
        using TempDirectory temp = new();
        GalleryEntry entry = await EntryAsync(Path.Combine(temp.Path, "one"), "image.png", "original image"u8.ToArray());
        IdentityProbe probe = new(ui);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget) { IdentityOf = probe.Read };
        Img image = new(100, 100);
        Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry _, GalleryDecodeRequest __, CancellationToken ___) =>
            Task.FromResult((image, Info));

        using CancellationTokenSource canceled = new();
        int reads = 0;
        probe.OnRead = path =>
        {
            if (Interlocked.Increment(ref reads) == 2)
            {
                canceled.Cancel();
                File.Delete(path); // make the post-decode identity check reject the occurrence
            }
        };

        await AssertCanceledAsync(GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, canceled.Token));

        Assert.Equal(0, probe.OnUi);
        Assert.Equal(0, cache.Count);
        Assert.True(image.Disposed);
    });

    [Fact]
    public Task AWarmHitStartedOnTheUiContextNeverAnswersARewrittenOrDeletedOriginalWithTheOldImage() => OnUiContextAsync(async ui =>
    {
        using TempDirectory temp = new();
        GalleryEntry entry = await EntryAsync(Path.Combine(temp.Path, "one"), "image.png", "original image"u8.ToArray());
        IdentityProbe probe = new(ui);
        GalleryImageCache<Img> cache = new(image => image.Size, Budget) { IdentityOf = probe.Read };
        int decodes = 0;
        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry decoded, GalleryDecodeRequest _, CancellationToken token)
        {
            Interlocked.Increment(ref decodes);
            await using Stream verified = await decoded.Manifest.OpenVerifiedReadAsync(decoded.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None);
        cache.Release(first);
        (Img warm, _) = await GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None);
        Assert.Same(first, warm);
        cache.Release(warm);

        // Same length, write time restored: the proof fails even if Windows reports unchanged metadata.
        // The decoder (which verifies) runs and refuses; the failed source must already be retired.
        DateTime writeTime = File.GetLastWriteTimeUtc(entry.Asset.Path);
        await File.WriteAllBytesAsync(entry.Asset.Path, "replaced image"u8.ToArray());
        File.SetLastWriteTimeUtc(entry.Asset.Path, writeTime);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None));
        Assert.Equal(2, decodes);

        Assert.Equal(0, cache.Count);
        Assert.True(first.Disposed);

        // Restore the original bytes without relying on a new change time: a failed source proof is irreversible,
        // so even Windows reporting the earlier identity cannot resurrect the retired image.
        await File.WriteAllBytesAsync(entry.Asset.Path, "original image"u8.ToArray());
        File.SetLastWriteTimeUtc(entry.Asset.Path, writeTime);
        (Img fresh, _) = await GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None);
        Assert.NotSame(first, fresh);
        Assert.True(first.Disposed);
        Assert.Equal(3, decodes);
        cache.Release(fresh);

        File.Delete(entry.Asset.Path);
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None));
        Assert.Equal(4, decodes);
        Assert.Equal(0, cache.Count);
        Assert.True(fresh.Disposed); // deletion retires the source immediately, without needing a later touch
        string key = Assert.IsType<string>(GalleryImageCache.KeyOf(entry));
        Assert.Equal(-1, await Task.Run(() => cache.Touch(key, Fit)));
        Assert.True(fresh.Disposed);
        Assert.Equal(0, probe.OnUi);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AFailedSourceProofRetiresTheBitmapEvenWhenMetadataDoesNotChange(bool preload, bool keepLease)
    {
        using TempDirectory temp = new();
        GalleryEntry entry = await EntryAsync(Path.Combine(temp.Path, "one"), "image.png", "original image"u8.ToArray());
        RegularProfileFileIdentity identity = RegularProfileFile.TryGetIdentity(entry.Asset.Path)!.Value;
        // Deterministically model Windows reporting the same metadata after a rapid same-size rewrite.
        GalleryImageCache<Img> cache = new(image => image.Size, Budget) { IdentityOf = _ => identity };
        int decodes = 0;
        async Task<(Img Bitmap, GalleryImageInfo Info)> Decode(GalleryEntry decoded, GalleryDecodeRequest _, CancellationToken token)
        {
            decodes++;
            await using Stream verified = await decoded.Manifest.OpenVerifiedReadAsync(decoded.Asset.AssetId, token);
            return (new Img(100, 100), Info);
        }

        (Img first, _) = await GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None);
        if (!keepLease) cache.Release(first);
        await File.WriteAllBytesAsync(entry.Asset.Path, "replaced image"u8.ToArray());
        // Windows always hashes warm hits. Clear the memo to exercise that full-proof path on Unix too,
        // independently of the real filesystem's change-time resolution and the injected metadata collision.
        cache.VerifiedFiles.Clear();
        if (preload)
        {
            GalleryPreloader<Img> preloader = new(cache, (_, _, _, _) =>
            {
                decodes++;
                return Task.FromResult((new Img(100, 100), Info));
            }, TimeSpan.Zero);
            await preloader.Schedule(new[] { entry }, 0, Fit, ahead: 1, behind: 0);
        }
        else
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None));

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Bytes);
        Assert.Equal(!keepLease, first.Disposed);
        await File.WriteAllBytesAsync(entry.Asset.Path, "original image"u8.ToArray());
        (Img fresh, _) = await GalleryImageCache.DecodeThrough(cache, Decode, entry, Fit, CancellationToken.None);
        Assert.NotSame(first, fresh);
        Assert.Equal(preload ? 2 : 3, decodes);
        if (keepLease) cache.Release(first);
        Assert.True(first.Disposed);
        Assert.False(fresh.Disposed);
        cache.Release(fresh);
    }

    private static async Task AssertCanceledAsync(Task task)
    {
        // Task.Run/await may surface either OperationCanceledException or its TaskCanceledException subclass.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // Identity reads of originals: counts where they run and, while closed, makes the off-UI ones wait at a gate. A read on the UI
    // thread is counted and never waits, so a regression fails the assertions instead of hanging the test.
    private sealed class IdentityProbe(int uiThread)
    {
        private TaskCompletionSource? _gate;
        private int _onUi, _offUi;
        internal Action<string>? OnRead { get; set; }
        internal int OnUi => Volatile.Read(ref _onUi);
        internal int Calls => Volatile.Read(ref _onUi) + Volatile.Read(ref _offUi);
        internal void Close() => Volatile.Write(ref _gate, new(TaskCreationOptions.RunContinuationsAsynchronously));
        internal void Open() => Interlocked.Exchange(ref _gate, null)?.TrySetResult();

        internal RegularProfileFileIdentity? Read(string path)
        {
            if (Environment.CurrentManagedThreadId == uiThread) Interlocked.Increment(ref _onUi);
            else
            {
                Interlocked.Increment(ref _offUi);
                if (Volatile.Read(ref _gate) is { } gate && !gate.Task.Wait(Patience))
                    throw new TimeoutException("The identity gate was never opened.");
            }
            OnRead?.Invoke(path);
            return RegularProfileFile.TryGetIdentity(path);
        }
    }

    // Runs the test on one thread that owns a single-threaded SynchronizationContext, like the UI thread that starts the viewer's
    // decode queue: awaits in the test come back to it, work sent to the thread pool does not. No sleeps: the loop waits for posts.
    private static Task OnUiContextAsync(Func<int, Task> test) => Task.Run(() =>
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        using UiContext ui = new();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            Task running = test(Environment.CurrentManagedThreadId);
            while (!running.IsCompleted) ui.RunOne();
            running.GetAwaiter().GetResult();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    });

    private sealed class UiContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _posted = new();
        public override void Post(SendOrPostCallback callback, object? state) => _posted.Add((callback, state));
        internal void RunOne()
        {
            if (!_posted.TryTake(out var work, Patience)) throw new TimeoutException("The UI context made no progress.");
            work.Callback(work.State);
        }
        public void Dispose() => _posted.Dispose();
    }

    private static async Task<GalleryEntry> EntryAsync(string directory, string name, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        await File.WriteAllBytesAsync(path, bytes);
        string sha = Convert.ToHexString(SHA256.HashData(bytes));
        Dictionary<string, object> entries = new()
        {
            [name] = new
            {
                MediaIdentifier = name, SourceUrl = "https://offline.invalid/never-request/" + name, FileName = name,
                Length = bytes.Length, Sha256 = sha, Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            }
        };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = manifest.GetPage()[0];
        return new GalleryEntry(new GalleryAssetKey(new ResourceId("test", "gallery", directory), directory, asset.AssetId),
            manifest, asset, null, null, false, true);
    }
}
