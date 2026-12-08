using System.Net;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Storage;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class WorkStateLifecycleTests
{
    private const string ThreadUrl = "https://stub.test/g/thread/123";

    [Fact]
    public void CompletedWorkStoreOperationsReleaseNativeDatabaseHandles()
    {
        using TempDirectory directory = new();
        string database = Path.Combine(directory.Path, "work-state.sqlite");
        using (ProfileLease lease = ProfileLease.Acquire(directory.Path))
        {
            WorkStateStore store = new(directory.Path, lease);
            store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
                Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
            Assert.Single(store.LoadResources());
        }
        // Windows rejects this exclusive open if a disposed connection was returned to
        // SQLite's global pool with its native handle still open. Do not clear any pools.
        using (FileStream exclusive = new(database, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(exclusive.Length > 0);
        string moved = database + ".moved";
        File.Move(database, moved);
        File.Delete(moved);
        Assert.False(File.Exists(database));
        Assert.False(File.Exists(moved));
    }

    [Fact]
    public void AuthorityPreservesFirstEndAndRejectsOldGenerationCallbacks()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        WorkResource first = store.CommitIntent(new WorkResource
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true
        });
        DateTimeOffset firstSeen = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
        WorkResource ended = Assert.IsType<WorkResource>(store.CommitEnd(ThreadUrl, 1,
            ThreadSourceStateValue.NotFound, firstSeen));
        Assert.Equal(firstSeen, ended.EndObservedAt);
        Assert.Equal(firstSeen, store.CommitEnd(ThreadUrl, 1, ThreadSourceStateValue.NotFound,
            firstSeen.AddHours(1))!.EndObservedAt);

        WorkResource removed = store.CommitIntent(first with { Generation = 2, Intent = WorkIntent.Suppressed });
        Assert.Null(store.CommitEnd(ThreadUrl, 1, ThreadSourceStateValue.Archived, firstSeen.AddHours(2)));
        Assert.False(store.CommitMedia(new MediaWork
        {
            ResourceUrl = ThreadUrl, Generation = 1, MediaIdentifier = "old",
            DestinationPath = Path.Combine(directory.Path, "old.bin"), DownloadUrl = "https://stub.test/old.bin"
        }));
        Assert.Equal(WorkIntent.Suppressed, Assert.Single(store.LoadResources()).Intent);
        Assert.Equal(2, removed.Generation);
    }

    [Fact]
    public async Task Media404KeepsDeadlineAndRetrievalAcrossFreshQueueWithoutImmediateRetry()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        WorkResource resource = store.CommitIntent(new WorkResource
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true
        });
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        ProbeThread firstThread = new(provider.Board, new Uri(ThreadUrl));
        DownloadItem firstItem = new(new Uri("https://stub.test/media.bin"), Path.Combine(directory.Path, "media.bin"),
            provider, firstThread, "media");
        await using DownloadQueue firstQueue = new(1, 1L << 30);
        // Core-IVT queue fixture: synchronous seeding is complete; producers require Ready.
        lease.Admission.CompleteStartup();
        firstQueue.ConfigureWorkState(store);
        firstQueue.BindWork(firstThread, resource);
        try
        {
            Assert.True(firstQueue.TryEnqueue(firstItem));
            await TestWait.UntilAsync(() => store.LoadMedia(ThreadUrl, 1).SingleOrDefault()?.Attempts == 1);
            MediaWork failed = Assert.Single(store.LoadMedia(ThreadUrl, 1));
            Assert.Equal(MediaWorkStatus.Waiting, failed.Status);
            Assert.Equal(404, failed.HttpStatus);
            Assert.Equal(1, failed.ConsecutiveNotFound);
            Assert.InRange(failed.DueAt!.Value - failed.LastAttemptAt!.Value,
                TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15));
        }
        finally { await firstQueue.StopAllAsync(); }

        ProbeThread restoredThread = new(provider.Board, new Uri(ThreadUrl));
        DownloadItem restoredItem = new(firstItem.DownloadUri, firstItem.DestinationPath, provider, restoredThread, "media");
        await using DownloadQueue restoredQueue = new(1, 1L << 30);
        restoredQueue.ConfigureWorkState(store);
        restoredQueue.BindWork(restoredThread, resource);
        try
        {
            Assert.False(restoredQueue.TryEnqueue(restoredItem));
            await Task.Delay(100);
            Assert.Equal(1, Volatile.Read(ref requests));
            Assert.Equal(firstItem.DownloadUri.AbsoluteUri, Assert.Single(store.LoadMedia(ThreadUrl, 1)).DownloadUrl);
        }
        finally { await restoredQueue.StopAllAsync(); }
    }

    [Fact]
    public async Task PauseDoesNotConsumeAttemptsOrExtendTerminalDeadline()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        WorkResource owner = store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        DateTimeOffset end = DateTimeOffset.UtcNow.AddHours(-1);
        owner = store.CommitEnd(ThreadUrl, 1, ThreadSourceStateValue.NotFound, end)!;
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create(async (_, token) =>
        {
            if (Interlocked.Increment(ref requests) == 1)
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        });
        ProbeThread thread = new(provider.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(1, 1L << 30);
        // Core-IVT queue fixture: synchronous seeding is complete; producers require Ready.
        lease.Admission.CompleteStartup();
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        DownloadItem item = new(new Uri("https://stub.test/media.bin"), Path.Combine(directory.Path, "media.bin"), provider, thread, "media");
        try
        {
            Assert.True(queue.TryEnqueue(item));
            await started.Task.WaitAsync(TestWait.Timeout);
            MediaWork before = Assert.Single(store.LoadMedia(ThreadUrl, 1));
            await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
            Assert.Equal(before, Assert.Single(store.LoadMedia(ThreadUrl, 1)));
            Assert.Equal(end, Assert.Single(store.LoadResources()).EndObservedAt);
            await queue.SetPausedAsync(false);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            MediaWork completed = Assert.Single(store.LoadMedia(ThreadUrl, 1));
            Assert.Equal(MediaWorkStatus.Succeeded, completed.Status);
            Assert.Equal(0, completed.Attempts);
            Assert.Equal(2, requests);
            Assert.Equal(end, Assert.Single(store.LoadResources()).EndObservedAt);
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public async Task TerminalWatchCompletesWithoutManualSuppression()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        using StubImageBoard provider = new();
        TerminalProbeThread? observed = null;
        provider.ThreadFactory = uri => observed = new TerminalProbeThread(provider.Board, uri);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue, directory.Path, TimeSpan.FromMinutes(1), 60,
            workStore: store);
        await registry.StartAsync(lease);
        await registry.AddAsync(ThreadUrl);
        await TestWait.UntilAsync(() => observed?.Checks == 1);
        await TestWait.UntilAsync(() => store.LoadResources().Single().Intent == WorkIntent.Completed);
        // Durable completion precedes the asynchronous removal of the public watch.
        await TestWait.UntilAsync(() => registry.Threads.Count == 0);
        Assert.Empty(registry.Threads);
        Assert.Equal(ThreadSourceStateValue.NotFound, store.LoadResources().Single().Source);
        Assert.DoesNotContain(store.LoadResources(), item => item.Intent == WorkIntent.Suppressed);
    }

    [Fact]
    public async Task PausePreservesLatestReplacementRevisionAcrossRestart()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        WorkResource resource = store.CommitIntent(new WorkResource
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true
        });
        TaskCompletionSource releaseOld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource oldStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create(async (_, token) =>
        {
            int ordinal = Interlocked.Increment(ref requests);
            if (ordinal == 1)
            {
                oldStarted.TrySetResult();
                await releaseOld.Task.WaitAsync(token);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(ordinal == 1 ? [1, 2, 3] : [1, 2, 3, 4]) };
        });
        ProbeThread firstThread = new(provider.Board, new Uri(ThreadUrl));
        string target = Path.Combine(directory.Path, "revision.bin");
        DownloadItem old = new(new Uri("https://stub.test/old.bin"), target, provider, firstThread, "media", expectedSize: 3);
        DownloadItem latest = new(new Uri("https://stub.test/new.bin"), target, provider, firstThread, "media", expectedSize: 4);
        await using DownloadQueue firstQueue = new(1, 1L << 30);
        // Core-IVT queue fixture: synchronous seeding is complete; producers require Ready.
        lease.Admission.CompleteStartup();
        firstQueue.ConfigureWorkState(store);
        firstQueue.BindWork(firstThread, resource);
        try
        {
            Assert.True(firstQueue.TryEnqueue(old));
            await oldStarted.Task.WaitAsync(TestWait.Timeout);
            Assert.True(firstQueue.TryEnqueue(latest));
            await firstQueue.SetPausedAsync(true);
            releaseOld.TrySetResult();
            Assert.False(File.Exists(target));
            await TestWait.UntilAsync(() => firstQueue.GetCapacitySnapshot().Active == 0);
            MediaWork pending = Assert.Single(store.LoadMedia(ThreadUrl, 1));
            Assert.Equal(4, pending.ExpectedSize);
            Assert.Equal(MediaWorkStatus.Ready, pending.Status);
            Assert.False(firstThread.IsMediaDownloaded("media"));
        }
        finally { releaseOld.TrySetResult(); await firstQueue.StopAllAsync(); }

        ProbeThread restoredThread = new(provider.Board, new Uri(ThreadUrl));
        await using DownloadQueue restoredQueue = new(1, 1L << 30);
        restoredQueue.ConfigureWorkState(store);
        restoredQueue.BindWork(restoredThread, resource);
        try
        {
            await TestWait.UntilAsync(() => store.LoadMedia(ThreadUrl, 1).Single().Status == MediaWorkStatus.Succeeded);
            Assert.Equal(2, Volatile.Read(ref requests));
            MediaCommitResult? verified = await new MediaStore().TryRestoreAsync(
                new DownloadItem(latest.DownloadUri, target, provider, restoredThread, "media", expectedSize: 4),
                CancellationToken.None);
            Assert.NotNull(verified);
            Assert.Equal(4, verified.Length);
        }
        finally { await restoredQueue.StopAllAsync(); }
    }

    [Fact]
    public async Task ArchivedFinalPayloadRestoresCaptureAndMediaWithoutThreadEndpoint()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        const string url = "https://boards.4chan.org/g/thread/123";
        string target = Path.Combine(directory.Path, "final-media.bin");
        WorkResource intent = work.CommitIntent(new WorkResource
        {
            Url = url, OutputRoot = directory.Path, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true
        });
        CapturedThreadSnapshot final = new(new ResourceId("4chan", "g", "123"), url, "Final",
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory.Path,
            [new CapturedPost("123", 0, PostFieldPresence.All, Attachments:
                [new CapturedAttachment(0, "900", Url: "https://i.4cdn.org/g/900.jpg",
                    PlannedPath: target, ExpectedSize: 4)])]);
        DateTimeOffset firstEnd = DateTimeOffset.UtcNow.AddMinutes(-2);
        work.CommitEnd(url, 1, ThreadSourceStateValue.Archived, firstEnd, JsonSerializer.Serialize(final));
        SessionStore sessions = new(directory.Path, lease);
        await sessions.SaveAsync(new SessionSnapshot
        {
            ThreadUrls = [url], DownloadDirectories = new() { [url] = directory.Path }
        });
        int endpoints = 0, mediaRequests = 0;
        using DelegateHandler handler = new((request, _) =>
        {
            if (request.RequestUri!.AbsoluteUri.Contains("/thread/", StringComparison.Ordinal))
            { Interlocked.Increment(ref endpoints); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)); }
            Interlocked.Increment(ref mediaRequests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) });
        });
        using HttpClient client = new(handler, disposeHandler: false);
        FourChanImageBoard provider = new(client);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue, directory.Path, TimeSpan.FromMinutes(1), 60,
            sessions, workStore: work);
        await registry.StartAsync(lease);
        await TestWait.UntilAsync(() => work.LoadMedia(url, 1).SingleOrDefault()?.Status == MediaWorkStatus.Succeeded);
        await TestWait.UntilAsync(() => work.LoadResources().Single().Intent == WorkIntent.Completed);
        Assert.Equal(0, Volatile.Read(ref endpoints));
        Assert.Equal(1, Volatile.Read(ref mediaRequests));
        Assert.Equal(firstEnd, work.LoadResources().Single().EndObservedAt);
        Assert.Equal(4, new FileInfo(target).Length);
    }

    [Fact]
    public async Task UnchangedCatalogCannotReobserveAutomaticallyCompletedThread()
    {
        using TempDirectory directory = new();
        using StubImageBoard provider = new();
        MemoryWorkStateStore work = new();
        int created = 0;
        provider.ThreadFactory = uri => { Interlocked.Increment(ref created); return new TerminalProbeThread(provider.Board, uri); };
        provider.Board.OnCheck = () => Task.FromResult<IEnumerable<IThread>>([provider.GetThread(new Uri(ThreadUrl))]);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue,
            directory.Path, TimeSpan.FromMinutes(1), 60, workStore: work);
        await registry.AddAsync("https://stub.test/g/catalog");
        await TestWait.UntilAsync(() => work.LoadResources().Any(item => item.Url == ThreadUrl && item.Intent == WorkIntent.Completed));
        // Durable completion precedes the asynchronous removal of the public watch.
        await TestWait.UntilAsync(() => registry.Threads.Count == 0);
        Assert.Empty(registry.Threads);
        WorkResource completed = work.LoadResources().Single(item => item.Url == ThreadUrl);
        provider.Board.Clock.Advance();
        await TestWait.UntilAsync(() => provider.Board.Clock.Waits >= 2);
        Assert.Empty(registry.Threads);
        Assert.Equal(completed.Generation, work.LoadResources().Single(item => item.Url == ThreadUrl).Generation);
    }

    [Fact]
    public async Task FailedCompletedRepairReturnsToCompletedWithHonestFailure()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        SeedCompletedMissing(work, directory.Path);
        SessionStore sessions = new(directory.Path, lease);
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        });
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue,
            directory.Path, TimeSpan.FromMinutes(1), 60, sessions, workStore: work);
        await registry.StartAsync(lease);
        Assert.Equal(1, await registry.RetryCompletedMediaAsync(ThreadUrl));
        await TestWait.UntilAsync(() => work.LoadResources().Single().Intent == WorkIntent.Completed
            && work.LoadMedia(ThreadUrl, 1).Single().Status == MediaWorkStatus.NeedsIntervention);
        // A repaired resource is durable before its public watch has finished retiring.
        await TestWait.UntilAsync(() => registry.Threads.Count == 0);
        Assert.Equal(1, Volatile.Read(ref requests));
        Assert.Empty(registry.Threads);
        Assert.Equal(403, work.LoadMedia(ThreadUrl, 1).Single().HttpStatus);
    }

    [Fact]
    public async Task CompletedRepairWithoutAnAcceptedAttemptDoesNotPersistRepairing()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        SeedCompletedMissing(work, directory.Path);
        MediaWork alreadyAttempted = work.LoadMedia(ThreadUrl, 1).Single();
        Assert.True(work.CommitMedia(alreadyAttempted with { ManualAttempt = true }));
        SessionStore sessions = new(directory.Path, lease);
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        CompletedRetryMonitor? monitor = null;
        provider.ThreadFactory = uri => monitor = new CompletedRetryMonitor(provider.Board, uri);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue,
            directory.Path, TimeSpan.FromMinutes(1), 60, sessions, workStore: work);
        await registry.StartAsync(lease);

        Assert.Equal(0, await registry.RetryCompletedMediaAsync(ThreadUrl));

        Assert.Equal(WorkIntent.Completed, work.LoadResources().Single().Intent);
        Assert.Equal(alreadyAttempted with { ManualAttempt = true }, work.LoadMedia(ThreadUrl, 1).Single());
        Assert.True(monitor?.Drained);
        Assert.Empty(registry.Threads);
        Assert.Equal(0, Volatile.Read(ref requests));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownRetriesFailedCompletedRepairMonitorStop(bool shutdownOverlapsFirstStop)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        SeedCompletedMissing(work, directory.Path);
        using StubImageBoard provider = new();
        TaskCompletionSource stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource failFirstStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CompletedRetryMonitor monitor = new(provider.Board, new Uri(ThreadUrl))
        {
            BeforeStop = async attempt =>
            {
                if (attempt != 1) return;
                stopping.SetResult();
                await failFirstStop.Task.WaitAsync(TestWait.Timeout);
                throw new IOException("First monitor stop failed.");
            }
        };
        provider.ThreadFactory = _ => monitor;
        await using DownloadQueue queue = new(1, 1L << 30);
        // DisposeAsync also awaits StopAsync without a timeout. Don't hang the test runner on regression.
        Registry registry = new([provider], queue, directory.Path, TimeSpan.FromMinutes(1), 60,
            new SessionStore(directory.Path, lease), workStore: work);
        Task? shutdown = null;
        try
        {
            await registry.StartAsync(lease);
            Task<int> rejected = registry.RetryCompletedMediaAsync(ThreadUrl, "not-present");
            await stopping.Task.WaitAsync(TestWait.Timeout);
            if (shutdownOverlapsFirstStop) shutdown = registry.StopAsync();
            Assert.Equal(1, monitor.StopAttempts);
            Assert.False(monitor.Drained);
            failFirstStop.SetResult();

            var failure = await Assert.ThrowsAsync<IOException>(() => rejected.WaitAsync(TestWait.Timeout));
            Assert.Equal("First monitor stop failed.", failure.Message);
            Assert.Equal(WorkIntent.Completed, Assert.Single(work.LoadResources()).Intent);
        }
        finally
        {
            failFirstStop.TrySetResult();
            await (shutdown ?? registry.StopAsync()).WaitAsync(TestWait.Timeout);
            await registry.DisposeAsync();
        }
        Assert.Equal(2, monitor.StopAttempts);
        Assert.True(monitor.Drained);
        Assert.Empty(registry.Threads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownRetriesFailedAdmissionMonitorStop(bool shutdownOverlapsFirstStop)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        using StubImageBoard provider = new();
        TaskCompletionSource stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource failFirstStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException startFailure = new("Monitor start failed.");
        IOException stopFailure = new("First monitor stop failed.");
        CompletedRetryMonitor monitor = new(provider.Board, new Uri(ThreadUrl))
        {
            StartFailure = startFailure,
            BeforeStop = async attempt =>
            {
                if (attempt != 1) return;
                stopping.SetResult();
                await failFirstStop.Task.WaitAsync(TestWait.Timeout);
                throw stopFailure;
            }
        };
        provider.ThreadFactory = _ => monitor;
        await using DownloadQueue queue = new(1, 1L << 30);
        // DisposeAsync has no timeout and would hang the test runner on an epoch leak.
        Registry registry = new([provider], queue, directory.Path, TimeSpan.FromMinutes(1), 60,
            new SessionStore(directory.Path, lease), workStore: work);
        Task? shutdown = null;
        try
        {
            await registry.StartAsync(lease);
            Task<AdmissionResult> addition = registry.AddAsync(ThreadUrl);
            await stopping.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal(1, monitor.StopAttempts);
            Assert.False(monitor.Drained);
            Assert.Empty(registry.Threads);
            if (shutdownOverlapsFirstStop)
            {
                // A monitor callback may need this gate before StopMonitoringAsync can finish.
                Assert.Equal(AdmissionStatus.Invalid, (await registry.AddAsync("not a URL").WaitAsync(TestWait.Timeout)).Status);
                shutdown = registry.StopAsync();
                Assert.False(shutdown.IsCompleted);
            }
            failFirstStop.SetResult();

            var failure = await Assert.ThrowsAsync<AggregateException>(() => addition.WaitAsync(TestWait.Timeout));
            Assert.Collection(failure.InnerExceptions,
                error => Assert.Same(startFailure, error),
                error => Assert.Same(stopFailure, error));
            if (!shutdownOverlapsFirstStop)
                Assert.Throws<InvalidOperationException>(() => monitor.RegisterRemovalSink(_ => { }));
        }
        finally
        {
            failFirstStop.TrySetResult();
            await (shutdown ?? registry.StopAsync()).WaitAsync(TestWait.Timeout);
            await registry.DisposeAsync();
        }
        Assert.Equal(2, monitor.StopAttempts);
        Assert.True(monitor.Drained);
        Assert.Empty(registry.Threads);
        using IDisposable owner = monitor.RegisterRemovalSink(_ => { });
    }

    [Fact]
    public async Task StorageConfirmationDoesNotPublishAgainstFailedWatchRetirement()
    {
        await ConfirmStorageDuringWatchSetupRollbackAsync(failStop: true, changeSelection: false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StorageConfirmationWaitsForWatchRetirementAndRevalidatesSelection(bool changeSelection)
    {
        await ConfirmStorageDuringWatchSetupRollbackAsync(failStop: false, changeSelection: changeSelection);
    }

    private static async Task ConfirmStorageDuringWatchSetupRollbackAsync(bool failStop, bool changeSelection)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        SeedCompletedMissing(work, directory.Path);
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(directory.Path));
        MediaWork row = Assert.Single(work.LoadMedia(ThreadUrl, 1)) with { TargetVolume = null };
        Assert.True(work.CommitMedia(row));
        await using DownloadQueue queue = new(1, 1L << 30);
        using StubImageBoard provider = new();
        TaskCompletionSource stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource publishing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException startFailure = new("Monitor start failed.");
        IOException stopFailure = new("First monitor stop failed.");
        CompletedRetryMonitor retiring = new(provider.Board, new Uri(ThreadUrl))
        {
            StartFailure = startFailure,
            BeforeStop = async attempt =>
            {
                if (attempt != 1) return;
                stopping.SetResult();
                await release.Task.WaitAsync(TestWait.Timeout);
                if (failStop) throw stopFailure;
            }
        };
        // Bound cleanup: a regression holding the Registry gate must not hang the runner.
        Registry registry = new([provider], queue, directory.Path, TimeSpan.FromMinutes(1), 60,
            new SessionStore(directory.Path, lease), workStore: work) { ConfirmedDownloadRoot = root };
        using CancellationTokenSource cancel = new();
        try
        {
            await registry.StartAsync(lease);
            provider.ThreadFactory = _ => retiring;
            Task<int> retry = registry.RetryCompletedMediaAsync(ThreadUrl);
            await stopping.Task.WaitAsync(TestWait.Timeout);
            // A paused queue suppresses monitor starts; pause only once rollback is underway.
            await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
            provider.ThreadFactory = uri =>
            {
                // This resolve runs at publication, under both gates, after measurement.
                publishing.TrySetResult();
                return new ProbeThread(provider.Board, uri);
            };
            Task<StorageConfirmationResult> confirmation = registry.ConfirmStorageAsync(root,
                new Dictionary<string, long> { [ThreadUrl] = 1 }, null, cancel.Token);
            await publishing.Task.WaitAsync(TestWait.Timeout);
            // Acquiring both gates here proves publication yielded to the retiring watch.
            using (var admission = lease.Admission.EnterStoreWriter())
                await registry.BindStorageRootAsync(root, () => { }, admission, cancel.Token).WaitAsync(TestWait.Timeout);
            Assert.Equal(row, Assert.Single(work.LoadMedia(ThreadUrl, 1)));
            Assert.Equal(WorkIntent.Completed, Assert.Single(work.LoadResources()).Intent);
            Assert.False(confirmation.IsCompleted);

            if (changeSelection)
            {
                row = row with { Failure = "Changed after measurement." };
                Assert.True(work.CommitMedia(row));
            }
            release.SetResult();

            if (failStop)
            {
                await Assert.ThrowsAsync<AggregateException>(() => retry.WaitAsync(TestWait.Timeout));
                Assert.Same(stopFailure, await Assert.ThrowsAsync<IOException>(() => confirmation.WaitAsync(TestWait.Timeout)));
            }
            else
            {
                Assert.Same(startFailure, await Assert.ThrowsAsync<InvalidOperationException>(() => retry.WaitAsync(TestWait.Timeout)));
                StorageConfirmationResult result = await confirmation.WaitAsync(TestWait.Timeout);
                Assert.Equal(changeSelection ? 0 : 1, result.Scheduled);
                Assert.Equal(changeSelection ? 1 : 0, result.Unresolved);
            }

            MediaWork saved = Assert.Single(work.LoadMedia(ThreadUrl, 1));
            if (failStop || changeSelection)
            {
                Assert.Equal(row, saved);
                Assert.Equal(WorkIntent.Completed, Assert.Single(work.LoadResources()).Intent);
                Assert.Empty(registry.Threads);
            }
            else
            {
                Assert.Equal(MediaWorkStatus.Ready, saved.Status);
                Assert.True(saved.ManualAttempt);
                Assert.Equal(WorkIntent.Repairing, Assert.Single(work.LoadResources()).Intent);
                Assert.NotSame(retiring, Assert.Single(registry.Threads));
            }
        }
        finally
        {
            cancel.Cancel();
            release.TrySetResult();
            await registry.StopAsync().WaitAsync(TestWait.Timeout);
            await registry.DisposeAsync();
        }
    }

    [Fact]
    public async Task AdmissionQueriesDoNotReportRetainedFailedWatchAsWatching()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        using StubImageBoard provider = new();
        CompletedRetryMonitor failed = new(provider.Board, new Uri(ThreadUrl))
        {
            StartFailure = new InvalidOperationException("Monitor start failed."),
            BeforeStop = attempt => attempt == 1 ? Task.FromException(new IOException("First monitor stop failed.")) : Task.CompletedTask
        };
        ProbeThread healthy = new(provider.Board, new Uri("https://stub.test/g/thread/456"));
        provider.ThreadFactory = uri => uri == failed.ThreadUri ? failed : healthy;
        provider.Board.OnCheck = () => Task.FromResult<IEnumerable<IThread>>([failed, healthy]);
        await using DownloadQueue queue = new(1, 1L << 30);
        Registry registry = new([provider], queue, directory.Path, TimeSpan.FromMinutes(1), 60,
            new SessionStore(directory.Path, lease), workStore: work);
        try
        {
            await registry.StartAsync(lease);
            Assert.Equal(AdmissionStatus.Added, (await registry.AddAsync(healthy.ThreadUri.AbsoluteUri).WaitAsync(TestWait.Timeout)).Status);
            await Assert.ThrowsAsync<AggregateException>(() => registry.AddAsync(ThreadUrl).WaitAsync(TestWait.Timeout));
            Assert.Equal(1, failed.StopAttempts);
            Assert.Same(healthy, Assert.Single(registry.Threads));

            var preview = await registry.PreviewBoardAdmissionAsync(provider.Board.BoardUri.AbsoluteUri).WaitAsync(TestWait.Timeout);
            var failedEntry = Assert.Single(preview.Threads, entry => entry.Url == ThreadUrl);
            var healthyEntry = Assert.Single(preview.Threads, entry => entry.Url == healthy.ThreadUri.AbsoluteUri);
            Assert.False(registry.ClassifyAdmission(ThreadUrl)!.AlreadyWatching);
            Assert.False(failedEntry.AlreadyWatching);
            Assert.False(failedEntry.ManuallyWatching);
            Assert.True(registry.ClassifyAdmission(healthy.ThreadUri.AbsoluteUri)!.AlreadyWatching);
            Assert.True(healthyEntry.AlreadyWatching);
            Assert.True(healthyEntry.ManuallyWatching);
        }
        finally
        {
            await registry.StopAsync().WaitAsync(TestWait.Timeout);
            await registry.DisposeAsync();
        }
    }

    [Fact]
    public async Task ParallelCompletedRepairWaitsForRetiringWatchAndRetriesDifferentMedia()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        SeedCompletedMissing(work, directory.Path);
        MediaWork firstMedia = Assert.Single(work.LoadMedia(ThreadUrl, 1)) with { ManualAttempt = true };
        Assert.True(work.CommitMedia(firstMedia));
        MediaWork secondMedia = firstMedia with
        {
            MediaIdentifier = "other", ManualAttempt = false,
            DestinationPath = Path.Combine(directory.Path, "other.bin"), DownloadUrl = "https://stub.test/other.bin"
        };
        Assert.True(work.CommitMedia(secondMedia));
        TaskCompletionSource<Uri> requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using StubImageBoard provider = StubImageBoardFactory.Create((request, _) =>
        {
            requested.TrySetResult(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        });
        TaskCompletionSource stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CompletedRetryMonitor firstMonitor = new(provider.Board, new Uri(ThreadUrl))
        {
            BeforeStop = _ =>
            {
                stopping.SetResult();
                return release.Task.WaitAsync(TestWait.Timeout);
            }
        };
        provider.ThreadFactory = uri => firstMonitor.StopAttempts == 0 ? firstMonitor : new CompletedRetryMonitor(provider.Board, uri);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue, directory.Path, TimeSpan.FromMinutes(1), 60,
            new SessionStore(directory.Path, lease), workStore: work);
        await registry.StartAsync(lease);

        Task<int> first = registry.RetryCompletedMediaAsync(ThreadUrl, firstMedia.MediaIdentifier);
        Task<int> second;
        try
        {
            await stopping.Task.WaitAsync(TestWait.Timeout);
            second = registry.RetryCompletedMediaAsync(ThreadUrl, secondMedia.MediaIdentifier);
            // The waiting retry must not hold the Registry gate while the first watch drains.
            Assert.Equal(AdmissionStatus.Invalid, (await registry.AddAsync("not a URL").WaitAsync(TestWait.Timeout)).Status);
            Assert.False(second.IsCompleted);
            Assert.False(requested.Task.IsCompleted);
        }
        finally { release.TrySetResult(); }

        Assert.Equal(0, await first.WaitAsync(TestWait.Timeout));
        Assert.Equal(1, await second.WaitAsync(TestWait.Timeout));
        Assert.Equal(new Uri(secondMedia.DownloadUrl), await requested.Task.WaitAsync(TestWait.Timeout));
        Assert.True(firstMonitor.Drained);
        Assert.Equal(firstMedia, work.LoadMedia(ThreadUrl, 1).Single(media => media.MediaIdentifier == firstMedia.MediaIdentifier));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausedCompletedRepairResumesAfterRestartWithoutEndpoint(bool interruptedIntent)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        SeedCompletedMissing(work, directory.Path);
        SessionStore sessions = new(directory.Path, lease);
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent([1, 2, 3]) });
        });
        await using DownloadQueue pausedQueue = new(1, 1L << 30);
        pausedQueue.SetPaused(true);
        await using (Registry first = new([provider], pausedQueue, directory.Path,
            TimeSpan.FromMinutes(1), 60, sessions, workStore: work))
        {
            await first.StartAsync(lease);
            Assert.Equal(1, await first.RetryCompletedMediaAsync(ThreadUrl));
            Assert.Equal(0, Volatile.Read(ref requests));
            Assert.Equal(WorkIntent.Repairing, work.LoadResources().Single().Intent);
        }
        if (interruptedIntent)
        {
            // Recreate the two durable records at the crash boundary: the accepted
            // queue row has reached disk, while the thread still has its prior intent.
            var accepted = Assert.Single(work.LoadMedia(ThreadUrl, 1));
            Assert.True(accepted.ManualAttempt);
            Assert.Equal(MediaWorkStatus.Ready, accepted.Status);
            var repairing = Assert.Single(work.LoadResources());
            Assert.NotNull(work.CommitState(repairing with { Intent = WorkIntent.Completed }));
        }
        await using (DownloadQueue secondQueue = new(1, 1L << 30))
        await using (Registry second = new([provider], secondQueue,
            directory.Path, TimeSpan.FromMinutes(1), 60, sessions, workStore: work))
        {
            // The successful first Registry leaves this caller-owned lease Ready.
            await second.RestoreAsync();
            await TestWait.UntilAsync(() => work.LoadMedia(ThreadUrl, 1).Single().Status == MediaWorkStatus.Succeeded);
            await TestWait.UntilAsync(() => work.LoadResources().Single().Intent == WorkIntent.Completed);
            Assert.Equal(1, Volatile.Read(ref requests));
            await TestWait.UntilAsync(() => second.Threads.Count == 0);
            Assert.Empty(second.Threads);
        }
    }

    [Fact]
    public async Task ExpiredTerminalDeadlineCompletesAfterRestartWithoutFinalRequest()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore work = new(directory.Path, lease);
        DateTimeOffset ended = DateTimeOffset.UtcNow.AddHours(-13);
        work.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, Intent = WorkIntent.Watching, IsThread = true,
            Source = ThreadSourceStateValue.NotFound, EndObservedAt = ended });
        work.CommitMedia(new MediaWork { ResourceUrl = ThreadUrl, Generation = 1, MediaIdentifier = "missing",
            DestinationPath = Path.Combine(directory.Path, "missing.bin"), DownloadUrl = "https://stub.test/media.bin",
            TargetVolume = DownloadVolumeIdentity.Read(directory.Path),
            Status = MediaWorkStatus.Waiting, HttpStatus = 404, Failure = "Not found",
            Attempts = 5, ConsecutiveNotFound = 5, DueAt = DateTimeOffset.UtcNow.AddHours(2) });
        SessionStore sessions = new(directory.Path, lease);
        await sessions.SaveAsync(new SessionSnapshot { ThreadUrls = [ThreadUrl],
            DownloadDirectories = new() { [ThreadUrl] = directory.Path } });
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue,
            directory.Path, TimeSpan.FromMinutes(1), 60, sessions, workStore: work);
        await registry.StartAsync(lease);
        await TestWait.UntilAsync(() => work.LoadResources().Single().Intent == WorkIntent.Completed);
        Assert.Equal(0, Volatile.Read(ref requests));
        Assert.Equal(ended, work.LoadResources().Single().EndObservedAt);
        Assert.Equal(MediaWorkStatus.Expired, work.LoadMedia(ThreadUrl, 1).Single().Status);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(true, 10)]
    public async Task MissingMediaStopsAtTheConfirmationLimitAndCanBeRetriedManually(bool durable, int retries)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        IWorkStateStore store = durable ? new WorkStateStore(directory.Path, lease) : new MemoryWorkStateStore();
        ManualWorkTime clock = new();
        WorkResource owner = store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            int attempt = Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(attempt % 2 == 1 ? HttpStatusCode.NotFound : HttpStatusCode.Gone));
        });
        ProbeThread thread = new(provider.Board, new Uri(ThreadUrl));
        DownloadItem item = new(new Uri("https://stub.test/media.bin"), Path.Combine(directory.Path, "missing.bin"), provider, thread, "missing");
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        // Core-IVT queue fixture: synchronous seeding is complete; producers require Ready.
        if (durable) lease.Admission.CompleteStartup();
        queue.ConfigureWorkState(store);
        if (retries != 2) queue.SetDownloadRetryPolicy(new(3, 1, 5, retries));
        queue.BindWork(thread, owner);
        try
        {
            Assert.True(queue.TryEnqueue(item));
            for (int expected = 1; expected <= retries; expected++)
            {
                int attempt = expected;
                await TestWait.UntilAsync(() => store.LoadMedia(ThreadUrl, 1).SingleOrDefault()?.Attempts == attempt
                    && queue.GetCapacitySnapshot().Active == 0);
                MediaWork failed = Assert.Single(store.LoadMedia(ThreadUrl, 1));
                Assert.Equal(expected, requests);
                Assert.Equal(expected, failed.ConsecutiveNotFound);
                Assert.Equal(expected % 2 == 1 ? 404 : 410, failed.HttpStatus);
                Assert.Equal(MediaWorkStatus.Waiting, failed.Status);
                TimeSpan wait = TimeSpan.FromMinutes(15 * (1 << Math.Min(4, expected - 1)));
                Assert.Equal(wait, failed.DueAt - failed.LastAttemptAt);
                Assert.False(queue.TryEnqueue(item));
                await clock.WaitForTimerAtAsync(failed.DueAt!.Value - DateTimeOffset.UnixEpoch);
                clock.Advance(wait);
            }
            await AssertRemovedAsync(retries + 1);
            Assert.False(queue.TryEnqueue(item));
            Assert.Equal(1, queue.RequestMediaRetry(thread, item.MediaIdentifier));
            await AssertRemovedAsync(retries + 2);
        }
        finally { await queue.StopAllAsync(); }

        async Task AssertRemovedAsync(int attempts)
        {
            await TestWait.UntilAsync(() => store.LoadMedia(ThreadUrl, 1).SingleOrDefault()?.Attempts == attempts
                && queue.GetCapacitySnapshot().Active == 0);
            MediaWork removed = Assert.Single(store.LoadMedia(ThreadUrl, 1));
            Assert.Equal(attempts, requests);
            Assert.Equal(attempts, removed.ConsecutiveNotFound);
            Assert.Equal(attempts % 2 == 1 ? 404 : 410, removed.HttpStatus);
            Assert.Equal(MediaWorkStatus.Expired, removed.Status);
            Assert.Equal(MediaWorkFailureReason.SourceRemoved, removed.FailureReason);
            Assert.Null(removed.DueAt);
            Assert.False(removed.ManualAttempt);
            Assert.True(removed.CanRequestRetry);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    public void MissingMediaConfirmationLimitRejectsOutOfRangeSessionOptions(int retries)
    {
        using TempDirectory directory = new();
        SessionOptions options = new() { DownloadPath = directory.Path, DownloadNotFoundRetries = retries };
        Assert.Equal(nameof(SessionOptions.DownloadNotFoundRetries), Assert.Throws<ArgumentOutOfRangeException>(options.Validate).ParamName);
    }

    [Fact]
    public async Task TransientBudgetStopsAtThreeAndManualClicksCoalesceUnderPauseAndActiveTransfer()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore store = new();
        ManualWorkTime clock = new();
        WorkResource owner = store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        TaskCompletionSource active = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create(async (_, token) =>
        {
            if (Interlocked.Increment(ref requests) == 4)
            {
                active.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            throw new HttpRequestException("temporary network error");
        });
        ProbeThread thread = new(provider.Board, new Uri(ThreadUrl));
        DownloadItem item = new(new Uri("https://stub.test/media.bin"), Path.Combine(directory.Path, "missing.bin"), provider, thread, "missing");
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        try
        {
            Assert.True(queue.TryEnqueue(item));
            foreach (int attempt in new[] { 1, 2, 3 })
            {
                await TestWait.UntilAsync(() => store.LoadMedia(ThreadUrl, 1).SingleOrDefault()?.Attempts == attempt
                    && queue.GetCapacitySnapshot().Active == 0);
                MediaWork failed = store.LoadMedia(ThreadUrl, 1).Single();
                Assert.False(queue.TryEnqueue(item));
                if (attempt < 3)
                {
                    Assert.Equal(TimeSpan.FromMinutes(attempt == 1 ? 1 : 5), failed.DueAt - failed.LastAttemptAt);
                    await clock.WaitForTimerAtAsync(failed.DueAt!.Value - DateTimeOffset.UnixEpoch);
                    clock.Advance(TimeSpan.FromMinutes(attempt == 1 ? 1 : 5));
                }
                else Assert.Equal(MediaWorkStatus.NeedsIntervention, failed.Status);
            }
            queue.SetPaused(true);
            Assert.Equal(1, queue.RequestMediaRetry(thread));
            Assert.Equal(0, queue.RequestMediaRetry(thread));
            Assert.Equal(3, requests);
            queue.SetPaused(false);
            await active.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal(0, queue.RequestMediaRetry(thread));
            release.TrySetResult();
            await TestWait.UntilAsync(() => store.LoadMedia(ThreadUrl, 1).Single().Attempts == 4
                && queue.GetCapacitySnapshot().Active == 0);
            Assert.Equal(MediaWorkStatus.NeedsIntervention, store.LoadMedia(ThreadUrl, 1).Single().Status);
            Assert.Null(store.LoadMedia(ThreadUrl, 1).Single().DueAt);
            Assert.Equal(4, requests);
        }
        finally { release.TrySetResult(); await queue.StopAllAsync(); }
    }

    [Fact]
    public async Task ExplicitAddWithoutSessionRestoreRetainsDurableTargetRoot()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore work = new();
        string previousRoot = Path.Combine(directory.Path, "original");
        work.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = previousRoot, Generation = 7,
            Intent = WorkIntent.Completed, IsThread = true, Source = ThreadSourceStateValue.NotFound });
        using StubImageBoard provider = new();
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue,
            Path.Combine(directory.Path, "new-default"), TimeSpan.FromMinutes(1), 60, persistSession: false, workStore: work);
        await registry.AddAsync(ThreadUrl);
        WorkResource admitted = Assert.Single(work.LoadResources());
        Assert.Equal(previousRoot, admitted.OutputRoot);
        Assert.Equal(8, admitted.Generation);
        Assert.Equal(ThreadSourceStateValue.Active, admitted.Source);
    }

    [Fact]
    public async Task Last404WaitRemainsWaitingUntilActualDeadlineWithoutFinalRequest()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore store = new();
        ManualWorkTime clock = new();
        WorkResource owner = store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, Intent = WorkIntent.Watching, IsThread = true,
            Source = ThreadSourceStateValue.NotFound, EndObservedAt = clock.GetUtcNow().AddHours(-12).AddMinutes(10) });
        store.CommitMedia(new MediaWork { ResourceUrl = ThreadUrl, Generation = 1, MediaIdentifier = "missing",
            DestinationPath = Path.Combine(directory.Path, "missing.bin"), DownloadUrl = "https://stub.test/media.bin",
            TargetVolume = DownloadVolumeIdentity.Read(directory.Path),
            Status = MediaWorkStatus.Waiting, HttpStatus = 404, Attempts = 1, ConsecutiveNotFound = 1,
            DueAt = clock.GetUtcNow().AddMinutes(15) });
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        ProbeThread thread = new(provider.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        try
        {
            await clock.WaitForTimerAtAsync(TimeSpan.FromMinutes(10));
            clock.Advance(TimeSpan.FromMinutes(9));
            Assert.Equal(MediaWorkStatus.Waiting, store.LoadMedia(ThreadUrl, 1).Single().Status);
            clock.Advance(TimeSpan.FromMinutes(1));
            await TestWait.UntilAsync(() => store.LoadMedia(ThreadUrl, 1).Single().Status == MediaWorkStatus.Expired);
            Assert.Equal(0, requests);
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public async Task AuthorityCommitFailureCannotActivateOrRemoveAWatch()
    {
        using TempDirectory directory = new();
        FailingIntentStore store = new();
        using StubImageBoard provider = new();
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue, directory.Path,
            TimeSpan.FromMinutes(1), 60, workStore: store);
        store.Fail = true;
        await Assert.ThrowsAsync<IOException>(() => registry.AddAsync(ThreadUrl));
        Assert.Empty(registry.Threads);
        Assert.Empty(store.LoadResources());
        store.Fail = false;
        IThread thread = (await registry.AddAsync(ThreadUrl)).Thread!;
        store.Fail = true;
        await Assert.ThrowsAsync<IOException>(() => registry.RemoveThreadAsync(thread));
        Assert.Same(thread, Assert.Single(registry.Threads));
        Assert.Equal(WorkIntent.Watching, Assert.Single(store.LoadResources()).Intent);
        store.Fail = false;
        await registry.RemoveThreadAsync(thread);
        Assert.Empty(registry.Threads);
        Assert.Equal(WorkIntent.Suppressed, Assert.Single(store.LoadResources()).Intent);
    }

    [Fact]
    public async Task FailedCompletionCommitStaysVisibleWithoutSelfTriggeringRetryLoop()
    {
        using TempDirectory directory = new();
        FailingIntentStore store = new() { FailCompletion = true };
        using StubImageBoard provider = new();
        provider.ThreadFactory = uri => new TerminalProbeThread(provider.Board, uri);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue, directory.Path,
            TimeSpan.FromMinutes(1), 60, workStore: store);
        await registry.AddAsync(ThreadUrl);
        await TestWait.UntilAsync(() => registry.GetSnapshot().Warnings.Any(warning => warning.Contains("Completion could not be committed")));
        // The provider's final check notification may arrive after the first failed scan.
        // Stop the provider, allow those finite notifications to drain, then require a stable count.
        await Assert.Single(registry.Threads).StopMonitoringAsync();
        await Task.Delay(50);
        int settledAttempts = Volatile.Read(ref store.CompletionAttempts);
        Assert.InRange(settledAttempts, 1, 4);
        await Task.Delay(100);
        Assert.Equal(settledAttempts, Volatile.Read(ref store.CompletionAttempts));
        Assert.Single(registry.Threads);
        Assert.Equal(WorkIntent.Watching, Assert.Single(store.LoadResources()).Intent);
        Assert.NotNull(Assert.Single(store.LoadResources()).EndObservedAt);
    }

    private sealed class FailingIntentStore : IWorkStateStore
    {
        private readonly MemoryWorkStateStore _inner = new();
        public bool Fail { get; set; }
        public bool FailCompletion { get; set; }
        public int CompletionAttempts;
        public IReadOnlyList<WorkResource> LoadResources() => _inner.LoadResources();
        public IReadOnlyList<MediaWork> LoadMedia(string url, long generation) => _inner.LoadMedia(url, generation);
        public WorkResource CommitIntent(WorkResource resource) => Fail ? throw new IOException("Intent commit failed") : _inner.CommitIntent(resource);
        public WorkResource? CommitEnd(string url, long generation, ThreadSourceStateValue source,
            DateTimeOffset observedAt, string? finalSnapshotJson = null) => _inner.CommitEnd(url, generation, source, observedAt, finalSnapshotJson);
        public WorkResource? CommitState(WorkResource resource)
        {
            if (resource.Intent == WorkIntent.Completed)
            {
                Interlocked.Increment(ref CompletionAttempts);
                if (FailCompletion) throw new IOException("Completion commit failed");
            }
            return _inner.CommitState(resource);
        }
        public bool CommitMedia(MediaWork media) => _inner.CommitMedia(media);
    }

    [Fact]
    public async Task RemovedWatchCannotEndItsReplacementGeneration()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore store = new();
        using StubImageBoard provider = new();
        provider.ThreadFactory = uri => new EndCallbackProbe(provider.Board, uri);
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue, directory.Path,
            TimeSpan.FromMinutes(1), 60, workStore: store);
        EndCallbackProbe old = Assert.IsType<EndCallbackProbe>((await registry.AddAsync(ThreadUrl)).Thread);
        await registry.RemoveThreadAsync(old);
        IThread replacement = (await registry.AddAsync(ThreadUrl)).Thread!;
        await old.PublishLateEndAsync();
        WorkResource state = Assert.Single(store.LoadResources());
        Assert.Equal(3, state.Generation);
        Assert.Equal(ThreadSourceStateValue.Active, state.Source);
        Assert.Null(state.EndObservedAt);
        Assert.Same(replacement, Assert.Single(registry.Threads));
    }

    private sealed class EndCallbackProbe(IBoard board, Uri uri) : ProbeThread(board, uri)
    {
        public Task PublishLateEndAsync() => ObserveSourceEndAsync(ThreadSourceState.NotFound);
    }

    [Fact]
    public async Task WorkAuthorityRestoresTerminalMediaWithoutAnySessionDocument()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore work = new();
        work.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true, Source = ThreadSourceStateValue.NotFound,
            EndObservedAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        work.CommitMedia(new MediaWork { ResourceUrl = ThreadUrl, Generation = 1, MediaIdentifier = "final",
            DestinationPath = Path.Combine(directory.Path, "final.bin"), DownloadUrl = "https://stub.test/media.bin",
            TargetVolume = DownloadVolumeIdentity.Read(directory.Path),
            Status = MediaWorkStatus.Ready, ExpectedSize = 3 });
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        });
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([provider], queue, directory.Path,
            TimeSpan.FromMinutes(1), 60, workStore: work);
        await registry.RestoreAsync();
        await registry.RestoreAsync();
        await TestWait.UntilAsync(() => work.LoadResources().Single().Intent == WorkIntent.Completed);
        Assert.Equal(1, requests);
        Assert.Equal(MediaWorkStatus.Succeeded, work.LoadMedia(ThreadUrl, 1).Single().Status);
    }

    [Theory]
    [InlineData("intent")]
    [InlineData("source")]
    [InlineData("generation")]
    [InlineData("root")]
    [InlineData("url")]
    [InlineData("key")]
    public void CorruptResourcePayloadCannotMasqueradeAsAuthoritativeWork(string corruption)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        WorkResource resource = store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        WorkResource corrupt = corruption switch
        {
            "intent" => resource with { Intent = (WorkIntent)99 },
            "source" => resource with { Source = (ThreadSourceStateValue)99 },
            "generation" => resource with { Generation = -1 },
            "root" => resource with { OutputRoot = "relative" },
            "url" => resource with { Url = "invalid" },
            _ => resource with { Url = "https://stub.test/g/thread/456" }
        };
        ReplacePayload(directory.Path, "work_resources", corrupt);
        Assert.Throws<InvalidDataException>(() => store.LoadResources());
    }

    [Theory]
    [InlineData("status")]
    [InlineData("attempts")]
    [InlineData("notfound")]
    [InlineData("size")]
    [InlineData("http")]
    [InlineData("due")]
    [InlineData("target")]
    [InlineData("url")]
    [InlineData("generation")]
    [InlineData("key")]
    public void CorruptMediaPayloadCannotBecomeAReadyOrCompletedJob(string corruption)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        MediaWork media = new() { ResourceUrl = ThreadUrl, Generation = 1, MediaIdentifier = "media",
            DestinationPath = Path.Combine(directory.Path, "media.bin"), DownloadUrl = "https://stub.test/media.bin" };
        store.CommitMedia(media);
        MediaWork corrupt = corruption switch
        {
            "status" => media with { Status = (MediaWorkStatus)99 },
            "attempts" => media with { Attempts = -1 },
            "notfound" => media with { ConsecutiveNotFound = -1 },
            "size" => media with { ExpectedSize = -1 },
            "http" => media with { HttpStatus = 999 },
            "due" => media with { LastAttemptAt = DateTimeOffset.UtcNow, DueAt = DateTimeOffset.UtcNow.AddHours(-1) },
            "target" => media with { DestinationPath = "relative" },
            "url" => media with { DownloadUrl = "invalid" },
            "generation" => media with { Generation = 2 },
            _ => media with { MediaIdentifier = "other" }
        };
        ReplacePayload(directory.Path, "work_media", corrupt);
        Assert.Throws<InvalidDataException>(() => store.LoadMedia(ThreadUrl, 1));
    }

    private static void ReplacePayload<T>(string directory, string table, T value)
    {
        using SqliteConnection db = new(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(directory, "work-state.sqlite"), Pooling = false }.ToString());
        db.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "UPDATE " + table + " SET payload=$payload";
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task EventOnlyConsumerSeesRestoredVerifiedMediaAfterWorkCacheRefresh()
    {
        using TempDirectory directory = new();
        int requests = 0;
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
        {
            Interlocked.Increment(ref requests);
            throw new InvalidOperationException("Verified media must restore without a network request.");
        });
        string target = Path.Combine(directory.Path, "verified.bin");
        ProbeThread original = new(provider.Board, new Uri(ThreadUrl));
        DownloadItem item = new(new Uri("https://stub.test/media.bin"), target, provider, original, "verified", expectedSize: 3);
        await using (MemoryStream bytes = new([1, 2, 3]))
            await new MediaStore().CommitAsync(item, bytes, CancellationToken.None);
        using RefreshGateStore store = new();
        store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, IsThread = true, Intent = WorkIntent.Watching });
        store.CommitMedia(new MediaWork { ResourceUrl = ThreadUrl, Generation = 1, MediaIdentifier = "verified",
            DestinationPath = target, TargetVolume = DownloadVolumeIdentity.Read(directory.Path),
            DownloadUrl = item.DownloadUri.AbsoluteUri, ExpectedSize = 3, Status = MediaWorkStatus.Ready });
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.SetPaused(true);
        await using Registry registry = new([provider], queue, directory.Path, TimeSpan.FromHours(1), 3600, workStore: store);
        await registry.RestoreAsync();
        TaskCompletionSource<ThreadSnapshot> observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        registry.StateChanged += () =>
        {
            ThreadSnapshot? snapshot = registry.GetSnapshot().Threads.SingleOrDefault();
            if (snapshot is { CompletedMedia: 1, Work.SavedMedia: 1 }) observed.TrySetResult(snapshot);
        };
        try
        {
            queue.SetPaused(false);
            await store.RefreshBlocked.Task.WaitAsync(TestWait.Timeout);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(MediaWorkStatus.Ready, Assert.Single(registry.GetSnapshot().Threads.Single().Work!.Media).Status);
            Assert.False(observed.Task.IsCompleted);
            store.ReleaseRefresh();
            ThreadSnapshot fresh = await observed.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(fresh.Work!.Media).Status);
            Assert.Equal(1, fresh.Work.SavedMedia);
            Assert.Equal(0, Volatile.Read(ref requests));
        }
        finally { store.ReleaseRefresh(); }
    }

    [Theory]
    [InlineData(404, MediaWorkStatus.Waiting)]
    [InlineData(403, MediaWorkStatus.NeedsIntervention)]
    public async Task EventOnlyConsumerSeesMediaFailureAfterWorkCacheRefresh(int status, MediaWorkStatus expected)
    {
        using TempDirectory directory = new();
        using StubImageBoard provider = StubImageBoardFactory.Create((_, _) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        using RefreshGateStore store = new() { GateAfterStatus = expected };
        store.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory.Path,
            Generation = 1, IsThread = true, Intent = WorkIntent.Watching });
        store.CommitMedia(new MediaWork { ResourceUrl = ThreadUrl, Generation = 1, MediaIdentifier = "missing",
            DestinationPath = Path.Combine(directory.Path, "missing.bin"), DownloadUrl = "https://stub.test/media.bin",
            TargetVolume = DownloadVolumeIdentity.Read(directory.Path),
            Status = MediaWorkStatus.Ready });
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.SetPaused(true);
        await using Registry registry = new([provider], queue, directory.Path, TimeSpan.FromHours(1), 3600, workStore: store);
        await registry.RestoreAsync();
        TaskCompletionSource<MediaWork> observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        registry.StateChanged += () =>
        {
            MediaWork? media = registry.GetSnapshot().Threads.SingleOrDefault()?.Work?.Media.SingleOrDefault();
            if (media?.Status == expected) observed.TrySetResult(media);
        };
        try
        {
            queue.SetPaused(false);
            await store.RefreshBlocked.Task.WaitAsync(TestWait.Timeout);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(MediaWorkStatus.Ready, Assert.Single(registry.GetSnapshot().Threads.Single().Work!.Media).Status);
            Assert.False(observed.Task.IsCompleted);
            store.ReleaseRefresh();
            MediaWork failure = await observed.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal(status, failure.HttpStatus);
            Assert.Equal(1, failure.Attempts);
            Assert.NotNull(failure.Failure);
        }
        finally { store.ReleaseRefresh(); }
    }

    private sealed class RefreshGateStore : IWorkStateStore, IDisposable
    {
        private readonly MemoryWorkStateStore _inner = new();
        private readonly ManualResetEventSlim _release = new();
        private int _resultCommitted;
        public MediaWorkStatus GateAfterStatus { get; init; } = MediaWorkStatus.Succeeded;
        public TaskCompletionSource RefreshBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ReleaseRefresh() => _release.Set();
        public IReadOnlyList<WorkResource> LoadResources()
        {
            if (Volatile.Read(ref _resultCommitted) != 0)
                WaitForRefreshRelease();
            return _inner.LoadResources();
        }
        public IReadOnlyList<MediaWork> LoadMedia(string url, long generation)
        {
            IReadOnlyList<MediaWork> media = _inner.LoadMedia(url, generation);
            // A refresh can read resources before the result commits, then read media after it.
            // Hold that copied result too; gating only LoadResources leaves this interleaving open.
            // These fixtures have no immediate retry: 404 waits 15 minutes, while success/403 finish.
            // The worker reads the previous Ready media before committing its result.
            if (media.Any(item => item.Status == GateAfterStatus)) WaitForRefreshRelease();
            return media;
        }
        private void WaitForRefreshRelease()
        {
            RefreshBlocked.TrySetResult();
            if (!_release.Wait(TestWait.Timeout)) throw new TimeoutException("Work cache refresh was not released.");
        }
        public WorkResource CommitIntent(WorkResource resource) => _inner.CommitIntent(resource);
        public WorkResource? CommitEnd(string url, long generation, ThreadSourceStateValue source,
            DateTimeOffset observedAt, string? finalSnapshotJson = null) => _inner.CommitEnd(url, generation, source, observedAt, finalSnapshotJson);
        public WorkResource? CommitState(WorkResource resource) => _inner.CommitState(resource);
        public bool CommitMedia(MediaWork media)
        {
            bool committed = _inner.CommitMedia(media);
            if (committed && media.Status == GateAfterStatus) Volatile.Write(ref _resultCommitted, 1);
            return committed;
        }
        public void Dispose() => _release.Dispose();
    }

    private static void SeedCompletedMissing(WorkStateStore work, string directory)
    {
        work.CommitIntent(new WorkResource { Url = ThreadUrl, OutputRoot = directory,
            Generation = 1, Intent = WorkIntent.Completed, IsThread = true,
            Source = ThreadSourceStateValue.NotFound, EndObservedAt = DateTimeOffset.UtcNow.AddDays(-1) });
        Assert.True(work.CommitMedia(new MediaWork { ResourceUrl = ThreadUrl, Generation = 1,
            MediaIdentifier = "missing", DestinationPath = Path.Combine(directory, "missing.bin"),
            TargetVolume = DownloadVolumeIdentity.Read(directory),
            DownloadUrl = "https://stub.test/media.bin", Status = MediaWorkStatus.Expired,
            HttpStatus = 404, Failure = "Not found", ConsecutiveNotFound = 1 }));
    }

    private sealed class TerminalProbeThread(IBoard board, Uri uri) : ProbeThread(board, uri)
    {
        public override async Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default)
        {
            await ObserveSourceEndAsync(ThreadSourceState.NotFound);
            await CaptureSourceStateAsync(ThreadSourceState.NotFound, cancellationToken);
            await SettleTerminalWorkAsync();
            await base.checkThreadAsync(queue, cancellationToken);
        }
    }

    private sealed class CompletedRetryMonitor(IBoard board, Uri uri) : ProbeThread(board, uri), IThread
    {
        private Task? _settling;
        private int _stopAttempts;
        internal int StopAttempts => Volatile.Read(ref _stopAttempts);
        internal Exception? StartFailure { get; init; }
        internal Func<int, Task>? BeforeStop { get; init; }
        internal bool Drained { get; private set; }

        // Deterministically enter the real terminal callback before the retry is rejected.
        // That callback must acquire the Registry gate even when CapturePending is false.
        void IThread.StartMonitoring(DownloadQueue queue, string outputDirectory, TimeSpan interval)
        {
            _settling = SettleTerminalWorkAsync();
            if (StartFailure is { } failure) throw failure;
        }

        async Task IThread.StopMonitoringAsync()
        {
            int attempt = Interlocked.Increment(ref _stopAttempts);
            await (_settling ?? throw new InvalidOperationException("The terminal monitor was not started.")).WaitAsync(TestWait.Timeout);
            if (BeforeStop is { } beforeStop) await beforeStop(attempt);
            Drained = true;
        }
    }
    private sealed class ManualWorkTime : TimeProvider
    {
        private readonly object _sync = new object();
        private readonly List<ManualTimer> _timers = new List<ManualTimer>();
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (_sync) { return _ticks; } }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + TimeSpan.FromTicks(GetTimestamp());
        public int PendingTimers { get { lock (_sync) { return _timers.Count; } } }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer = new ManualTimer(this, callback, state);
            lock (_sync)
            {
                _timers.Add(timer);
                timer.ChangeLocked(dueTime, period);
            }
            return timer;
        }

        public void Advance(TimeSpan elapsed)
        {
            List<ManualTimer> due;
            lock (_sync)
            {
                _ticks += elapsed.Ticks;
                due = _timers.Where(timer => timer.Due <= _ticks).ToList();
                foreach (ManualTimer timer in due)
                    timer.Due = timer.Period == Timeout.InfiniteTimeSpan ? long.MaxValue : _ticks + timer.Period.Ticks;
            }
            foreach (ManualTimer timer in due) timer.Callback(timer.State);
        }

        public Task WaitForTimerAtAsync(TimeSpan elapsed)
        {
            bool observed = false;
            return TestWait.UntilAsync(() =>
            {
                lock (_sync) { return observed |= _timers.Any(timer => timer.Due == elapsed.Ticks); }
            }, $"No worker timer was scheduled for {elapsed}.");
        }

        private sealed class ManualTimer(ManualWorkTime owner, TimerCallback callback, object? state) : ITimer
        {
            private bool _disposed;
            public TimerCallback Callback { get; } = callback;
            public object? State { get; } = state;
            public long Due { get; set; }
            public TimeSpan Period { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._sync)
                {
                    if (_disposed) return false;
                    ChangeLocked(dueTime, period);
                    return true;
                }
            }
            public void ChangeLocked(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._ticks + dueTime.Ticks;
                Period = period;
            }
            public void Dispose()
            {
                lock (owner._sync) { _disposed = true; owner._timers.Remove(this); }
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
