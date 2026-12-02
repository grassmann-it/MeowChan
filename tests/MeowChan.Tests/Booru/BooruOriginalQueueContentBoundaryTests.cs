using MeowChan.Archive;
using MeowChan.Booru;
using TempDirectory = MeowChan.Tests.TempDirectory;

namespace MeowChan.Tests.Booru;

public sealed class BooruOriginalQueueAdmissionBoundaryTests
{
    [Fact]
    public async Task StoredBlockedClaimKeepsItsIntentThroughRecoveryAndRetryWithoutNetwork()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        BooruPostClaim post = Rated(cdn.Claim(41), BooruPostClaimRating.Explicit);
        profile.Catalog.RecordObservation(post, DateTimeOffset.UtcNow, BooruFindingKind.OneShot,
            null, null, _ => new BooruOriginalIntentUpdate(BooruOriginalIntent.Requested, AwaitingAdmission: true));
        BooruContentFilter filter = Filter(BooruPostClaimRating.Sensitive);
        BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, profile.OutputRoot, client,
            allowsContent: claim => filter.Evaluate(claim).IsAllowed);

        BooruOriginalAdmission recovered = Assert.Single(await originals.RecoverPendingAsync());
        Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked, recovered.Status);
        Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked, (await originals.RetryAsync("41")).Status);
        Assert.Equal(BooruOriginalIntent.Requested, Assert.Single(profile.Catalog.Read().Posts).OriginalIntent);
        Assert.Empty(cdn.Requests);

        filter = Filter(BooruPostClaimRating.Explicit);
        BooruOriginalAdmission retry = await originals.RetryAsync("41");
        Assert.Equal(BooruOriginalDownloadState.Linked, (await retry.Completion.WaitAsync(TestWait.Timeout)).State);
        Assert.Equal(SchedulerCdn.OriginalUrl("41"), Assert.Single(cdn.Requests));
    }

    [Fact]
    public async Task TighteningTheCeilingAfterQueueAdmissionStopsTheDispatch()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        await using SchedulerProfile profile = new(directory.Path, withQueue: true, cdn);
        BooruPostClaim post = Rated(cdn.Claim(41), BooruPostClaimRating.Explicit);
        BooruContentFilter filter = Filter(BooruPostClaimRating.Explicit);
        BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, profile.OutputRoot, client,
            allowsContent: claim => Volatile.Read(ref filter).Evaluate(claim).IsAllowed);

        await profile.Queue!.SetPausedAsync(true);
        BooruOriginalAdmission queued = await originals.AdmitAsync(post, BooruFindingKind.OneShot);
        Assert.Equal(BooruOriginalAdmissionStatus.Queued, queued.Status);
        Volatile.Write(ref filter, Filter(BooruPostClaimRating.General));
        await profile.Queue.SetPausedAsync(false);

        Assert.Equal(BooruOriginalDownloadState.ContentBlocked, (await queued.Completion.WaitAsync(TestWait.Timeout)).State);
        Assert.Empty(cdn.Requests);
        Assert.Single(originals.GetPendingOriginals());
    }

    [Fact]
    public async Task ContentBoundaryTightenedAtQueuedWindowClearsRequestAndNeverBindsOldRoot()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        BooruPostClaim post = Rated(cdn.Claim(42), BooruPostClaimRating.Explicit);
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");

        await using (SchedulerProfile profile = new(directory.Path, withQueue: true, cdn))
        {
            BooruContentFilter filter = Filter(BooruPostClaimRating.Explicit);
            BooruOriginalQueue originals = new(profile.Queue!, profile.Catalog, rootA, client,
                allowsContent: claim => Volatile.Read(ref filter).Evaluate(claim).IsAllowed);
            BooruPostRecord? duringQueued = null;
            void TightenOnQueued(BooruOriginalDownloadOutcome outcome)
            {
                if (outcome.PostId != "42" || outcome.State != BooruOriginalDownloadState.Queued) return;
                duringQueued = profile.Catalog.TryGetPost("danbooru", "42");
                Volatile.Write(ref filter, Filter(BooruPostClaimRating.General));
            }
            originals.OutcomeChanged += TightenOnQueued;
            BooruOriginalAdmission admission;
            try { admission = await originals.AdmitAsync(post, BooruFindingKind.OneShot); }
            finally { originals.OutcomeChanged -= TightenOnQueued; }

            Assert.NotNull(duringQueued);
            Assert.Equal(BooruOriginalIntent.Requested, duringQueued!.OriginalIntent);
            Assert.Null(duringQueued.OriginalOutputRoot);
            Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked, admission.Status);
            Assert.Equal(BooruOriginalDownloadState.ContentBlocked, (await admission.Completion.WaitAsync(TestWait.Timeout)).State);
            BooruPostRecord stored = Assert.Single(profile.Catalog.Read().Posts);
            Assert.Equal(BooruOriginalIntent.NotAdmitted, stored.OriginalIntent);
            Assert.Null(stored.OriginalOutputRoot);
            Assert.Empty(cdn.Requests);
        }

        await using SchedulerProfile reopened = new(directory.Path, withQueue: true, cdn);
        BooruContentFilter relaxed = Filter(BooruPostClaimRating.Explicit);
        BooruOriginalQueue next = new(reopened.Queue!, reopened.Catalog, rootB, client,
            allowsContent: claim => relaxed.Evaluate(claim).IsAllowed);
        Assert.Empty(await next.RecoverPendingAsync());
        Assert.Empty(cdn.Requests);

        BooruOriginalAdmission reRequested = await next.AdmitAsync(post, BooruFindingKind.OneShot);
        BooruOriginalDownloadOutcome linked = await reRequested.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, linked.State);
        Assert.Equal(Path.Combine(rootB, "danbooru", "42", "42.png"), linked.LocalPath);
        Assert.Equal(rootB, Assert.Single(reopened.Catalog.Read().Posts).OriginalOutputRoot);
        Assert.False(Directory.Exists(rootA));
    }

    [Fact]
    public async Task ContentBoundaryTightenedWhileWaitingForCapacityRejectsAtAdmissionPointWithoutBindingOldRoot()
    {
        using TempDirectory directory = new();
        using SchedulerCdn cdn = new();
        using HttpClient client = new(cdn, disposeHandler: false);
        BooruPostClaim firstPost = Rated(cdn.Claim(43), BooruPostClaimRating.General);
        BooruPostClaim secondPost = Rated(cdn.Claim(44), BooruPostClaimRating.Explicit);
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");

        await using (SchedulerProfile profile = new(directory.Path, withQueue: true, cdn, maxPendingDownloads: 1))
        {
            await profile.Queue!.SetPausedAsync(true);
            BooruContentFilter filter = Filter(BooruPostClaimRating.Explicit);
            BooruOriginalQueue originals = new(profile.Queue, profile.Catalog, rootA, client,
                allowsContent: claim => Volatile.Read(ref filter).Evaluate(claim).IsAllowed);

            BooruOriginalAdmission first = await originals.AdmitAsync(firstPost, BooruFindingKind.OneShot);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, first.Status);

            Task<BooruOriginalAdmission> secondTask = originals.AdmitAsync(secondPost, BooruFindingKind.OneShot);
            DateTimeOffset deadline = DateTimeOffset.UtcNow + TestWait.Timeout;
            while (profile.Queue.GetCapacitySnapshot().WaitingAdmission == 0)
            {
                if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException("Timed out waiting for capacity park.");
                await Task.Delay(10);
            }
            Assert.Null(profile.Catalog.TryGetPost("danbooru", "44")!.OriginalOutputRoot);

            Volatile.Write(ref filter, Filter(BooruPostClaimRating.General));
            await originals.CancelAsync("43").WaitAsync(TestWait.Timeout);
            BooruOriginalAdmission second = await secondTask.WaitAsync(TestWait.Timeout);
            Assert.Equal(BooruOriginalAdmissionStatus.ContentBlocked, second.Status);
            Assert.Equal(BooruOriginalDownloadState.ContentBlocked, (await second.Completion.WaitAsync(TestWait.Timeout)).State);
            BooruPostRecord stored = profile.Catalog.TryGetPost("danbooru", "44")!;
            Assert.Equal(BooruOriginalIntent.NotAdmitted, stored.OriginalIntent);
            Assert.Null(stored.OriginalOutputRoot);
            Assert.Empty(cdn.Requests);
        }

        await using SchedulerProfile reopened = new(directory.Path, withQueue: true, cdn);
        BooruContentFilter relaxed = Filter(BooruPostClaimRating.Explicit);
        BooruOriginalQueue next = new(reopened.Queue!, reopened.Catalog, rootB, client,
            allowsContent: claim => relaxed.Evaluate(claim).IsAllowed);
        Assert.Empty(await next.RecoverPendingAsync());
        Assert.Empty(cdn.Requests);

        BooruOriginalAdmission reRequested = await next.AdmitAsync(secondPost, BooruFindingKind.OneShot);
        BooruOriginalDownloadOutcome linked = await reRequested.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, linked.State);
        Assert.Equal(Path.Combine(rootB, "danbooru", "44", "44.png"), linked.LocalPath);
        Assert.Equal(rootB, reopened.Catalog.TryGetPost("danbooru", "44")!.OriginalOutputRoot);
        Assert.False(Directory.Exists(rootA));
    }

    private static BooruPostClaim Rated(BooruPostClaim claim, BooruPostClaimRating rating) =>
        claim with { Rating = rating, Fields = claim.Fields | BooruPostClaimPresence.Rating };

    private static BooruContentFilter Filter(BooruPostClaimRating rating) => new(1, new(rating, "", []));
}
