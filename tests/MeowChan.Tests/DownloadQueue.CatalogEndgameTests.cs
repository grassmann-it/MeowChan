using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed partial class DownloadQueueTests
{
    [Fact]
    public async Task CatalogEndgameSharesTheBurstWithExplicitHighAndRespectsExplicitNormal()
    {
        using TempDirectory folder = new();
        using ProfileLease lease = ProfileLease.Acquire(folder.Path);
        WorkStateStore store = new(folder.Path, lease);
        lease.Admission.CompleteStartup();
        using GatedMediaHandler handler = new();
        using StubImageBoard board = new(handler);
        await using var queue = new DownloadQueue(1, UnthrottledBandwidth) { AdaptiveRecheck = new(10, 60, 900) };
        queue.ConfigureWorkState(store);
        try
        {
            IThread blocker = Thread(board, 111), manualHigh = Thread(board, 112);
            IThread regular = Thread(board, 113), manualNormal = Thread(board, 114), endgame = Thread(board, 115);
            BindPriorityWatch(queue, store, blocker, folder, UserDownloadPriority.Normal);
            BindPriorityWatch(queue, store, manualHigh, folder, UserDownloadPriority.High);
            BindPriorityWatch(queue, store, manualNormal, folder, UserDownloadPriority.Normal);
            foreach (IThread thread in new[] { regular, endgame })
            {
                WorkResource owner = store.CommitIntent(new WorkResource
                {
                    Url = thread.Url, OutputRoot = folder.Path, Generation = 1,
                    Intent = WorkIntent.Watching, IsThread = true
                });
                queue.BindWork(thread, owner); // Normal displayed, with no explicit choice.
            }
            Assert.Equal(UserDownloadPriority.Normal, queue.GetUserPriority(endgame));
            Assert.Equal(UserDownloadPriority.Normal, queue.GetUserPriority(manualNormal));

            Assert.True(await queue.EnqueueAsync(CreateItem(board, blocker, folder, "block.bin", "block")));
            await handler.WaitForStartsAsync(1);
            Assert.True(await queue.EnqueueAsync(CreateItem(board, regular, folder, "regular.bin", "regular")));
            for (int i = 0; i < 4; i++)
                Assert.True(await queue.EnqueueAsync(CreateItem(board, manualNormal, folder, $"manual-normal{i}.bin", $"manual-normal{i}")));
            for (int i = 0; i < 4; i++)
                Assert.True(await queue.EnqueueAsync(CreateItem(board, endgame, folder, $"endgame{i}.bin", $"endgame{i}")));
            Assert.True(await queue.EnqueueAsync(CreateItem(board, manualHigh, folder, "manual-high.bin", "manual-high")));

            var evidence = new ThreadEndgame(10, DateTimeOffset.UtcNow);
            ((BaseThread)endgame).ObserveEndgame(evidence);
            ((BaseThread)manualNormal).ObserveEndgame(evidence);
            Assert.Equal(1, handler.RequestCount); // A boost cannot interrupt the active transfer.
            for (int i = 0; i < 10; i++)
            {
                handler.Release(1);
                await handler.WaitForStartsAsync(1);
            }

            string[] turns = handler.StartedUris.Skip(1).Select(uri => Path.GetFileNameWithoutExtension(uri.AbsolutePath)).ToArray();
            Assert.Equal(new[] { "manual-high", "endgame0", "endgame1", "regular" }, turns.Take(4));
            Assert.Contains("manual-normal0", turns.Skip(4));
            handler.Release(1);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }
}
