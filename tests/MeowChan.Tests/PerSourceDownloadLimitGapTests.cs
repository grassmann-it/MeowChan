using System.Net;
using System.Threading.Channels;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.Tests;

public sealed class PerSourceDownloadLimitGapTests
{
    private static readonly byte[] Payload = [10, 20, 30, 40];

    [Fact]
    public async Task PerSourceValidationRejectsOutOfRangeValuesAndTwoArgOverloadPreservesPerSourceCap()
    {
        using TempDirectory directory = new();

        SessionOptions validDefault = new() { DownloadPath = directory.Path };
        Assert.Equal(DownloadQueue.MaximumParallelDownloadsSafetyLimit, validDefault.ParallelDownloadsPerSource);
        validDefault.Validate();
        new SessionOptions { DownloadPath = directory.Path, ParallelDownloadsPerSource = 1 }.Validate();
        new SessionOptions { DownloadPath = directory.Path, ParallelDownloadsPerSource = DownloadQueue.MaximumParallelDownloadsSafetyLimit }.Validate();
        Assert.Throws<ArgumentOutOfRangeException>(() => new SessionOptions { DownloadPath = directory.Path, ParallelDownloadsPerSource = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SessionOptions { DownloadPath = directory.Path, ParallelDownloadsPerSource = -1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SessionOptions { DownloadPath = directory.Path, ParallelDownloadsPerSource = DownloadQueue.MaximumParallelDownloadsSafetyLimit + 1 }.Validate());

        using GatedHandler alphaHandler = new();
        using GatedHandler betaHandler = new();
        using StubImageBoard alpha = new(alphaHandler, "alpha");
        using StubImageBoard beta = new(betaHandler, "beta");
        await using DownloadQueue queue = new(2, 10 * 1024 * 1024);
        queue.UpdateConcurrencyLimits(2, 2, 1);

        Assert.Throws<ArgumentOutOfRangeException>(() => queue.UpdateConcurrencyLimits(4, 4, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.UpdateConcurrencyLimits(4, 4, -5));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.UpdateConcurrencyLimits(4, 4, DownloadQueue.MaximumParallelDownloadsSafetyLimit + 1));
        Assert.Equal((2, 2, 0, 0), queue.GetConcurrencySnapshot());

        // Raising global concurrency with the 2-argument overload must retain the existing per-source cap (1).
        queue.UpdateConcurrencyLimits(4, 4);
        Assert.Equal((4, 4, 0, 0), queue.GetConcurrencySnapshot());

        IThread alphaThread = new ProbeThread(alpha.Board, new Uri("https://stub.test/g/thread/1"));
        IThread betaThread = new ProbeThread(beta.Board, new Uri("https://stub.test/g/thread/2"));
        try
        {
            Assert.True(await queue.EnqueueAsync(CreateItem(alpha, alphaThread, directory.Path, "a0")));
            Assert.True(await queue.EnqueueAsync(CreateItem(alpha, alphaThread, directory.Path, "a1")));
            await alphaHandler.WaitForStartsAsync(1);
            Assert.Equal((1, 1, 0), queue.GetCapacitySnapshot());

            Assert.True(await queue.EnqueueAsync(CreateItem(beta, betaThread, directory.Path, "b0")));
            await betaHandler.WaitForStartsAsync(1);
            Assert.Equal((2, 1, 0), queue.GetCapacitySnapshot());
            Assert.Equal(1, alphaHandler.ActiveRequests);
            Assert.Equal(1, betaHandler.ActiveRequests);

            betaHandler.Release(1);
            alphaHandler.Release(1);
            await alphaHandler.WaitForStartsAsync(1);
            alphaHandler.Release(1);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(1, alphaHandler.MaximumActive);
            Assert.Equal(2, alphaHandler.TotalRequests);
            Assert.Equal(1, betaHandler.TotalRequests);
        }
        finally
        {
            alphaHandler.Release(8);
            betaHandler.Release(8);
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task RaisingPerSourceLimitImmediatelyDispatchesParkedPendingJobsOfSameSource()
    {
        using TempDirectory directory = new();
        using GatedHandler handler = new();
        using StubImageBoard board = new(handler, "alpha");
        await using DownloadQueue queue = new(4, 10 * 1024 * 1024);
        queue.UpdateConcurrencyLimits(4, 4, 1);
        IThread thread = new ProbeThread(board.Board, new Uri("https://stub.test/g/thread/10"));
        try
        {
            for (int i = 0; i < 3; i++)
                Assert.True(await queue.EnqueueAsync(CreateItem(board, thread, directory.Path, $"m{i}")));
            await handler.WaitForStartsAsync(1);
            Assert.Equal((1, 2, 0), queue.GetCapacitySnapshot());

            // Raising perSource from 1 to 3 while m0 is still active dispatches m1 and m2 immediately.
            queue.UpdateConcurrencyLimits(4, 4, 3);
            await handler.WaitForStartsAsync(2);
            Assert.Equal((3, 0, 0), queue.GetCapacitySnapshot());
            Assert.Equal(3, handler.ActiveRequests);

            handler.Release(3);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(3, handler.TotalRequests);
            Assert.Equal(3, handler.MaximumActive);
        }
        finally
        {
            handler.Release(8);
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task MultipleBoardsAndThreadsOfSameProviderShareOnePerSourceCapWhileAnotherProviderRuns()
    {
        using TempDirectory directory = new();
        using GatedHandler alphaHandler = new();
        using GatedHandler betaHandler = new();
        using StubImageBoard alpha = new(alphaHandler, "alpha");
        using StubImageBoard beta = new(betaHandler, "beta");
        NamedBoard alphaV = new(alpha, "v");
        IThread alphaBoardG = new ProbeThread(alpha.Board, new Uri("https://stub.test/g/thread/1"));
        IThread alphaBoardV = new ProbeThread(alphaV, new Uri("https://stub.test/v/thread/2"));
        IThread betaThread = new ProbeThread(beta.Board, new Uri("https://stub.test/g/thread/3"));

        await using DownloadQueue queue = new(4, 10 * 1024 * 1024);
        queue.UpdateConcurrencyLimits(4, 4, 2);
        try
        {
            Assert.True(await queue.EnqueueAsync(CreateItem(alpha, alphaBoardG, directory.Path, "g0")));
            Assert.True(await queue.EnqueueAsync(CreateItem(alpha, alphaBoardG, directory.Path, "g1")));
            Assert.True(await queue.EnqueueAsync(CreateItem(alpha, alphaBoardV, directory.Path, "v0")));
            Assert.True(await queue.EnqueueAsync(CreateItem(alpha, alphaBoardV, directory.Path, "v1")));
            await alphaHandler.WaitForStartsAsync(2);
            Assert.Equal((2, 2, 0), queue.GetCapacitySnapshot());

            // Second provider still obtains the remaining 2 global slots immediately.
            Assert.True(await queue.EnqueueAsync(CreateItem(beta, betaThread, directory.Path, "b0")));
            Assert.True(await queue.EnqueueAsync(CreateItem(beta, betaThread, directory.Path, "b1")));
            await betaHandler.WaitForStartsAsync(2);
            Assert.Equal((4, 2, 0), queue.GetCapacitySnapshot());
            Assert.Equal(2, alphaHandler.MaximumActive);
            Assert.Equal(2, betaHandler.MaximumActive);

            betaHandler.Release(2);
            alphaHandler.Release(2);
            await alphaHandler.WaitForStartsAsync(2);
            alphaHandler.Release(2);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(2, alphaHandler.MaximumActive);
            Assert.Equal(4, alphaHandler.TotalRequests);
            Assert.Equal(2, betaHandler.TotalRequests);
        }
        finally
        {
            alphaHandler.Release(8);
            betaHandler.Release(8);
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task PauseResumeAndHttpFailureReleasePerSourceSlotCleanlyWithoutOverbooking()
    {
        using TempDirectory directory = new();
        using GatedHandler handler = new(failSegment: "/fail-0.bin");
        using StubImageBoard board = new(handler, "alpha");
        IThread thread = new ProbeThread(board.Board, new Uri("https://stub.test/g/thread/20"));
        await using DownloadQueue queue = new(3, 10 * 1024 * 1024);
        queue.UpdateConcurrencyLimits(3, 3, 1);
        try
        {
            DownloadItem failItem = CreateItem(board, thread, directory.Path, "fail-0");
            DownloadItem okItem = CreateItem(board, thread, directory.Path, "ok-1");
            Assert.True(await queue.EnqueueAsync(failItem));
            Assert.True(await queue.EnqueueAsync(okItem));
            await handler.WaitForStartsAsync(1);
            Assert.Equal((1, 1, 0), queue.GetCapacitySnapshot());

            // Pause cancels the active request and releases the per-source reservation; resume must still cap at 1.
            await queue.SetPausedAsync(true);
            Assert.Equal(0, queue.GetCapacitySnapshot().Active);
            await queue.SetPausedAsync(false);
            await handler.WaitForStartsAsync(1);
            Assert.Equal(1, queue.GetCapacitySnapshot().Active);
            Assert.Equal(1, handler.MaximumActive);

            // Releasing fail-0 returns HTTP 500, which must decrement _activeDownloadsBySource so ok-1 starts at once.
            handler.Release(1);
            await handler.WaitForStartsAsync(1);
            Assert.Equal(1, handler.MaximumActive);
            handler.Release(1);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

            Assert.Equal(1, handler.MaximumActive);
            Assert.True(File.Exists(okItem.DestinationPath));
            Assert.Equal(Payload, await File.ReadAllBytesAsync(okItem.DestinationPath));
        }
        finally
        {
            handler.Release(8);
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task GlobalEffectiveCeilingStillGovernsWhenPerSourceExceedsGlobalLimit()
    {
        using TempDirectory directory = new();
        using GatedHandler handler = new();
        using StubImageBoard board = new(handler, "alpha");
        IThread thread = new ProbeThread(board.Board, new Uri("https://stub.test/g/thread/30"));
        await using DownloadQueue queue = new(2, 10 * 1024 * 1024);
        queue.UpdateConcurrencyLimits(2, 2, 8);
        try
        {
            for (int i = 0; i < 4; i++)
                Assert.True(await queue.EnqueueAsync(CreateItem(board, thread, directory.Path, $"g{i}")));
            await handler.WaitForStartsAsync(2);
            Assert.Equal((2, 2, 0), queue.GetCapacitySnapshot());

            handler.Release(2);
            await handler.WaitForStartsAsync(2);
            handler.Release(2);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(2, handler.MaximumActive);
            Assert.Equal(4, handler.TotalRequests);
        }
        finally
        {
            handler.Release(8);
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    private static DownloadItem CreateItem(StubImageBoard board, IThread thread, string root, string id)
    {
        string path = Path.Combine(root, board.Name, id + ".bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new DownloadItem(new Uri($"https://stub.test/{board.Name}/{id}.bin"), path, board, thread, id);
    }

    private sealed class NamedBoard(IImageBoard imageBoard, string code) : ProbeBoard(imageBoard)
    {
        public override string BoardCode => code;
    }

    private sealed class GatedHandler(string? failSegment = null) : HttpMessageHandler
    {
        private readonly Channel<bool> _starts = Channel.CreateUnbounded<bool>();
        private readonly SemaphoreSlim _permits = new(0);
        private int _active;
        private int _maximumActive;
        private int _totalRequests;

        public int ActiveRequests => Volatile.Read(ref _active);
        public int MaximumActive => Volatile.Read(ref _maximumActive);
        public int TotalRequests => Volatile.Read(ref _totalRequests);

        public void Release(int count) => _permits.Release(count);

        public async Task WaitForStartsAsync(int count)
        {
            for (int i = 0; i < count; i++)
                await _starts.Reader.ReadAsync().AsTask().WaitAsync(TestWait.Timeout);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _totalRequests);
            int active = Interlocked.Increment(ref _active);
            int current;
            do { current = _maximumActive; if (current >= active) break; }
            while (Interlocked.CompareExchange(ref _maximumActive, active, current) != current);
            _starts.Writer.TryWrite(true);
            try
            {
                await _permits.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (failSegment != null && request.RequestUri?.AbsolutePath.EndsWith(failSegment, StringComparison.Ordinal) == true)
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) };
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _permits.Dispose();
            base.Dispose(disposing);
        }
    }
}
