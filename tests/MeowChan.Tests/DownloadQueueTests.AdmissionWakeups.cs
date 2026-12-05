using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.Tests;

public sealed partial class DownloadQueueTests
{
    [Fact]
    public async Task AFreedSlotWakesTheSelectedAdmissionWaiterInsteadOfEveryWaiter()
    {
        const int waiting = 24;
        using TempDirectory directory = new TempDirectory();
        using GatedMediaHandler handler = new GatedMediaHandler();
        using StubImageBoard board = new StubImageBoard(handler);
        await using DownloadQueue queue = new DownloadQueue(1, UnthrottledBandwidth, maxPendingDownloads: 1);
        try
        {
            Assert.True(queue.TryEnqueue(CreateItem(board, Thread(board, 1), directory, "1/active.bin", "active")));
            await handler.WaitForStartsAsync(1);
            Assert.True(queue.TryEnqueue(CreateItem(board, Thread(board, 2), directory, "2/pending.bin", "pending")));
            Task<bool>[] producers = Enumerable.Range(3, waiting).Select(id =>
                queue.EnqueueAsync(CreateItem(board, Thread(board, id), directory, $"{id}/media.bin", $"waiting-{id}"))).ToArray();
            await TestWait.UntilAsync(() => queue.GetCapacitySnapshot().WaitingAdmission == waiting);
            long before = queue.AdmissionWakeupsForTests;

            // One worker finishes: the pending job starts and exactly one waiter moves up into pending.
            handler.Release(1);
            await handler.WaitForStartsAsync(1);
            await TestWait.UntilAsync(() => queue.GetCapacitySnapshot() == (1, 1, waiting - 1));
            long woken = queue.AdmissionWakeupsForTests - before;
            Assert.InRange(woken, 1, waiting - 1); // Every pulse used to wake all waiters at once.
            Assert.Equal(1, producers.Count(producer => producer.IsCompleted));

            handler.Release(waiting + 1);
            Assert.All(await Task.WhenAll(producers).WaitAsync(TestWait.Timeout), admitted => Assert.True(admitted));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(waiting + 2, handler.RequestCount);
            Assert.Equal((0, 0, 0), queue.GetCapacitySnapshot());
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }
}
