using System.Net;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class DownloadMemoryTrimProgressTests
{
    private const string ThreadUrl = "https://stub.test/g/thread/601";

    [Fact]
    public async Task MemoryTrimProgressTracksActiveAndFinishedDownloadsAcrossSuccessFailureAndPause()
    {
        using TempDirectory directory = new();
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource pausedStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resumedStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseResumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int pausedAttempts = 0;

        using StubImageBoard board = new(async (request, ct) =>
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/ok.bin", StringComparison.Ordinal))
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.WaitAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) };
            }
            if (path.EndsWith("/bad.bin", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            if (path.EndsWith("/pause.bin", StringComparison.Ordinal))
            {
                int attempt = Interlocked.Increment(ref pausedAttempts);
                if (attempt == 1)
                {
                    pausedStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                resumedStarted.TrySetResult();
                await releaseResumed.Task.WaitAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([5, 6, 7, 8]) };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([9]) };
        });

        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(1, 10 * 1024 * 1024);
        queue.UpdateMinimumFreeSpaceBytes(0);
        try
        {
            Assert.Equal((0, 0L), queue.GetMemoryTrimProgress());

            DownloadItem ok = new(new Uri("https://stub.test/ok.bin"), Path.Combine(directory.Path, "ok.bin"), board, thread, "ok");
            Assert.True(await queue.EnqueueAsync(ok));
            await firstStarted.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal((1, 0L), queue.GetMemoryTrimProgress());

            releaseFirst.TrySetResult();
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal((0, 1L), queue.GetMemoryTrimProgress());

            // A failing transfer must still decrement Active and advance Finished so tray trim is never stuck active.
            DownloadItem bad = new(new Uri("https://stub.test/bad.bin"), Path.Combine(directory.Path, "bad.bin"), board, thread, "bad");
            Assert.True(await queue.EnqueueAsync(bad));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal((0, 2L), queue.GetMemoryTrimProgress());

            // Pausing drains Active back to 0; resuming runs the interrupted transfer and completes cleanly.
            DownloadItem pause = new(new Uri("https://stub.test/pause.bin"), Path.Combine(directory.Path, "pause.bin"), board, thread, "pause");
            Assert.True(await queue.EnqueueAsync(pause));
            await pausedStarted.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal((1, 2L), queue.GetMemoryTrimProgress());

            await queue.SetPausedAsync(true);
            Assert.Equal(0, queue.GetMemoryTrimProgress().Active);
            long finishedAfterPause = queue.GetMemoryTrimProgress().Finished;

            await queue.SetPausedAsync(false);
            await resumedStarted.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal((1, finishedAfterPause), queue.GetMemoryTrimProgress());
            releaseResumed.TrySetResult();
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal((0, finishedAfterPause + 1), queue.GetMemoryTrimProgress());
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseResumed.TrySetResult();
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task CompletedMediaVerificationDoesNotCountAsDownloadWorkInMemoryTrimProgress()
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        MemoryWorkStateStore store = new();
        using StubImageBoard board = new((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) }));
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        WorkResource owner = store.CommitIntent(new()
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        queue.CheckInactiveMediaOnlyOnChange = false;
        try
        {
            DownloadItem item = new(new Uri("https://stub.test/m1.bin"), Path.Combine(directory.Path, "m1.bin"), board, thread, "m1");
            Assert.True(await queue.EnqueueObservedMediaAsync(item, CancellationToken.None));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal((0, 1L), queue.GetMemoryTrimProgress());

            // Expire any platform receipt so the reobservation runs the completed-media verification lane.
            clock.Advance(TimeSpan.FromHours(DownloadQueue.CompletedMediaVerificationDefaultHours));
            TaskCompletionSource verificationAdmitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.BeforeScheduledAdmission = admitted =>
            {
                if (admitted.MediaIdentifier == "m1") verificationAdmitted.TrySetResult();
                return Task.CompletedTask;
            };

            Assert.False(await queue.EnqueueObservedMediaAsync(item, CancellationToken.None));
            await verificationAdmitted.Task.WaitAsync(TestWait.Timeout);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

            Assert.Equal((0, 1L), queue.GetMemoryTrimProgress());
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }
}
