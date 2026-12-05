using MeowChan.Archive;
using MeowChan.Booru;
using TempDirectory = MeowChan.Tests.TempDirectory;

namespace MeowChan.Tests.Booru;

public sealed class BooruWatcherContentBoundaryTests
{
    [Theory]
    [InlineData((int)BooruPostClaimPresence.IsDeleted)]
    [InlineData((int)BooruPostClaimPresence.IsBanned)]
    [InlineData((int)BooruPostClaimPresence.Media)]
    public async Task WatcherBaselineWithdrawsAPreviouslyQueuedOriginal(int field)
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        SchedulerClock clock = new(DateTimeOffset.UnixEpoch);
        BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, profile.OutputRoot, client);
        await profile.Queue!.SetPausedAsync(true);
        var original = cdn.Claim(42);
        var pending = await originals.AdmitAsync(original, BooruFindingKind.Search, query: "cat");
        var fields = (BooruPostClaimPresence)field;
        BooruPostClaim withdrawn = new(original.SourceId, original.PostId, fields,
            IsDeleted: fields == BooruPostClaimPresence.IsDeleted, IsBanned: fields == BooruPostClaimPresence.IsBanned);
        FakeDanbooruSearch search = new(clock);
        search.Next((_, _) => new DanbooruWatcherSearchSnapshot("cat", null, [withdrawn], true));
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search,
            new DanbooruWatcherQueueAdmission(originals, profile.Catalog), clock);
        scheduler.Load();
        Assert.True(scheduler.AddWatcher("cat").Accepted);
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);
        await profile.Queue.SetPausedAsync(false);
        await pending.Completion.WaitAsync(TestWait.Timeout);
        var stored = profile.Catalog.TryGetPost(original.Identity)!;
        Assert.True(stored.OriginalWasWithdrawn);
        Assert.Equal(BooruOriginalIntent.Unavailable, stored.OriginalIntent);
        Assert.Null(stored.LocalAssetId);
        Assert.Empty(cdn.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WatcherPageAndForegroundObservationProtectAPausedOriginal(bool olderWatcherPage)
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        SchedulerClock clock = new(DateTimeOffset.UnixEpoch);
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.General, "blocked_tag", []));
        BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, profile.OutputRoot, client,
            allowsContent: post => filter.Evaluate(post).IsAllowed);
        FakeDanbooruSearch search = new(clock);
        DanbooruWatcherSchedulerOptions options = new() { CheckStartSpacing = TimeSpan.Zero };
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search,
            new DanbooruWatcherQueueAdmission(originals, profile.Catalog), clock, options);
        scheduler.Load();
        Assert.True(scheduler.AddWatcher("cat").Accepted);
        search.Publish("cat", 41);
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        BooruPostClaim post = cdn.Claim(42);
        post = post with { Fields = post.Fields | BooruPostClaimPresence.Rating, Rating = BooruPostClaimRating.General };
        await profile.Queue!.SetPausedAsync(true);
        var pending = await originals.AdmitAsync(post, BooruFindingKind.Search, query: "cat");
        Assert.Equal(BooruOriginalAdmissionStatus.Queued, pending.Status);

        BooruPostClaim watcher = olderWatcherPage ? post : post with { Tags = [new("blocked_tag", BooruPostClaimTagCategory.General)] };
        DanbooruWatcherSearchSnapshot page = new("cat", null, [watcher], true);
        if (olderWatcherPage)
            await originals.ObserveContentAsync(post with { Rating = BooruPostClaimRating.Explicit },
                BooruObservationClock.Next(), default);
        search.Next((_, _) => page);
        clock.Advance(options.Interval);
        Assert.Equal(1, (await scheduler.RunNextAsync())!.HiddenCount);
        await profile.Queue.SetPausedAsync(false);
        Assert.Equal(BooruOriginalDownloadState.ContentBlocked, (await pending.Completion.WaitAsync(TestWait.Timeout)).State);
        Assert.Empty(cdn.Requests);
        Assert.Null(profile.Catalog.TryGetPost(post.Identity)!.LocalAssetId);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task InterruptedPageObservesLaterPendingPostBeforeAdmission(bool cancel, bool cancelAtReceipt)
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        SchedulerClock clock = new(DateTimeOffset.UnixEpoch);
        BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, profile.OutputRoot, client,
            allowsContent: post => post.Rating == BooruPostClaimRating.General);
        var original = cdn.Claim(42);
        original = original with { Fields = original.Fields | BooruPostClaimPresence.Rating, Rating = BooruPostClaimRating.General };
        await profile.Queue!.SetPausedAsync(true);
        var pending = await originals.AdmitAsync(original, BooruFindingKind.Search, query: "cat");
        using CancellationTokenSource stop = new();
        var admission = new InterruptedObservation(new DanbooruWatcherQueueAdmission(originals, profile.Catalog),
            () =>
            {
                Assert.Equal(BooruPostClaimRating.Explicit, Assert.Single(profile.Catalog.ObservationsInProgress(original.Identity)).Rating);
                if (cancel) stop.Cancel();
                else throw new BooruCatalogPersistenceException(new IOException("First observation failed"));
            });
        FakeDanbooruSearch search = new(clock);
        search.Next((_, _) =>
        {
            if (cancelAtReceipt) stop.Cancel();
            return new DanbooruWatcherSearchSnapshot("cat", null, [cdn.Claim(43), original with { Rating = BooruPostClaimRating.Explicit }], true);
        });
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search, admission, clock);
        scheduler.Load();
        Assert.True(scheduler.AddWatcher("cat").Accepted);
        var stopped = await scheduler.RunNextAsync(stop.Token);
        Assert.Equal(cancel ? DanbooruWatcherCheckKind.Cancelled : DanbooruWatcherCheckKind.Failed, stopped!.Kind);
        Assert.Equal(BooruPostClaimRating.Explicit, profile.Catalog.TryGetPost(original.Identity)!.Post.Rating);
        await profile.Queue.SetPausedAsync(false);
        Assert.Equal(BooruOriginalDownloadState.ContentBlocked, (await pending.Completion.WaitAsync(TestWait.Timeout)).State);
        Assert.Empty(cdn.Requests);
        Assert.Null(profile.Catalog.TryGetPost(original.Identity)!.LocalAssetId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OriginalStartingDuringPageProcessingUsesTheIncomingRating(bool restricted)
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, profile.OutputRoot, client,
            allowsContent: post => post.Rating == BooruPostClaimRating.General);
        var original = cdn.Claim(42);
        original = original with { Fields = original.Fields | BooruPostClaimPresence.Rating, Rating = BooruPostClaimRating.General };
        await profile.Queue!.SetPausedAsync(true);
        var pending = await originals.AdmitAsync(original, BooruFindingKind.Search, query: "cat");
        var incoming = original with { Rating = restricted ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General };
        var rules = new BooruContentFilter(1, new(BooruPostClaimRating.General, "", []));
        var displayed = profile.Catalog.Read() with { PresentationFilter = rules };
        Assert.NotNull(displayed.VisiblePost(original.Identity));
        using (profile.Catalog.HoldObservedPage([incoming]))
        {
            Assert.Equal(restricted, displayed.VisiblePost(original.Identity) is null);
            await profile.Queue.SetPausedAsync(false);
            var outcome = await pending.Completion.WaitAsync(TestWait.Timeout);
            Assert.Equal(restricted ? BooruOriginalDownloadState.ContentBlocked : BooruOriginalDownloadState.Linked, outcome.State);
        }
        Assert.Equal(restricted ? 0 : 1, cdn.Requests.Count);
        Assert.Equal(restricted, profile.Catalog.TryGetPost(original.Identity)!.LocalAssetId is null);
    }

    private sealed class InterruptedObservation(DanbooruWatcherQueueAdmission admission, Action interrupt) : IDanbooruWatcherAdmissionPort
    {
        public Task ObserveAsync(BooruPostClaim post, long stamp, CancellationToken token)
        {
            if (post.PostId == "43") interrupt();
            return admission.ObserveAsync(post, stamp, token);
        }

        public Task<DanbooruWatcherAdmissionResult> AdmitAsync(BooruPostClaim post, string watcherId, string query,
            CancellationToken token) => throw new InvalidOperationException("Interrupted page admitted a finding.");
    }

    [Fact]
    public async Task CancellationAfterAHiddenClaimReplaysTheRestOfThePage()
    {
        using TempDirectory directory = new();
        await using SchedulerProfile profile = new(directory.Path);
        SchedulerClock clock = new(new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero));
        DanbooruWatcherSchedulerOptions options = new() { CheckStartSpacing = TimeSpan.Zero };
        FakeDanbooruSearch search = new(clock);
        using CancellationTokenSource cancel = new();
        CancellingAdmission admission = new(cancel.Cancel);
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search, admission, clock, options);
        scheduler.Load();
        Assert.True(scheduler.AddWatcher("cat").Accepted);
        search.Publish("cat", 41);
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        clock.Advance(options.Interval);
        search.Publish("cat", 43, 42, 41);
        DanbooruWatcherCheckSummary stopped = (await scheduler.RunNextAsync(cancel.Token))!;
        Assert.Equal(DanbooruWatcherCheckKind.Cancelled, stopped.Kind);
        Assert.Empty(admission.Delivered);
        Assert.Equal("41", Assert.Single(profile.Catalog.Read().Watchers).HighWaterMark);

        DanbooruWatcherCheckSummary replayed = (await scheduler.RunNextAsync())!;
        Assert.Equal(DanbooruWatcherCheckKind.Completed, replayed.Kind);
        Assert.Equal(1, replayed.HiddenCount);
        Assert.Equal("43", Assert.Single(admission.Delivered));
    }

    private sealed class CancellingAdmission(Action cancel) : IDanbooruWatcherAdmissionPort
    {
        internal List<string> Delivered { get; } = new();

        public Task<DanbooruWatcherAdmissionResult> AdmitAsync(BooruPostClaim post, string watcherId, string query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (post.PostId == "42")
            {
                cancel();
                return Task.FromResult(DanbooruWatcherAdmissionResult.ContentBlocked);
            }
            Delivered.Add(post.PostId);
            return Task.FromResult(DanbooruWatcherAdmissionResult.Queued);
        }
    }

    [Fact]
    public async Task HiddenClaimsAreCountedAndTheNextCycleStillAdmitsAllowedPosts()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        SchedulerClock clock = new(new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero));
        DanbooruWatcherSchedulerOptions options = new() { CheckStartSpacing = TimeSpan.Zero };
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.Sensitive, "blocked_tag", []));
        BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, profile.OutputRoot, client,
            allowsContent: claim => filter.Evaluate(claim).IsAllowed);
        FakeDanbooruSearch search = new(clock)
        {
            ClaimFactory = id =>
            {
                BooruPostClaim post = cdn.Claim(id);
                return post with
                {
                    Fields = post.Fields | BooruPostClaimPresence.Rating,
                    Rating = id == 42 ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General,
                    Tags = id == 43 ? [new("blocked_tag", BooruPostClaimTagCategory.General)] : post.Tags
                };
            }
        };
        await using DanbooruWatcherScheduler scheduler = new(profile.Catalog, search,
            new DanbooruWatcherQueueAdmission(originals, profile.Catalog, clock), clock, options);
        scheduler.Load();
        Assert.True(scheduler.AddWatcher("cat").Accepted);
        search.Publish("cat", 41);
        Assert.Equal(DanbooruWatcherCheckKind.BaselineEstablished, (await scheduler.RunNextAsync())!.Kind);

        clock.Advance(options.Interval);
        search.Publish("cat", 43, 42, 41);
        DanbooruWatcherCheckSummary blocked = (await scheduler.RunNextAsync())!;
        Assert.Equal(DanbooruWatcherCheckKind.Completed, blocked.Kind);
        Assert.Equal(2, blocked.HiddenCount);
        Assert.Equal(0, blocked.Queued);
        Assert.Empty(profile.Catalog.Read().Posts);
        Assert.Empty(cdn.Requests);

        clock.Advance(options.Interval);
        search.Publish("cat", 44, 43, 42, 41);
        DanbooruWatcherCheckSummary next = (await scheduler.RunNextAsync())!;
        Assert.Equal(0, next.HiddenCount);
        Assert.Equal(1, next.Queued);
        await TestWait.UntilAsync(() => profile.Catalog.Read().Posts.SingleOrDefault()?.LocalAssetId != null);
        Assert.Equal(SchedulerCdn.OriginalUrl("44"), Assert.Single(cdn.Requests));
    }

    [Fact]
    public async Task AllowsResultContentEnforcesInSessionEvidenceStoredCatalogAndCachedTabClaims()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.Sensitive, "blocked_tag", []));
        BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, profile.OutputRoot, client,
            allowsContent: claim => filter.Evaluate(claim).IsAllowed);

        BooruPostClaim cleanStored = new("danbooru", "42",
            BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General, RawRating: "g",
            Tags: [new("cat", BooruPostClaimTagCategory.General)]);
        profile.Catalog.UpsertPost(cleanStored, DateTimeOffset.UnixEpoch);

        long beforeUpgrade = BooruObservationClock.Next();
        long upgradeStamp = BooruObservationClock.Next();
        await originals.ObserveContentAsync(cleanStored with { Rating = BooruPostClaimRating.Explicit, RawRating = "e" },
            upgradeStamp, default);

        // Stale stored snapshot (still General) must not overwrite the newer in-session Explicit observation.
        Assert.False(originals.AllowsResultContent(cleanStored, beforeUpgrade, cleanStored, out _));

        // A genuinely fresher provider observation (stamp > upgradeStamp) can supersede the older rating.
        long fresherDowngrade = BooruObservationClock.Next();
        Assert.True(originals.AllowsResultContent(cleanStored, fresherDowngrade, cleanStored, out _));

        // In-session blacklisted tag must not be overwritten by a stale stored snapshot with clean tags.
        BooruPostClaim blacklistedTag = cleanStored with
        {
            PostId = "43",
            Tags = [new("blocked_tag", BooruPostClaimTagCategory.General)]
        };
        BooruPostClaim clean43 = cleanStored with { PostId = "43" };
        profile.Catalog.UpsertPost(clean43, DateTimeOffset.UnixEpoch);
        long beforeTag = BooruObservationClock.Next();
        await originals.ObserveContentAsync(blacklistedTag, BooruObservationClock.Next(), default);
        Assert.False(originals.AllowsResultContent(clean43, beforeTag, clean43, out _));

        // Restored cached tab row (stamp == 0) carrying a blacklisted tag must not be laundered by older clean stored tags.
        BooruPostClaim clean44 = cleanStored with { PostId = "44" };
        BooruPostClaim cachedBlacklisted44 = clean44 with
        {
            Tags = [new("blocked_tag", BooruPostClaimTagCategory.General)]
        };
        profile.Catalog.UpsertPost(clean44, DateTimeOffset.UnixEpoch);
        Assert.False(originals.AllowsResultContent(cachedBlacklisted44, stamp: 0, clean44, out _));

        // Out-of-band direct catalog rating upgrade still blocks an older in-session General observation.
        BooruPostClaim clean45 = cleanStored with { PostId = "45" };
        long seen45 = BooruObservationClock.Next();
        await originals.ObserveContentAsync(clean45, seen45, default);
        BooruPostClaim explicit45 = clean45 with { Rating = BooruPostClaimRating.Explicit, RawRating = "e" };
        profile.Catalog.UpsertPost(explicit45, DateTimeOffset.UnixEpoch.AddSeconds(1));
        Assert.False(originals.AllowsResultContent(clean45, seen45, explicit45, out _));
    }
}
