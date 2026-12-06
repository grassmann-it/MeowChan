using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Storage;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;

namespace MeowChan.DesktopTests;

public sealed class MediaDiskReadMeteringTests
{
    [Fact]
    public async Task ReaderPreviewHeaderProbeAndOrientationFilterCountAndThrottleDiskReads()
    {
        using TempDirectory temp = new();
        byte[] landscapeBytes = EncodePng(40, 20);
        byte[] portraitBytes = EncodePng(20, 40);
        string landscapePath = Path.Combine(temp.Path, "landscape.png");
        string portraitPath = Path.Combine(temp.Path, "portrait.png");
        await File.WriteAllBytesAsync(landscapePath, landscapeBytes);
        await File.WriteAllBytesAsync(portraitPath, portraitBytes);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeProbe = Volatile.Read(ref local.DiskRead);
        double? aspect = ReaderPreviewHeaderProbe.TryReadAspect(landscapePath, landscapeBytes.Length);
        Assert.NotNull(aspect);
        Assert.Equal(2.0, aspect!.Value, precision: 3);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeProbe > 0);

        string landscapeSha = Convert.ToHexStringLower(SHA256.HashData(landscapeBytes));
        string portraitSha = Convert.ToHexStringLower(SHA256.HashData(portraitBytes));
        DateTimeOffset day = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        MediaLibraryEntry first = new(new ResourceId("s", "b", "1"), "T1", 1, day, day, "1", 1, null, 0, "rev1",
            temp.Path, "a1", landscapeSha, landscapeBytes.Length, "m1", "original", "landscape.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        MediaLibraryEntry second = new(new ResourceId("s", "b", "2"), "T2", 1, day, day, "1", 1, null, 0, "rev2",
            temp.Path, "a2", portraitSha, portraitBytes.Length, "m2", "original", "portrait.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);

        CountingClock clock = new();
        BandwidthLimiter limiter = new(1, clock);
        IntegrityReadMeter.Scope? capturedScope = null;
        int opened = 0;
        ImageShapeMemo memo = new();
        MediaOrientationFilter filter = new("landscape", memo, (entry, _, _) =>
        {
            string path = entry == first ? landscapePath : portraitPath;
            long len = entry == first ? landscapeBytes.Length : portraitBytes.Length;
            string sha = entry == first ? landscapeSha : portraitSha;
            return Task.FromResult<MediaOrientationSource?>(new MediaOrientationSource(path, len, sha, _ =>
            {
                Interlocked.Increment(ref opened);
                return Task.FromResult<Stream>(File.OpenRead(path));
            }));
        }, parallelism: 1, measureBackgroundReads: () =>
        {
            IntegrityReadMeter.Scope created = IntegrityReadMeter.Measure(limiter);
            capturedScope = created;
            return created;
        });

        using CancellationTokenSource cancel = new(TimeSpan.FromSeconds(10));
        long beforeFilter = Volatile.Read(ref local.DiskRead);
        Task prefetch = Task.Run(() => filter.Prefetch([first, second], cancel.Token));

        await clock.WaitForTimerCountAsync(1, cancel.Token);
        Assert.Equal(1, Volatile.Read(ref opened));
        Assert.NotNull(capturedScope);
        long afterFirst = capturedScope!.Bytes;
        Assert.True(afterFirst > 0);

        clock.Advance(TimeSpan.FromSeconds(afterFirst + 1));
        await clock.WaitForTimerCountAsync(2, cancel.Token);
        Assert.Equal(2, Volatile.Read(ref opened));
        long afterSecond = capturedScope.Bytes;
        Assert.True(afterSecond > afterFirst);

        clock.Advance(TimeSpan.FromSeconds(afterSecond + 1));
        await prefetch.WaitAsync(cancel.Token);

        Assert.True(filter.Matches(first, cancel.Token));
        Assert.False(filter.Matches(second, cancel.Token));
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeFilter >= afterSecond);
    }

    [Fact]
    public async Task BooruBatchMd5HashCountsAndThrottlesDiskReads()
    {
        using TempDirectory temp = new();
        const int chunk = 64 * 1024;
        byte[] payload = new byte[2 * chunk + chunk / 2];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 29 + 7);
        string path = Path.Combine(temp.Path, "original.bin");
        await File.WriteAllBytesAsync(path, payload);

        CountingClock clock = new();
        BandwidthLimiter limiter = new(chunk, clock);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        using CancellationTokenSource cancel = new(TimeSpan.FromSeconds(10));
        using IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter);
        await using FileStream file = File.OpenRead(path);

        Task<byte[]> hashing = MediaPage.HashBatchMd5Async(file, cancel.Token);

        await clock.WaitForTimerCountAsync(1, cancel.Token);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= chunk);
        Assert.False(hashing.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(1));
        await clock.WaitForTimerCountAsync(2, cancel.Token);
        clock.Advance(TimeSpan.FromSeconds(1));
        await clock.WaitForTimerCountAsync(3, cancel.Token);
        clock.Advance(TimeSpan.FromSeconds(1));

        byte[] digest = await hashing.WaitAsync(cancel.Token);
        Assert.Equal(MD5.HashData(payload), digest);
        Assert.Equal(payload.Length, scope.Bytes);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length);
    }

    private static byte[] EncodePng(int width, int height)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(new SKColor(40, 120, 200, 255));
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class CountingClock : TimeProvider
    {
        private readonly FakeTimeProvider _inner = new();
        private readonly object _gate = new();
        private int _timers;
        private TaskCompletionSource? _nextTimer;

        public override long TimestampFrequency => _inner.TimestampFrequency;
        public override long GetTimestamp() => _inner.GetTimestamp();
        public void Advance(TimeSpan delta) => _inner.Advance(delta);

        public Task WaitForTimerCountAsync(int expected, CancellationToken token)
        {
            TaskCompletionSource waiter;
            lock (_gate)
            {
                if (_timers >= expected) return Task.CompletedTask;
                waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _nextTimer = waiter;
            }
            return WaitLoopAsync(expected, waiter, token);
        }

        private async Task WaitLoopAsync(int expected, TaskCompletionSource waiter, CancellationToken token)
        {
            while (Volatile.Read(ref _timers) < expected)
            {
                await waiter.Task.WaitAsync(token);
                lock (_gate)
                {
                    if (_timers >= expected) return;
                    waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _nextTimer = waiter;
                }
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = _inner.CreateTimer(callback, state, dueTime, period);
            TaskCompletionSource? signal;
            lock (_gate)
            {
                _timers++;
                signal = _nextTimer;
                _nextTimer = null;
            }
            signal?.TrySetResult();
            return timer;
        }
    }
}
