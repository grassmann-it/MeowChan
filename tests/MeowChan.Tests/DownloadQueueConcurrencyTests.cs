using System.Diagnostics;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.Tests;

public sealed partial class DownloadQueueTests
{
    [Fact]
    public async Task TrayProgressDoesNotWaitForTheQueueStateLock()
    {
        using TempDirectory directory = new();
        using GatedMediaHandler handler = new();
        using StubImageBoard board = new(handler);
        await using DownloadQueue queue = new(1, UnthrottledBandwidth);
        Assert.True(queue.TryEnqueue(CreateItem(board, Thread(board, 1), directory, "media.bin", "media")));
        await handler.WaitForStartsAsync(1);

        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object stateLock = typeof(DownloadQueue).GetField("_stateLock", flags)!.GetValue(queue)!;
        TaskCompletionSource locked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim unlock = new();
        Task holder = Task.Run(() =>
        {
            lock (stateLock)
            {
                locked.SetResult();
                unlock.Wait(TestWait.Timeout);
            }
        });
        try
        {
            await locked.Task.WaitAsync(TestWait.Timeout);
            var progress = await Task.Run(queue.GetMemoryTrimProgress).WaitAsync(TestWait.Timeout);
            Assert.False(holder.IsCompleted);
            Assert.Equal((1, 0L), progress);
        }
        finally
        {
            unlock.Set();
            await holder.WaitAsync(TestWait.Timeout);
        }
        handler.Release(1);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal((0, 1L), queue.GetMemoryTrimProgress());
    }

    [Fact]
    public async Task SourceLimitDrainsExistingReservationsAndLeavesGlobalSlotsForOtherSources()
    {
        using TempDirectory directory = new();
        using GatedMediaHandler first = new();
        using GatedMediaHandler second = new();
        using StubImageBoard firstBoard = new(first, "first");
        using StubImageBoard secondBoard = new(second, "second");
        await using DownloadQueue queue = new(3, 10 * 1024 * 1024);
        queue.UpdateConcurrencyLimits(3, 3, 2);
        IThread firstThread = Thread(firstBoard, 1);
        IThread secondThread = Thread(secondBoard, 1);
        try
        {
            for (int id = 0; id < 3; id++)
                Assert.True(await queue.EnqueueAsync(CreateItem(firstBoard, firstThread, directory, $"first/{id}.bin", $"first-{id}")));
            await first.WaitForStartsAsync(2);
            Assert.Equal((2, 1, 0), queue.GetCapacitySnapshot());

            queue.UpdateConcurrencyLimits(3, 3, 1);
            Assert.True(await queue.EnqueueAsync(CreateItem(secondBoard, secondThread, directory, "second/0.bin", "second-0")));
            await second.WaitForStartsAsync(1);
            Assert.Equal((3, 1, 0), queue.GetCapacitySnapshot());
            Assert.Equal(0, first.CancellationCount);
            Assert.Equal(2, first.ActiveRequests);

            second.Release(1);
            first.Release(1);
            await first.WaitForReturnAsync();
            await TestWait.UntilAsync(() => queue.GetCapacitySnapshot().Active == 1);
            Assert.Equal(2, first.RequestCount);

            first.Release(1);
            await first.WaitForStartsAsync(1);
            first.Release(1);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(3, first.RequestCount);
            Assert.Equal(1, second.RequestCount);
            Assert.Equal((0, 0, 0), queue.GetCapacitySnapshot());
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CappedSourceLeavesAdmissionAndSuccessorSpaceForAnotherProvider(bool asyncAdmission)
    {
        using TempDirectory directory = new();
        using GatedMediaHandler first = new();
        using GatedMediaHandler second = new();
        using StubImageBoard firstBoard = new(first, "first");
        using StubImageBoard secondBoard = new(second, "second");
        await using DownloadQueue queue = new(3, UnthrottledBandwidth, maxPendingDownloads: 4);
        queue.UpdateConcurrencyLimits(3, 3, 1);
        IThread firstThread = Thread(firstBoard, 1);
        IThread secondThread = Thread(secondBoard, 2);
        DownloadItem First(int i) => CreateItem(firstBoard, firstThread, directory, $"first/{i}.bin", $"first-{i}");
        try
        {
            Assert.True(queue.TryEnqueue(First(0)));
            await first.WaitForStartsAsync(1);
            Assert.True(queue.TryEnqueue(First(1)));
            Assert.True(queue.TryEnqueue(First(2)));
            Assert.False(queue.TryEnqueue(First(3)));
            Task<bool> waiting = queue.EnqueueAsync(First(3));
            await TestWait.UntilAsync(() => AdmissionTargetsReady(queue, 1));
            Assert.Equal((1, 2, 1), queue.GetCapacitySnapshot());

            DownloadItem other = CreateItem(secondBoard, secondThread, directory, "second/media.bin", "other");
            Assert.True(asyncAdmission ? await queue.EnqueueAsync(other).WaitAsync(TestWait.Timeout) : queue.TryEnqueue(other));
            await second.WaitForStartsAsync(1);
            DownloadItem successor = CreateItem(secondBoard, secondThread, directory, "second/media.bin", "other",
                new Uri("https://stub.test/media/revised.bin"));
            Assert.True(queue.TryEnqueue(successor));
            Assert.Equal((2, 3, 1), queue.GetCapacitySnapshot());
            Assert.False(waiting.IsCompleted);

            first.Release(4);
            second.Release(2);
            Assert.True(await waiting.WaitAsync(TestWait.Timeout));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(4, first.RequestCount);
            Assert.Equal(2, second.RequestCount);
            Assert.Equal((0, 0, 0), queue.GetCapacitySnapshot());
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(int.MaxValue)]
    public async Task ExtremePreferenceBoundsLiveResponseBodiesAndCopyBuffers(int configured)
    {
        using TempDirectory directory = new();
        using BodyGateHandler handler = new();
        using StubImageBoard board = new(handler);
        await using DownloadQueue queue = new(configured, 10 * 1024 * 1024);
        try
        {
            IThread[] threads = Enumerable.Range(1, 25).Select(id => Thread(board, id)).ToArray();
            for (int id = 0; id < 50; id++)
                Assert.True(await queue.EnqueueAsync(CreateItem(board, threads[id % 25], directory,
                    $"{id}.bin", $"body-{id}")));
            for (int count = 0; count < DownloadQueue.ProtectiveParallelDownloadsCeiling; count++)
                await handler.Starts.Reader.ReadAsync().AsTask().WaitAsync(TestWait.Timeout);
            Assert.Equal(32, handler.LiveBodies);
            Assert.Equal(32, queue.GetConcurrencySnapshot().Active);
            Console.WriteLine($"C10203 body-held configured={configured} liveResponses={handler.LiveBodies} " +
                $"managedHeap={GC.GetTotalMemory(false)} copyBufferBytesUpperBound={32 * 64 * 1024}");
            handler.Release.TrySetResult();
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(0, handler.LiveBodies);
            Assert.Equal(50 * Payload.Length, queue.ReceivedMediaBytes);
        }
        finally
        {
            handler.Release.TrySetResult();
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    private sealed class BodyGateHandler : HttpMessageHandler
    {
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly System.Threading.Channels.Channel<bool> Starts = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        internal int LiveBodies;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref LiveBodies);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StreamContent(new Body(this)) });
        }

        private sealed class Body(BodyGateHandler owner) : Stream
        {
            private bool _read;
            private int _disposed;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_read) return 0;
                _read = true;
                owner.Starts.Writer.TryWrite(true);
                await owner.Release.Task.WaitAsync(cancellationToken);
                Payload.AsMemory().CopyTo(buffer);
                return Payload.Length;
            }
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
            protected override void Dispose(bool disposing)
            {
                if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0) Interlocked.Decrement(ref owner.LiveBodies);
                base.Dispose(disposing);
            }
            public override void Flush() => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(32)]
    [InlineData(1000)]
    [InlineData(int.MaxValue)]
    public async Task TwentyFiveThreadsUseBoundedEffectiveCapacityWithoutChangingPreference(int configured)
    {
        using TempDirectory directory = new();
        using GatedMediaHandler handler = new();
        using StubImageBoard board = new(handler);
        await using DownloadQueue queue = new(configured, 10 * 1024 * 1024);
        int effective = Math.Min(configured, DownloadQueue.ProtectiveParallelDownloadsCeiling);
        long allocatedBefore = GC.GetTotalAllocatedBytes();
        Stopwatch elapsed = Stopwatch.StartNew();
        try
        {
            IThread[] threads = Enumerable.Range(1, 25).Select(id => Thread(board, id)).ToArray();
            // 250 jobs fits the unchanged 256 pending fence even at the smallest limit.
            foreach (int media in Enumerable.Range(0, 10))
                foreach (int thread in Enumerable.Range(0, 25))
                    Assert.True(await queue.EnqueueAsync(CreateItem(board, threads[thread], directory,
                        $"{thread}/{media}.bin", $"{thread}-{media}")));
            await handler.WaitForStartsAsync(effective);
            Assert.Equal(effective, handler.ActiveRequests);
            Assert.Equal((configured, effective, effective, configured - effective), queue.GetConcurrencySnapshot());
            Assert.Equal(configured, queue.MaxParallelDownloads);
            Assert.InRange(queue.GetCapacitySnapshot().Pending, 0, 256);
            long heldHeap = GC.GetTotalMemory(false);
            // Test scheduler progress, not whether this machine can durably publish all
            // 250 files within one TestWait.Timeout (especially on Windows CI). Keep
            // each wave held until every available slot has reached HTTP, then grant
            // exactly that wave's responses. No permits can leak into the next wave.
            // The first wave's start notifications were consumed above.
            int remaining = 250;
            while (remaining > 0)
            {
                int wave = Math.Min(effective, remaining);
                if (remaining != 250)
                    await handler.WaitForStartsAsync(wave);
                // A short final wave may overlap returning responses from the
                // preceding wave; full waves must occupy every effective slot.
                Assert.InRange(handler.ActiveRequests, wave, effective);
                Assert.Equal(configured, queue.MaxParallelDownloads);
                Assert.Equal(effective, queue.GetConcurrencySnapshot().Effective);
                Assert.InRange(handler.MaximumActiveRequests, 1, effective);
                handler.Release(wave);
                remaining -= wave;
            }
            // Only a capacity-bounded tail of publication/retirement remains, bounded
            // by the unchanged timeout; a stalled scheduler cannot pass silently.
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(250, handler.RequestCount);
            Assert.InRange(handler.MaximumActiveRequests, 1, effective);
            Assert.Equal(250 * Payload.Length, queue.ReceivedMediaBytes);
            string[] files = Directory.GetFiles(directory.Path, "*.bin", SearchOption.AllDirectories);
            Assert.Equal(250, files.Length);
            foreach (string file in files) Assert.Equal(Payload, await File.ReadAllBytesAsync(file));
            Console.WriteLine($"C10203 configured={configured} effective={effective} threads=25 jobs=250 " +
                $"peakHttp={handler.MaximumActiveRequests} heldManagedHeap={heldHeap} " +
                $"allocatedDelta={GC.GetTotalAllocatedBytes() - allocatedBefore} elapsedMs={elapsed.ElapsedMilliseconds}");
            queue.UpdateMaxParallelDownloads(int.MaxValue);
            Assert.Equal(int.MaxValue, queue.MaxParallelDownloads);
            Assert.Equal(DownloadQueue.ProtectiveParallelDownloadsCeiling, queue.GetConcurrencySnapshot().Effective);
            queue.UpdateMaxParallelDownloads(5);
            Assert.Equal((5, 5, 0, 0), queue.GetConcurrencySnapshot());
            Assert.Throws<ArgumentOutOfRangeException>(() => queue.UpdateMaxParallelDownloads(0));
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }
}
