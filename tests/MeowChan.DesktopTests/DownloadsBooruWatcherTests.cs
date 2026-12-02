using Avalonia.Controls;
using Avalonia.Automation;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.PluginHost.Secrets;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsBooruWatcherTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FilterDistinguishesUserPauseCheckRetryAndSessionPause()
    {
        BooruWatcherView active = new("w", "sky", BooruWatcherStatus.Active, Now);
        DownloadsWatcherFilter Classify(BooruWatcherStatus status, DateTimeOffset? retry = null,
            bool missingGrant = false, bool sessionPaused = false) =>
            DownloadsWatcherProjection.State(active with { Status = status }, retry, missingGrant, sessionPaused);

        Assert.Equal(DownloadsWatcherFilter.Waiting, Classify(BooruWatcherStatus.Active));
        Assert.Equal(DownloadsWatcherFilter.Waiting, Classify(BooruWatcherStatus.Cooldown));
        Assert.Equal(DownloadsWatcherFilter.Checking, Classify(BooruWatcherStatus.Checking, sessionPaused: true));
        Assert.Equal(DownloadsWatcherFilter.Paused, Classify(BooruWatcherStatus.Paused, Now.AddMinutes(2), missingGrant: true));
        Assert.Equal(DownloadsWatcherFilter.Blocked, Classify(BooruWatcherStatus.Cooldown, Now.AddMinutes(2)));
        Assert.Equal(DownloadsWatcherFilter.Blocked, Classify(BooruWatcherStatus.Error));
        Assert.Equal(DownloadsWatcherFilter.Blocked, Classify(BooruWatcherStatus.Active, missingGrant: true));
        Assert.Equal(DownloadsWatcherFilter.Blocked, Classify(BooruWatcherStatus.Active, sessionPaused: true));
    }

    [Fact]
    public void SchedulerProjectionPreservesRetryAndBlocksAPausedCooldownWithoutClearingItsPause()
    {
        BooruUiHarness harness = new();
        DateTimeOffset now = harness.Clock.GetUtcNow();
        DateTimeOffset retry = now.AddMinutes(5);
        DanbooruWatcherStatus status = new("w", "sky", DanbooruWatcherState.Cooldown, DanbooruWatcherState.Paused,
            DanbooruWatcherActivity.Paused, now, now, null, retry, "provider-throttled", true, false, false, 0, null);
        BooruWatcherView watcher = BooruSchedulerWatcherPort.View(status, retry, stored: null);
        harness.Watchers.Seed(watcher);
        using BooruWatcherListModel model = new(harness.Watchers, harness.Clock);

        Assert.Equal(DownloadsWatcherFilter.Paused, DownloadsWatcherProjection.State(watcher, retry, false, false));
        Assert.Equal(retry, DownloadsWatcherProjection.RetryAt(watcher, now));
        Assert.Equal(BooruWatcherBlock.CoolingDown, model.CheckBlock(new(watcher)));
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(DownloadsWatcherProjection.RetryAt(watcher, harness.Clock.GetUtcNow()));
        Assert.Equal(BooruWatcherBlock.None, model.CheckBlock(new(watcher)));
        Assert.Equal(BooruWatcherStatus.Paused, watcher.Status);
        Assert.Empty(harness.Watchers.Calls);
    }

    [Fact]
    public void AnUnavailableSourceReportsItsRuntimeRetryAndItsStoredAutomaticDueTime()
    {
        DateTimeOffset retry = Now.AddMinutes(3);
        DanbooruWatcherCheckSummary check = new(DanbooruWatcherCheckKind.SourceUnavailable, Now, Now,
            0, 0, 0, 0, 0, 0, 0, "worker_unavailable", retry);
        DanbooruWatcherStatus status = new("w", "sky", DanbooruWatcherState.Active, DanbooruWatcherState.Active,
            DanbooruWatcherActivity.Scheduled, Now, Now, Now.AddHours(1), null, null, true, false, false, 0, check);
        BooruWatcherView watcher = BooruSchedulerWatcherPort.View(status, null, stored: null);

        Assert.Equal(retry, DownloadsWatcherProjection.RetryAt(watcher, Now));
        Assert.Equal(Now.AddHours(1), watcher.NextCheckAt);
        Assert.Null(DownloadsWatcherProjection.RetryAt(watcher, retry));
        Assert.Equal(BooruWatcherStatus.Checking, BooruSchedulerWatcherPort.View(status with
        { Activity = DanbooruWatcherActivity.QueuedForCheck }, null, stored: null).Status);
    }

    [Fact]
    public void AForegroundApprovalAloneDoesNotUnlockGelbooruWatchers()
    {
        BooruAccountStatus foreground = new(BooruAccountState.Ready, BooruAccountGrant.Foreground, false);
        string? Problem(BooruAccountStatus? status, string? failure = null) => DownloadsWatcherProjection.AccountProblem(status, failure);
        Assert.Equal("downloads.watcher.accountRequired", Problem(foreground));
        Assert.Equal("downloads.watcher.accountRequired", Problem(null, "account_required"));
        Assert.Null(Problem(foreground with { Grants = BooruAccountGrant.Watcher }));
        Assert.Null(Problem(foreground with { Grants = BooruAccountGrant.Watcher | BooruAccountGrant.Foreground }));
        Assert.Equal("booru.accounts.locked", Problem(foreground with { State = BooruAccountState.StoreLocked, Grants = BooruAccountGrant.Watcher }));
        Assert.Equal("booru.accounts.rejected", Problem(foreground with { Grants = BooruAccountGrant.Watcher }, "http-403"));
    }

    [Fact]
    public void FindsByExactWatcherAndPostScopeAndCountsAnOriginalOnlyAfterTheLocalLink()
    {
        var first = new DownloadsWatcherKey("danbooru", BooruPostKey.DefaultInstance, "w1");
        var second = first with { WatcherId = "w2" };
        var foreign = first with { SourceId = "aibooru" };
        var otherInstance = first with { InstanceId = "other" };
        BooruPostRecord linked = Post(first, "7", BooruOriginalIntent.Linked, "asset-a", "w1", "w2");
        BooruCatalogSnapshot catalog = new(2, [linked,
            Post(first, "8", BooruOriginalIntent.Requested, null, "w1"),
            Post(first, "9", BooruOriginalIntent.Cancelled, null, "w1"),
            Post(first, "10", BooruOriginalIntent.None, null, "w1"),
            Post(foreign, "7", BooruOriginalIntent.Linked, "asset-b", "w1"),
            Post(otherInstance, "7", BooruOriginalIntent.Linked, "asset-c", "w1"),
            Post(first, "11", BooruOriginalIntent.Linked, "asset-d", "w3")], []);

        DownloadsWatcherFindings details = DownloadsWatcherProjection.Findings(catalog, first)!;
        Assert.Equal((4, 1, 1), (details.Hits, details.Pending, details.Cancelled));
        Assert.Equal(linked.Identity, Assert.Single(details.Originals));
        Assert.Equal(linked.Identity, Assert.Single(DownloadsWatcherProjection.Findings(catalog, second)!.Originals));
        Assert.Equal("aibooru", Assert.Single(DownloadsWatcherProjection.Findings(catalog, foreign)!.Originals).SourceId);
        Assert.Equal("other", Assert.Single(DownloadsWatcherProjection.Findings(catalog, otherInstance)!.Originals).InstanceId);
        Assert.Null(DownloadsWatcherProjection.Findings(null, first));
    }

    [Fact]
    public void DetailsRespectTheCurrentProfileContentRule()
    {
        var watcher = new DownloadsWatcherKey("danbooru", BooruPostKey.DefaultInstance, "w1");
        BooruPostRecord linked = Post(watcher, "7", BooruOriginalIntent.Linked, "asset-a", "w1");
        linked = linked with { Post = linked.Post with { Fields = BooruPostClaimPresence.Rating, Rating = BooruPostClaimRating.Explicit } };
        BooruCatalogSnapshot catalog = new(1, [linked], []);
        var filter = new BooruContentFilter(1, new(BooruPostClaimRating.General, string.Empty, []));
        DownloadsWatcherFindings details = DownloadsWatcherProjection.Findings(catalog, watcher, filter)!;
        Assert.Equal(0, details.Hits);
        Assert.Empty(details.Originals);
    }

    [Fact]
    public async Task ClosingAndReopeningAWorkbenchKeepsTheProfileOwnedWatcherModel()
    {
        BooruUiHarness first = new();
        BooruUiHarness second = new();
        first.Watchers.Seed(BooruUiFixtures.Watcher("same-id", "first profile"));
        second.Watchers.Seed(BooruUiFixtures.Watcher("same-id", "second profile"));
        using BooruWatcherListModel firstList = new(first.Watchers, first.Clock);
        using BooruWatcherListModel secondList = new(second.Watchers, second.Clock);
        using (var workbench = new BooruWorkbenchModel(first.Services, watcherList: _ => firstList))
            Assert.Same(firstList, workbench.Watchers);
        using var reopened = new BooruWorkbenchModel(first.Services, watcherList: _ => firstList);
        using var otherProfile = new BooruWorkbenchModel(second.Services, watcherList: _ => secondList);
        await reopened.InitializeAsync();
        await otherProfile.InitializeAsync();

        Assert.Equal("first profile", Assert.Single(reopened.Watchers.View.Rows).Watcher.Query);
        Assert.Equal("second profile", Assert.Single(otherProfile.Watchers.View.Rows).Watcher.Query);
        Assert.NotSame(reopened.Watchers, otherProfile.Watchers);
    }

    [Fact]
    public void WorkbenchFocusesTheExactWatcherAndDiscardsARetiredNavigation() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness fixture = new();
        fixture.Watchers.Seed(BooruUiFixtures.Watcher("w-first", "same query"), BooruUiFixtures.Watcher("w-target", "same query"));
        BooruUiHarness other = new();
        other.Watchers.Seed(BooruUiFixtures.Watcher("w-target", "other instance"));
        var otherInstance = new FakeBooruSearchPort { InstanceId = "other", ProviderName = "Other Danbooru" };
        var otherService = new BooruWorkbenchServices(otherInstance, other.Queue, other.Watchers, other.Previews, other.Clock);
        using BooruPage page = new(fixture.Services, [fixture.Services, otherService]);
        Window owner = new() { Content = page, Width = 900, Height = 650 };
        try
        {
            owner.Show();
            await page.ActivateAsync();
            owner.UpdateLayout();
            Assert.True(await page.View.ShowWatcherAsync(otherInstance, "w-target", () => true));
            Assert.Equal("other instance", AutomationProperties.GetName(Assert.IsType<Border>(owner.FocusManager!.GetFocusedElement())));
            Assert.True(await page.View.ShowWatcherAsync(fixture.Search, "w-target", () => true));
            Border target = Assert.IsType<Border>(owner.FocusManager.GetFocusedElement());
            Assert.Equal("BooruWatcher:w-target", target.Name);
            Assert.Equal("same query", AutomationProperties.GetName(target));
            bool current = true;
            Task<bool> stale = page.View.ShowWatcherAsync(fixture.Search, "w-first", () => current);
            current = false;
            Assert.False(await stale);
            Assert.NotEqual("BooruWatcher:w-first", (owner.FocusManager.GetFocusedElement() as Control)?.Name);
            Assert.Equal(0, fixture.ProviderRequests);
            Assert.Equal(0, otherInstance.Requests);
        }
        finally { owner.Close(); }
    });

    private static BooruPostRecord Post(DownloadsWatcherKey scope, string id, BooruOriginalIntent intent, string? asset, params string[] watchers) =>
        new(scope.SourceId, id, new BooruPostClaim(scope.SourceId, id, BooruPostClaimPresence.None, InstanceId: scope.InstanceId),
            Now, Now, asset, Findings: watchers.Select(watcher => new BooruFinding(id + watcher,
                BooruFindingKind.Watcher, watcher, "same query", Now)).ToArray(), OriginalIntent: intent, InstanceId: scope.InstanceId);
}
