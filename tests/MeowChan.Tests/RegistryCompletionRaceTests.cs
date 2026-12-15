using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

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

    private sealed class CompletionSessionStore(TaskCompletionSource saving, TaskCompletionSource release) : ISessionStore
    {
        public Task<SessionLoadResult> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new SessionLoadResult(new SessionSnapshot(), null, false));

        public Task SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            if (snapshot.ThreadUrls.Length != 0) return Task.CompletedTask;
            saving.TrySetResult();
            return release.Task.WaitAsync(cancellationToken);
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
        TaskCompletionSource scan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource saving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource liveAdmitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseLive = new();
        int blocked = 0;
        IThread? stoppingThread = null;
        using StubImageBoard board = new();
        board.ThreadFactory = uri => new SlowStopThread(board.Board, uri,
            () => Interlocked.CompareExchange(ref blocked, 1, 0) == 0,
            thread => Volatile.Write(ref stoppingThread, thread), stopStarted, releaseStop);

        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await using Registry registry = new([board], queue, root.Path, TimeSpan.FromHours(1), 60,
            new CompletionSessionStore(saving, releaseSave), workStore: work) { ConfirmedDownloadRoot = root };
        registry.BeforeCompletionScan = () => scan.Task;
        registry.BeforeLiveMediaRetry = () =>
        {
            liveAdmitted.TrySetResult();
            if (!releaseLive.Wait(TestWait.Timeout)) throw new TimeoutException("The live retry was not released.");
        };
        try
        {
            await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);
            IThread live = Assert.Single(registry.Threads);
            Task<int> liveRetry = Task.Run(() => registry.RetryMissingMedia(live));
            await liveAdmitted.Task.WaitAsync(TestWait.Timeout);
            scan.TrySetResult();
            await saving.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal(WorkIntent.Completed, Assert.Single(work.LoadResources()).Intent);
            Assert.False(stopStarted.Task.IsCompleted); // Queue still owns the original watch.

            releaseLive.Set();
            Assert.Equal(0, await liveRetry.WaitAsync(TestWait.Timeout));
            Assert.Equal(MediaWorkStatus.Expired, Assert.Single(work.LoadMedia(Url, 1)).Status);

            releaseSave.TrySetResult();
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
            scan.TrySetResult();
            releaseLive.Set();
            releaseSave.TrySetResult();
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
            TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            registry.BeforeStorageTeardownWait = () => waiting.TrySetResult();
            Task<StorageConfirmationResult> confirm = registry.ConfirmStorageAsync(root,
                new Dictionary<string, long> { [Url] = 1 }, progress: null, CancellationToken.None);
            await waiting.Task.WaitAsync(TestWait.Timeout);
            Assert.False(confirm.IsCompleted);
            Assert.Equal(WorkIntent.Completed, Assert.Single(work.LoadResources()).Intent);
            Assert.Equal(MediaWorkStatus.NeedsIntervention, Assert.Single(work.LoadMedia(Url, 1)).Status);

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

    [Fact]
    public async Task CompletionFailureOnSecondWatchStillTearsDownFirstWatch()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        foreach (string url in new[] { Url, "https://stub.test/g/thread/124" })
            work.CommitIntent(new()
            {
                Url = url, OutputRoot = downloads.Path, Generation = 1, IsThread = true,
                Intent = WorkIntent.Watching, Source = ThreadSourceStateValue.NotFound
            });

        using (SqliteConnection db = new(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(profile.Path, "work-state.sqlite"), Pooling = false }.ToString()))
        {
            db.Open();
            using SqliteCommand trigger = db.CreateCommand();
            trigger.CommandText = $"""
                CREATE TRIGGER reject_second_completion BEFORE UPDATE ON work_resources
                WHEN json_extract(NEW.payload,'$.intent')={(int)WorkIntent.Completed}
                AND EXISTS (SELECT 1 FROM work_resources WHERE url<>NEW.url AND json_extract(payload,'$.intent')={(int)WorkIntent.Completed})
                BEGIN SELECT RAISE(ABORT, 'fixture: second completion failed'); END;
                """;
            trigger.ExecuteNonQuery();
        }

        TaskCompletionSource scan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        releaseStop.SetResult();
        using StubImageBoard board = new();
        board.ThreadFactory = uri => new SlowStopThread(board.Board, uri, () => true, _ => { }, stopped, releaseStop);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([board], queue, downloads.Path, TimeSpan.FromHours(1), 60, workStore: work);
        registry.BeforeCompletionScan = () => scan.Task;
        try
        {
            await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);
            Assert.Equal(2, registry.Threads.Count);
            scan.TrySetResult();
            await stopped.Task.WaitAsync(TestWait.Timeout);
            using CancellationTokenSource timeout = new(TestWait.Timeout);
            await registry.DrainBackgroundTasksAsync(timeout.Token);
            Assert.Contains(registry.GetSnapshot().Warnings, warning => warning.Contains("fixture: second completion failed", StringComparison.Ordinal));
            var completed = Assert.Single(work.LoadResources(), resource => resource.Intent == WorkIntent.Completed);
            Assert.Contains(registry.GetWorkSnapshots(), snapshot => snapshot.Url == completed.Url && snapshot.Intent == WorkIntent.Completed);
            // A stale stopping watch would wait indefinitely instead of probing the empty repair selection.
            Assert.Equal(0, await registry.RetryCompletedMediaAsync(completed.Url).WaitAsync(TestWait.Timeout));
        }
        finally { scan.TrySetResult(); }
    }
}
