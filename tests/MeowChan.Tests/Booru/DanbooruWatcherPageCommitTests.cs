using System.IO;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using TempDirectory = MeowChan.Tests.TempDirectory;

namespace MeowChan.Tests.Booru;

/// <summary>
/// P-066 at the real queue-admission boundary: one durable observation/intent commit per page, before any queue
/// offer and before the cursor moves.
/// </summary>
public sealed class DanbooruWatcherPageCommitTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task TwentyNewPostsShareOneCommitBeforeTheCursorAndQueueOffers()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        DownloadQueue queue = profile.Queue!;
        await queue.SetPausedAsync(true);
        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search,
            new DanbooruWatcherQueueAdmission(profile.Originals!, profile.Catalog), clock,
            new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        scheduler.AddWatcher("cat");
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        // Record (posts, high-water mark) of every durable document and the queue size at that moment.
        List<(int Posts, int Requested, string? HighWaterMark, int Offered)> writes = new();
        int offered = 0;
        profile.Originals!.OutcomeChanged += outcome =>
        {
            if (outcome.State == BooruOriginalDownloadState.Queued) Interlocked.Increment(ref offered);
        };
        profile.Catalog.AfterAdmittedMutationForTests = _ =>
        {
            JsonNode root = JsonNode.Parse(File.ReadAllBytes(profile.Catalog.FilePath))!;
            JsonArray posts = root["posts"]!.AsArray();
            writes.Add((posts.Count,
                posts.Count(post => post!["originalIntent"]?.GetValue<string>() == nameof(BooruOriginalIntent.Requested)),
                root["watchers"]![0]!["highWaterMark"]?.GetValue<string>(), Volatile.Read(ref offered)));
        };
        search.Publish("cat", Enumerable.Range(101, 20).Select(id => (long)id).Reverse().Append(100).ToArray());
        clock.Advance(Interval);
        DanbooruWatcherCheckSummary checkedPage = (await scheduler.RunNextAsync())!;
        profile.Catalog.AfterAdmittedMutationForTests = null;

        Assert.Equal(DanbooruWatcherCheckKind.Completed, checkedPage.Kind);
        Assert.Equal(20, checkedPage.Queued);
        // The first document that knows any new post knows all 20 with their write-ahead intents, still at the old
        // high-water mark and before the first queue offer.
        var first = writes.First(write => write.Posts > 0);
        Assert.Equal((20, 20, "100", 0), first);
        // No document ever holds only part of the page.
        Assert.All(writes, write => Assert.True(write.Posts is 0 or 20, $"partial page with {write.Posts} posts"));
        Assert.Equal("120", writes[^1].HighWaterMark);
        Assert.Equal(20, writes[^1].Offered);
        Assert.Equal((0, 20, 0), queue.GetCapacitySnapshot());
        Assert.Empty(cdn.Requests);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    public async Task CancellationDoesNotPublishAnUncommittedPageButPreservesConfirmedIntents(
        bool afterCommit, bool stop, bool duringOffer)
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using CancellationTokenSource cancel = new();
        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        await using (SchedulerProfile profile = new(directory.Path, withQueue: true, cdn))
        {
            await profile.Queue!.SetPausedAsync(true);
            DanbooruWatcherQueueAdmission queueAdmission = new(profile.Originals!, profile.Catalog);
            HoldStagedAdmission admission = new(queueAdmission);
            await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search, admission, clock,
                new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
            scheduler.Load();
            string watcherId = scheduler.AddWatcher("cat").Watcher!.WatcherId;
            Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

            search.Publish("cat", 102, 101, 100);
            clock.Advance(Interval);
            if (afterCommit)
            {
                profile.Catalog.WatcherFindingsChanged += _ =>
                {
                    // Run on a different thread to detect either a scheduler-monitor or lease inversion.
                    Task read = Task.Run(() => (scheduler.GetStatus(watcherId), profile.Catalog.Read()));
                    read.WaitAsync(TestWait.Timeout).GetAwaiter().GetResult();
                    if (!duringOffer) cancel.Cancel();
                };
                if (duringOffer)
                    profile.Originals!.OutcomeChanged += outcome =>
                    {
                        if (outcome.State == BooruOriginalDownloadState.Queued) cancel.Cancel();
                    };
            }
            else admission.Hold = true;

            Task<DanbooruWatcherCheckSummary?> running = scheduler.RunNextAsync(cancel.Token);
            Task stopping = Task.CompletedTask;
            try
            {
                if (!afterCommit)
                {
                    await admission.Staged.Task.WaitAsync(TestWait.Timeout);
                    Assert.Empty(profile.Catalog.Read().Posts);
                    // An unrelated writer runs while the first intent is staged. Then CancelRun persists the
                    // watcher's resume state. Neither write may serialize that private intent.
                    profile.Catalog.UpsertPost(cdn.Claim(900), T0);
                    if (stop)
                    {
                        stopping = scheduler.StopAsync();
                        Assert.False(stopping.IsCompleted);
                    }
                    else cancel.Cancel();
                }
            }
            finally { admission.Continue.TrySetResult(); }

            await stopping.WaitAsync(TestWait.Timeout);
            Assert.Equal(DanbooruWatcherCheckKind.Cancelled, (await running.WaitAsync(TestWait.Timeout))!.Kind);
            Assert.Equal((0, 0, 0), profile.Queue.GetCapacitySnapshot());
            Assert.Equal(0, profile.Originals!.ActiveCount);
            Assert.Equal("100", Assert.Single(profile.Catalog.Read().Watchers).HighWaterMark);
        }

        await using SchedulerProfile reopened = new(directory.Path, withQueue: true, cdn);
        await reopened.Queue!.SetPausedAsync(true);
        BooruCatalogSnapshot stored = reopened.Catalog.Read();
        Assert.Equal("100", Assert.Single(stored.Watchers).HighWaterMark);
        Assert.Equal(afterCommit ? new[] { "101", "102" } : new[] { "900" }, stored.Posts.Select(post => post.PostId).Order());
        Assert.Equal(afterCommit ? 2 : 0, stored.Posts.Count(post => post.HasPendingOriginal));
        Assert.Equal(afterCommit ? 2 : 0, (await reopened.Originals!.RecoverPendingAsync()).Count);
        Assert.Equal((0, afterCommit ? 2 : 0, 0), reopened.Queue.GetCapacitySnapshot());
        Assert.Empty(cdn.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneShotDoesNotJoinAPrivateWatcherRequest(bool failCommit)
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        DownloadQueue queue = profile.Queue!;
        BooruOriginalQueue originals = profile.Originals!;
        await queue.SetPausedAsync(true);
        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        HoldStagedAdmission admission = new(new DanbooruWatcherQueueAdmission(originals, profile.Catalog));
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search, admission, clock,
            new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        scheduler.AddWatcher("cat");
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        search.Publish("cat", 101, 100);
        clock.Advance(Interval);
        admission.Hold = true;
        Task<DanbooruWatcherCheckSummary?> running = scheduler.RunNextAsync();
        Task<BooruOriginalAdmission> oneShot;
        try
        {
            await admission.Staged.Task.WaitAsync(TestWait.Timeout);
            Assert.Empty(profile.Catalog.Read().Posts);
            Assert.Equal((0, 0, 0), queue.GetCapacitySnapshot());
            oneShot = originals.AdmitAsync(cdn.Claim(101), BooruFindingKind.OneShot);
            Assert.False(oneShot.IsCompleted);
            Assert.Empty(originals.Snapshot());
            if (failCommit)
            {
                profile.Catalog.BeforeAdmittedMutationForTests = _ =>
                {
                    profile.Catalog.BeforeAdmittedMutationForTests = null;
                    throw new IOException("Fixture page commit failed");
                };
            }
        }
        finally { admission.Continue.TrySetResult(); }

        DanbooruWatcherCheckSummary check = (await running.WaitAsync(TestWait.Timeout))!;
        Assert.Equal(failCommit ? DanbooruWatcherCheckKind.Failed : DanbooruWatcherCheckKind.Completed, check.Kind);
        if (failCommit) Assert.Equal("persist_failed", check.Code);
        Assert.Equal(failCommit ? BooruOriginalAdmissionStatus.Queued : BooruOriginalAdmissionStatus.AlreadyQueued,
            (await oneShot.WaitAsync(TestWait.Timeout)).Status);
        BooruPostRecord post = Assert.Single(profile.Catalog.Read().Posts);
        Assert.Equal(BooruOriginalIntent.Requested, post.OriginalIntent);
        Assert.Contains(post.Findings, finding => finding.Kind == BooruFindingKind.OneShot);
        if (failCommit) Assert.DoesNotContain(post.Findings, finding => finding.Kind == BooruFindingKind.Watcher);
        else Assert.Contains(post.Findings, finding => finding.Kind == BooruFindingKind.Watcher);
        Assert.Equal((0, 1, 0), queue.GetCapacitySnapshot());
        Assert.Empty(cdn.Requests);
    }

    private sealed class HoldStagedAdmission(DanbooruWatcherQueueAdmission inner) : IDanbooruWatcherAdmissionPort
    {
        internal bool Hold { get; set; }
        internal TaskCompletionSource Staged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ObserveAsync(BooruPostClaim post, long stamp, CancellationToken cancellationToken) =>
            inner.ObserveAsync(post, stamp, cancellationToken);

        public Task<DanbooruWatcherAdmissionResult> AdmitAsync(BooruPostClaim post, string watcherId, string query,
            CancellationToken cancellationToken) => inner.AdmitAsync(post, watcherId, query, cancellationToken);

        public async Task<DanbooruWatcherStagedAdmission> StageAsync(BooruPostClaim post, string watcherId, string query,
            long stamp, BooruCatalogPageBatch pageBatch, CancellationToken cancellationToken)
        {
            DanbooruWatcherStagedAdmission staged = await inner.StageAsync(post, watcherId, query, stamp, pageBatch, cancellationToken);
            if (Hold)
            {
                Hold = false;
                Staged.TrySetResult();
                await Continue.Task;
            }
            return staged;
        }
    }

    [Fact]
    public async Task AFailedPageCommitOffersNothingKeepsTheCursorAndReplaysAllPosts()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        DownloadQueue queue = profile.Queue!;
        await queue.SetPausedAsync(true);
        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search,
            new DanbooruWatcherQueueAdmission(profile.Originals!, profile.Catalog), clock,
            new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        string watcherId = scheduler.AddWatcher("cat").Watcher!.WatcherId;
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        // Process end before the commit: the page commit is the first catalog write of the check's admission phase.
        search.Publish("cat", Enumerable.Range(101, 20).Select(id => (long)id).Reverse().Append(100).ToArray());
        search.Hold = (_, _, _) =>
        {
            search.Hold = null;
            profile.Catalog.BeforeAdmittedMutationForTests = _ =>
            {
                profile.Catalog.BeforeAdmittedMutationForTests = null;
                throw new IOException("power loss before the page commit");
            };
            return Task.CompletedTask;
        };
        clock.Advance(Interval);
        DanbooruWatcherCheckSummary failed = (await scheduler.RunNextAsync())!;

        Assert.Equal(DanbooruWatcherCheckKind.Failed, failed.Kind);
        Assert.Equal("persist_failed", failed.Code);
        Assert.Equal(0, failed.Queued);
        BooruCatalogSnapshot afterFailure = profile.Catalog.Read();
        Assert.Empty(afterFailure.Posts);
        Assert.Equal("100", Assert.Single(afterFailure.Watchers).HighWaterMark);
        Assert.Empty(profile.Originals!.GetPendingOriginals());
        Assert.Equal((0, 0, 0), queue.GetCapacitySnapshot());

        // The replay admits every post exactly once.
        Assert.True(scheduler.Resume(watcherId).Accepted);
        Task<DanbooruWatcherCheckSummary> manual = scheduler.CheckNowAsync(watcherId);
        await scheduler.RunNextAsync();
        DanbooruWatcherCheckSummary replayed = await manual.WaitAsync(TestWait.Timeout);
        Assert.Equal(DanbooruWatcherCheckKind.Completed, replayed.Kind);
        Assert.Equal(20, replayed.Queued);
        Assert.Equal(20, profile.Originals.GetPendingOriginals().Count);
        Assert.Equal("120", Assert.Single(profile.Catalog.Read().Watchers).HighWaterMark);
        Assert.Equal((0, 20, 0), queue.GetCapacitySnapshot());
        Assert.Empty(cdn.Requests);
    }

    [Fact]
    public async Task ConcurrentPostMutationDuringPageStagingReplaysCleanlyWithoutPersistFailedOrBackoff()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        DownloadQueue queue = profile.Queue!;
        await queue.SetPausedAsync(true);
        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        HoldStagedAdmission admission = new(new DanbooruWatcherQueueAdmission(profile.Originals!, profile.Catalog));
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search, admission, clock,
            new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        scheduler.AddWatcher("cat");
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        // Post 101 is already requested in the catalog (e.g. from an active download) before the watcher stages the page.
        profile.Catalog.RecordObservation(cdn.Claim(101), T0, BooruFindingKind.OneShot, null, null,
            _ => BooruOriginalIntent.Requested);
        search.Publish("cat", 102, 101, 100);
        clock.Advance(Interval);
        admission.Hold = true;
        Task<DanbooruWatcherCheckSummary?> running = scheduler.RunNextAsync();
        try
        {
            await admission.Staged.Task.WaitAsync(TestWait.Timeout);
            // Concurrent post mutation while the page batch is staged (e.g. a download completing or cancellation).
            profile.Catalog.SetOriginalIntent("danbooru", "101", BooruOriginalIntent.Cancelled);
        }
        finally { admission.Continue.TrySetResult(); }

        DanbooruWatcherCheckSummary conflict = (await running.WaitAsync(TestWait.Timeout))!;
        Assert.Equal(DanbooruWatcherCheckKind.Cancelled, conflict.Kind);
        BooruWatcherRecord watcherAfterConflict = Assert.Single(profile.Catalog.Read().Watchers);
        Assert.Equal(nameof(DanbooruWatcherState.Active), watcherAfterConflict.State);
        Assert.Null(watcherAfterConflict.ErrorCode);
        Assert.Equal("100", watcherAfterConflict.HighWaterMark);
        Assert.Equal(BooruOriginalIntent.Cancelled, profile.Catalog.TryGetPost("danbooru", "101")!.OriginalIntent);

        // No 5-minute persistence backoff was applied: the next automatic turn replays immediately and completes.
        DanbooruWatcherCheckSummary replayed = (await scheduler.RunNextAsync().WaitAsync(TestWait.Timeout))!;
        Assert.Equal(DanbooruWatcherCheckKind.Completed, replayed.Kind);
        Assert.Equal(1, replayed.KeptCancelled);
        Assert.Equal(1, replayed.Queued);
        Assert.Equal("102", Assert.Single(profile.Catalog.Read().Watchers).HighWaterMark);
        Assert.Equal(BooruOriginalIntent.Cancelled, profile.Catalog.TryGetPost("danbooru", "101")!.OriginalIntent);
    }

    [Fact]
    public async Task FailedPageCommitDoesNotLeakUncommittedFinalOutcomesIntoCheckReport()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        DownloadQueue queue = profile.Queue!;
        await queue.SetPausedAsync(true);
        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search,
            new DanbooruWatcherQueueAdmission(profile.Originals!, profile.Catalog), clock,
            new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        scheduler.AddWatcher("cat");
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        // Post 101 is already cancelled (produces an immediate KeptCancelled final outcome during staging).
        profile.Catalog.RecordObservation(cdn.Claim(101), T0, BooruFindingKind.OneShot, null, null,
            _ => BooruOriginalIntent.Cancelled);
        search.Publish("cat", 102, 101, 100);
        search.Hold = (_, _, _) =>
        {
            search.Hold = null;
            profile.Catalog.BeforeAdmittedMutationForTests = _ =>
            {
                profile.Catalog.BeforeAdmittedMutationForTests = null;
                throw new IOException("disk full before page commit");
            };
            return Task.CompletedTask;
        };
        clock.Advance(Interval);
        DanbooruWatcherCheckSummary failed = (await scheduler.RunNextAsync())!;
        Assert.Equal(DanbooruWatcherCheckKind.Failed, failed.Kind);
        Assert.Equal("persist_failed", failed.Code);
        Assert.Equal(0, failed.KeptCancelled);

        BooruWatcherCheckReport report = Assert.IsType<BooruWatcherCheckReport>(
            Assert.Single(BooruWatcherCheckReportStore.ReadCatalog(profile.Catalog).Watchers).LastCheckReport);
        Assert.Equal(DanbooruWatcherCheckKind.Failed, report.Kind);
        Assert.Empty(report.Posts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOnUncommittedStagedPostWaitsForPageBatchAndNeverReportsFalseCancellation(bool failCommit)
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        DownloadQueue queue = profile.Queue!;
        await queue.SetPausedAsync(true);
        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        HoldStagedAdmission admission = new(new DanbooruWatcherQueueAdmission(profile.Originals!, profile.Catalog));
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search, admission, clock,
            new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        scheduler.AddWatcher("cat");
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        search.Publish("cat", 101, 100);
        clock.Advance(Interval);
        admission.Hold = true;
        Task<DanbooruWatcherCheckSummary?> running = scheduler.RunNextAsync();
        Task<bool> cancelTask;
        try
        {
            await admission.Staged.Task.WaitAsync(TestWait.Timeout);
            cancelTask = profile.Originals!.CancelAsync("101");
            Assert.False(cancelTask.IsCompleted);
            if (failCommit)
            {
                profile.Catalog.BeforeAdmittedMutationForTests = _ =>
                {
                    profile.Catalog.BeforeAdmittedMutationForTests = null;
                    throw new IOException("page commit failed");
                };
            }
        }
        finally { admission.Continue.TrySetResult(); }

        await running.WaitAsync(TestWait.Timeout);
        bool cancelled = await cancelTask.WaitAsync(TestWait.Timeout);
        if (failCommit)
        {
            Assert.False(cancelled);
            Assert.Empty(profile.Catalog.Read().Posts);
            // Abandoning an uncommitted staged owner must not pollute Snapshot with Interrupted.
            Assert.Empty(profile.Originals.Snapshot());
        }
        else
        {
            Assert.True(cancelled);
            BooruPostRecord post = Assert.Single(profile.Catalog.Read().Posts);
            Assert.Equal(BooruOriginalIntent.Cancelled, post.OriginalIntent);
        }
    }
}
