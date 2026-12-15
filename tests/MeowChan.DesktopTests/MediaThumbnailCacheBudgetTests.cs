using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class MediaThumbnailCacheBudgetTests
{
    private sealed class Preview(long bytes) : IDisposable
    {
        internal long Bytes { get; } = bytes;
        internal bool Disposed;
        public void Dispose() => Disposed = true;
    }

    private static MediaThumbnailCache<Preview> Cache(int capacity, long budget) =>
        new(preview => preview.Bytes, capacity, budget);

    private static Preview Add(MediaThumbnailCache<Preview> cache, string key, long bytes)
    {
        Preview? incoming = null;
        try
        {
            incoming = new Preview(bytes);
            Preview result = cache.Add(key, incoming);
            incoming = null; // The cache owns the incoming preview after Add returns.
            return result;
        }
        finally { incoming?.Dispose(); }
    }

    [Theory]
    [InlineData(240, 180, 172_800L)]
    [InlineData(480, 360, 691_200L)]
    [InlineData(1040, 720, 2_995_200L)]
    public void DecodedPixelDimensionsAreTheDeterministicByteCost(int width, int height, long expected)
    {
        Assert.Equal(expected, MediaTileThumbnails.BitmapBytes(width, height));
    }

    [Fact]
    public void LiveBudgetChargesEvictedLeasesAndIdleReleaseKeepsForeignPixelsValid()
    {
        MediaThumbnailCache<Preview> cache = new(preview => preview.Bytes, capacity: 1, budgetBytes: 10, boundLiveBytes: true);
        using Preview foreign = new(6);
        using Preview current = new(4);
        Assert.Same(foreign, cache.Keep("foreign", foreign));
        Assert.Same(current, cache.Keep("current", current));
        Assert.Equal((1, 10L, 0L, 6L, 2), cache.Usage);
        using Preview refused = new(1);
        Assert.Null(cache.Keep("refused", refused));
        Assert.True(refused.Disposed);
        Assert.False(foreign.Disposed);
        Assert.Same(current, cache.TryAcquire("current"));
        Assert.Equal((1, 10L, 0L, 6L, 3), cache.Usage);
        cache.Release(current);
        cache.Release(current);
        Assert.Equal((1, 6L, 4L, 6L, 1), cache.Usage);

        long now = 0;
        PixelBufferRelease release = new(() => now, work => work(), _ => false);
        release.Configure(30);
        using IDisposable registration = release.Register(() => cache.OpenLeases, cache.ReleaseUnused);
        release.SetWindowHidden(true);
        now = 29_999;
        Assert.Equal(0, release.Check());
        now = 30_000;
        Assert.Equal(1, release.Check());
        Assert.Equal((0, 6L, 0L, 6L, 1), cache.Usage);
        Assert.True(current.Disposed);
        Assert.False(foreign.Disposed);
        cache.Release(foreign);
        Assert.True(foreign.Disposed);
        Assert.Equal((0, 0L, 0L, 0L, 0), cache.Usage);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(384)]
    [InlineData(8192)]
    public void TileAndByteSettingsLimitTheCacheIndependently(int tiles)
    {
        Assert.Equal(Config.ThumbnailCacheTilesDefault, MediaThumbnailCache.DefaultCapacity);
        Assert.Equal(64L * 1048576L, MediaThumbnailCache.DefaultBudgetBytes);
        Assert.Equal(8L * 1048576L, MediaThumbnailCache.ByteBudget(0));
        Assert.Equal(256L * 1048576L, MediaThumbnailCache.ByteBudget(int.MaxValue));

        long bytes = MediaThumbnailCache.ByteBudget(8);
        var cache = Cache(tiles, bytes);
        Preview first = Add(cache, "a", bytes);
        cache.Release(first);
        Preview second = Add(cache, "b", bytes);
        Assert.Equal(tiles, cache.Capacity);
        Assert.Equal(bytes, cache.BudgetBytes);
        Assert.Equal(1, cache.Count);
        Assert.True(first.Disposed);
        Assert.Equal((bytes, 0L), cache.PixelBytes);
        cache.Release(second);
        Assert.Equal((0L, bytes), cache.PixelBytes);
        Assert.Equal(1, cache.ReleaseUnused());
        Assert.True(second.Disposed);
        Assert.Equal((0L, 0L), cache.PixelBytes);
    }

    [Fact]
    public void SameBytesAtTwoDecodeSizesShareTheByteBudgetButKeepSeparateKeys()
    {
        MediaThumbnailCache<Preview> cache = Cache(4, 10);
        Preview normal = Add(cache, "sha:length@reader240x180", 4);
        cache.Release(normal);
        Preview wide = Add(cache, "sha:length@reader480x360", 6);
        cache.Release(wide);

        Assert.Equal(2, cache.Count);
        Assert.Equal(10, cache.Bytes);
        Assert.Same(normal, cache.TryAcquire("sha:length@reader240x180"));
        Assert.Same(wide, cache.TryAcquire("sha:length@reader480x360"));
        cache.Release(normal); cache.Release(wide);
    }

    [Fact]
    public void MixedSizesUseOneBudgetAndAnOversizedLargeDecodeIsNotRetained()
    {
        long budget = MediaTileThumbnails.BitmapBytes(240, 180) + MediaTileThumbnails.BitmapBytes(480, 360);
        MediaThumbnailCache<Preview> cache = Cache(8, budget);
        Preview normal = Add(cache, "normal", MediaTileThumbnails.BitmapBytes(240, 180));
        cache.Release(normal);
        Preview wide = Add(cache, "wide", MediaTileThumbnails.BitmapBytes(480, 360));
        cache.Release(wide);
        Assert.Equal(MediaTileThumbnails.BitmapBytes(240, 180) + MediaTileThumbnails.BitmapBytes(480, 360), cache.Bytes);

        Preview large = Add(cache, "large-reader", MediaTileThumbnails.BitmapBytes(1040, 720));
        Assert.Equal(2, cache.Count);
        Assert.Null(cache.TryAcquire("large-reader"));
        Assert.False(large.Disposed); // it is caller-owned until its lease is released
        cache.Release(large);
        Assert.True(large.Disposed);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void LoweringTheBudgetEvictsImmediatelyInLruOrderButNeverDisposesActiveLeases()
    {
        MediaThumbnailCache<Preview> cache = Cache(4, 8);
        Preview oldest = Add(cache, "oldest", 4);
        cache.Release(oldest);
        Preview active = Add(cache, "active", 4);
        Preview activeLease = Assert.IsType<Preview>(cache.TryAcquire("active"));

        cache.BudgetBytes = 4;
        Assert.Equal(1, cache.Count);
        Assert.Equal(4, cache.Bytes);
        Assert.True(oldest.Disposed);
        Assert.False(active.Disposed);

        cache.BudgetBytes = 0;
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Bytes);
        Assert.Equal((4L, 0L), cache.PixelBytes);
        Assert.False(active.Disposed);
        cache.Release(activeLease);
        Assert.False(active.Disposed);
        cache.Release(active);
        Assert.True(active.Disposed);
        Assert.Equal((0L, 0L), cache.PixelBytes);
    }

    [Fact]
    public void CountDowngradeAndByteDowngradeBothDisposeOnlyUnleasedLruEntries()
    {
        MediaThumbnailCache<Preview> cache = Cache(3, 12);
        Preview a = Add(cache, "a", 4); cache.Release(a);
        Preview b = Add(cache, "b", 4); cache.Release(b);
        Preview c = Add(cache, "c", 4); cache.Release(c);

        cache.Capacity = 2;
        Assert.Equal(2, cache.Count);
        Assert.True(a.Disposed);
        Assert.False(b.Disposed && c.Disposed);

        cache.BudgetBytes = 4;
        Assert.Equal(1, cache.Count);
        Assert.Equal(4, cache.Bytes);
        Assert.True(b.Disposed);
        Assert.False(c.Disposed);
        cache.BudgetBytes = 0;
        Assert.True(c.Disposed);
    }
}
