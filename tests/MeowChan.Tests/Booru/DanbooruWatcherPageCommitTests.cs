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
}
