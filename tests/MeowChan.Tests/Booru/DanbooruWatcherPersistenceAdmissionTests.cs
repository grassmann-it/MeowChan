using System.Globalization;
using System.IO;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using TempDirectory = MeowChan.Tests.TempDirectory;

namespace MeowChan.Tests.Booru;

/// <summary>Regression coverage for persistence failures at the real watcher queue-admission boundary.</summary>
public sealed class DanbooruWatcherPersistenceAdmissionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task WatcherReportsAnUnsavedRefusalAndReplaysTheWriteOnTheNextCheck()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        await profile.Queue!.StopAllAsync();
        BooruOriginalQueue originals = profile.Originals!;
        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search,
            new DanbooruWatcherQueueAdmission(originals, profile.Catalog), clock,
            new DanbooruWatcherSchedulerOptions { Interval = Interval, CheckStartSpacing = TimeSpan.Zero });
        scheduler.Load();
        string watcherId = scheduler.AddWatcher("cat").Watcher!.WatcherId;
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        originals.OutcomeChanged += outcome =>
        {
            if (outcome.State != BooruOriginalDownloadState.Queued) return;
            profile.Catalog.BeforeAdmittedMutationForTests = _ =>
            {
                profile.Catalog.BeforeAdmittedMutationForTests = null;
                throw new IOException("refusal write failed");
            };
        };
        search.Publish("cat", 101, 100);
        clock.Advance(Interval);
        DanbooruWatcherCheckSummary failed = (await scheduler.RunNextAsync())!;
        Assert.Equal(DanbooruWatcherCheckKind.Failed, failed.Kind);
        Assert.Equal("refusal_pending", failed.Code);
        BooruWatcherRecord stored = Assert.Single(profile.Catalog.Read().Watchers);
        Assert.Equal("refusal_pending", stored.ErrorCode);
        Assert.Equal("100", stored.HighWaterMark);
        Assert.Equal("101", Assert.Single(originals.GetPendingOriginals()).PostId);

        Assert.True(scheduler.Resume(watcherId).Accepted);
        Task<DanbooruWatcherCheckSummary> manual = scheduler.CheckNowAsync(watcherId);
        await scheduler.RunNextAsync();
        Assert.Equal(1, (await manual.WaitAsync(TestWait.Timeout)).NotAdmitted);
        Assert.Equal(BooruOriginalIntent.NotAdmitted, Assert.Single(profile.Catalog.Read().Posts).OriginalIntent);
        Assert.Empty(originals.GetPendingOriginals());
        Assert.Empty(cdn.Requests);
    }

    [Fact]
    public async Task RealQueueAdmissionMapsCatalogRejectionToPersistFailedWithoutAdvancingCursor()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        DownloadQueue queue = profile.Queue!;
        await queue.SetPausedAsync(true);

        SchedulerClock clock = new(T0);
        FakeDanbooruSearch search = new(clock) { ClaimFactory = cdn.Claim };
        search.Publish("cat", 100);
        DanbooruWatcherSchedulerOptions options = new()
        {
            Interval = Interval,
            CheckStartSpacing = TimeSpan.Zero
        };
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search,
            new DanbooruWatcherQueueAdmission(profile.Originals!, profile.Catalog), clock, options);
        scheduler.Load();
        string watcherId = scheduler.AddWatcher("cat").Watcher!.WatcherId;
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        // Arm the catalog failure when the second page is requested. The next write is that page's single
        // commit of findings and write-ahead intents (P-066). Accepted jobs on page one also persist a destination
        // in the queue, so their number of writes cannot identify this boundary. The paused queue never contacts the CDN.
        search.Publish("cat", Enumerable.Range(0, 40).Select(index => (long)(200 - index)).ToArray());
        bool observationRejected = false;
        search.Hold = (_, before, _) =>
        {
            if (before == "181")
            {
                search.Hold = null;
                profile.Catalog.BeforeAdmittedMutationForTests = _ =>
                {
                    profile.Catalog.BeforeAdmittedMutationForTests = null;
                    observationRejected = true;
                    throw new InvalidDataException(BooruCatalogStore.FullMessage);
                };
            }
            return Task.CompletedTask;
        };

        clock.Advance(Interval);
        DanbooruWatcherCheckSummary failed = (await scheduler.RunNextAsync())!;

        Assert.True(observationRejected);
        Assert.Equal(DanbooruWatcherCheckKind.Failed, failed.Kind);
        Assert.Equal("persist_failed", failed.Code);
        Assert.Equal(2, failed.PagesRead);
        Assert.Equal(40, failed.NewPosts); // 20 durable findings, then page two's 20 staged findings whose commit failed.
        Assert.Equal(20, failed.Queued);
        Assert.Equal(0, failed.NotAdmitted);
        Assert.Equal((0, 20, 0), queue.GetCapacitySnapshot());

        BooruCatalogSnapshot afterFailure = profile.Catalog.Read();
        BooruWatcherRecord stored = Assert.Single(afterFailure.Watchers);
        Assert.Equal(watcherId, stored.WatcherId);
        Assert.Equal(DanbooruWatcherState.Error.ToString(), stored.State);
        Assert.Equal("persist_failed", stored.ErrorCode);
        Assert.Equal("200", stored.HighWaterMark);
        Assert.Equal("181", stored.CursorBeforePostId);
        Assert.Equal(2, stored.NextPage);
        Assert.Equal(Enumerable.Range(181, 20).Select(id => id.ToString(CultureInfo.InvariantCulture)),
            afterFailure.Posts.Select(post => post.PostId).Order());
        string volume = Assert.IsType<string>(DownloadVolumeIdentity.Read(profile.OutputRoot));
        Assert.All(afterFailure.Posts, post =>
        {
            Assert.True(post.HasPendingOriginal);
            Assert.Equal(profile.OutputRoot, post.OriginalOutputRoot);
            Assert.Equal(volume, post.OriginalOutputVolume);
            Assert.Equal(watcherId, Assert.Single(post.Findings).WatcherId);
        });
        Assert.Empty(cdn.Requests);

        // A local automatic backoff must not turn the explicit retry into a provider cooldown or block Check Now.
        Assert.True(scheduler.Resume(watcherId).Accepted);
        Task<DanbooruWatcherCheckSummary> manual = scheduler.CheckNowAsync(watcherId);
        DanbooruWatcherCheckSummary manualRun = (await scheduler.RunNextAsync())!;
        DanbooruWatcherCheckSummary manualResult = await manual.WaitAsync(TestWait.Timeout);
        Assert.True(manualRun.Manual);
        Assert.True(manualResult.Manual);
        Assert.Equal(DanbooruWatcherCheckKind.Completed, manualResult.Kind);
        Assert.Equal("181", search.Cursors[3]);
        Assert.Equal(20, manualResult.Queued);
        Assert.Equal((0, 40, 0), queue.GetCapacitySnapshot());
        Assert.Empty(cdn.Requests);
    }
}
