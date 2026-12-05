using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class RegistryCompletionRaceTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const string DownloadUrl = "https://stub.test/m1.bin";

    private sealed class SlowStopThread(IBoard board, Uri uri, Func<bool> shouldBlock, Action<IThread> onStopping,
        TaskCompletionSource stopStarted, TaskCompletionSource releaseStop)
        : ProbeThread(board, uri), IThread
    {
        async Task IThread.StopMonitoringAsync()
        {
            if (shouldBlock())
            {
                onStopping(this);
                stopStarted.TrySetResult();
                await releaseStop.Task.ConfigureAwait(false);
            }
            await base.StopMonitoringAsync().ConfigureAwait(false);
        }
    }

    private sealed class SignalOnDone(TaskCompletionSource done) : IProgress<(int Done, int Total)>
    {
        public void Report((int Done, int Total) value)
        {
            if (value.Total > 0 && value.Done >= value.Total) done.TrySetResult();
        }
    }

    [Fact]
    public async Task RetryCompletedMediaWaitsForCompletingWatchTeardownAndLiveRetryRefusesRetiringWatch()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        string mediaPath = Path.Combine(root.Path, "stub", "g", "123", "m1.bin");

        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new WorkResource
        {
            Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true,
            Intent = WorkIntent.Watching, Source = ThreadSourceStateValue.NotFound,
            EndObservedAt = DateTimeOffset.UtcNow.AddDays(-2)
        });
        Assert.True(work.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", DestinationPath = mediaPath,
            TargetVolume = root.Volume, DownloadUrl = DownloadUrl, ExpectedSize = 3,
            Status = MediaWorkStatus.Expired, HttpStatus = 404, Attempts = 1, ConsecutiveNotFound = 1
        }));

        TaskCompletionSource stopStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int blocked = 0;
        IThread? stoppingThread = null;
        using StubImageBoard board = new();
        board.ThreadFactory = uri => new SlowStopThread(board.Board, uri,
            () => Interlocked.CompareExchange(ref blocked, 1, 0) == 0,
            thread => Volatile.Write(ref stoppingThread, thread), stopStarted, releaseStop);

        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = new([board], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        try
        {
            await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);
            await stopStarted.Task.WaitAsync(TestWait.Timeout);

            Assert.Equal(WorkIntent.Completed, Assert.Single(work.LoadResources()).Intent);
            Assert.Equal(0, registry.RetryMissingMedia(Volatile.Read(ref stoppingThread)!));

            Task<int> retry = registry.RetryCompletedMediaAsync(Url);
            Assert.False(retry.IsCompleted);
            releaseStop.TrySetResult();

            Assert.Equal(1, await retry.WaitAsync(TestWait.Timeout));
            await TestWait.UntilAsync(() =>
                Assert.Single(work.LoadMedia(Url, 1)).Status == MediaWorkStatus.Succeeded
                && Assert.Single(work.LoadResources()).Intent == WorkIntent.Completed);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(mediaPath));
        }
        finally
        {
            releaseStop.TrySetResult();
        }
    }

    [Fact]
    public async Task ConfirmStorageWaitsForCompletingWatchTeardownBeforeAdmittingRepair()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        DownloadRootBinding root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        string mediaPath = Path.Combine(root.Path, "stub", "g", "123", "m1.bin");

        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new WorkResource
        {
            Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true,
            Intent = WorkIntent.Repairing, Source = ThreadSourceStateValue.NotFound,
            EndObservedAt = DateTimeOffset.UtcNow.AddDays(-2)
        });
        Assert.True(work.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", DestinationPath = mediaPath,
            TargetVolume = null, DownloadUrl = DownloadUrl, ExpectedSize = 3,
            Status = MediaWorkStatus.NeedsIntervention, LastAttemptAt = DateTimeOffset.UtcNow.AddDays(-2)
        }));

        TaskCompletionSource stopStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int blocked = 0;
        using StubImageBoard board = new();
        board.ThreadFactory = uri => new SlowStopThread(board.Board, uri,
            () => Interlocked.CompareExchange(ref blocked, 1, 0) == 0,
            _ => { }, stopStarted, releaseStop);

        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = new([board], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        try
        {
            await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);
            await stopStarted.Task.WaitAsync(TestWait.Timeout);

            Assert.Equal(WorkIntent.Completed, Assert.Single(work.LoadResources()).Intent);
            TaskCompletionSource measured = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<StorageConfirmationResult> confirm = registry.ConfirmStorageAsync(root,
                new Dictionary<string, long> { [Url] = 1 }, new SignalOnDone(measured), CancellationToken.None);
            await measured.Task.WaitAsync(TestWait.Timeout);
            Assert.False(confirm.IsCompleted);

            releaseStop.TrySetResult();
            StorageConfirmationResult result = await confirm.WaitAsync(TestWait.Timeout);
            Assert.Equal(1, result.Missing);
            Assert.Equal(1, result.Scheduled);
            Assert.Equal(0, result.Unresolved);

            await TestWait.UntilAsync(() =>
                Assert.Single(work.LoadMedia(Url, 1)).Status == MediaWorkStatus.Succeeded
                && Assert.Single(work.LoadResources()).Intent == WorkIntent.Completed);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(mediaPath));
        }
        finally
        {
            releaseStop.TrySetResult();
        }
    }
}
