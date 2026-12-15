using MeowChan.Archive;
using MeowChan.Booru;
using TempDirectory = MeowChan.Tests.TempDirectory;

namespace MeowChan.Tests.Booru;

/// <summary>
/// S3: the watcher host start re-admits pending originals in the background, so a queue that holds admissions back
/// (paused producers, free-space gate) or an unreadable catalog never blocks or fails the start; stop cancels it.
/// </summary>
public sealed partial class BooruOriginalQueueTests
{
    [Fact]
    public async Task RecoveryPublishesToTheFreeRootWhileTheFullRootWaits()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");
        BooruPostClaim firstOnA = Post("74", Bytes(74), cdn);
        BooruPostClaim secondOnA = Post("75", Bytes(75), cdn);
        byte[] bytesB = Bytes(76);
        BooruPostClaim onB = Post("76", bytesB, cdn);
        string currentRoot = rootA;

        await using (Session first = new(directory.Path, cdn, getOutputRoot: () => currentRoot))
        {
            first.Queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
            await first.Queue.SetPausedAsync(true);
            foreach (BooruPostClaim post in new[] { firstOnA, secondOnA })
            {
                BooruOriginalAdmission accepted = await first.Booru.AdmitAsync(post, BooruFindingKind.OneShot)
                    .WaitAsync(TestWait.Timeout);
                Assert.Equal(BooruOriginalAdmissionStatus.Queued, accepted.Status);
            }
            currentRoot = rootB;
            BooruOriginalAdmission acceptedOnB = await first.Booru.AdmitAsync(onB, BooruFindingKind.OneShot)
                .WaitAsync(TestWait.Timeout);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, acceptedOnB.Status);
        }
        Assert.Empty(cdn.Requests);

        await using Session reopened = new(directory.Path, cdn, maxPendingDownloads: 1, outputRoot: rootB);
        IReadOnlyList<BooruPostRecord> pending = reopened.Booru.GetPendingOriginals();
        Assert.Equal(new[] { firstOnA.PostId, secondOnA.PostId, onB.PostId }, pending.Select(post => post.PostId));
        Assert.Equal(new[] { rootA, rootA, rootB }, pending.Select(post => post.OriginalOutputRoot));

        bool IsOnA(string path) => path == rootA || path.StartsWith(rootA + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        reopened.Queue.TargetGate.ProbeOverride = (path, _, _, _) =>
            Task.FromResult<string?>(IsOnA(path) ? "free-space-reserve" : null);
        TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reopened.Queue.TargetGate.Changed += () =>
        {
            if (reopened.Queue.TargetWaitStates.Any(state => IsOnA(state.Path))) blocked.TrySetResult();
        };
        TaskCompletionSource<BooruOriginalDownloadOutcome> published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reopened.Booru.OutcomeChanged += outcome =>
        {
            if (outcome.PostId == onB.PostId && outcome.State == BooruOriginalDownloadState.Linked)
                published.TrySetResult(outcome);
        };

        await using DanbooruWatcherHost host = new(reopened.Catalog, reopened.Booru,
            new FakeDanbooruSearch(TimeProvider.System), startWatchers: false);
        await host.StartAsync().WaitAsync(TestWait.Timeout);
        await blocked.Task.WaitAsync(TestWait.Timeout);
        BooruOriginalDownloadOutcome linked = await published.Task.WaitAsync(TestWait.Timeout);

        string pathB = Path.Combine(rootB, "danbooru", onB.PostId, onB.PostId + ".png");
        Assert.Equal(pathB, linked.LocalPath);
        Assert.Equal(bytesB, File.ReadAllBytes(pathB));
        BooruPostRecord storedB = reopened.Catalog.TryGetPost(onB.Identity)!;
        Assert.Equal(BooruOriginalIntent.Linked, storedB.OriginalIntent);
        Assert.Equal(linked.AssetId, storedB.LocalAssetId);
        Assert.Equal(pathB, storedB.LocalPath);
        Assert.Equal(OriginalUrl(onB.PostId), Assert.Single(cdn.Requests));
        Assert.Equal("free-space-reserve", Assert.Single(reopened.Queue.TargetWaitStates).Reason);
        Assert.False(host.Recovery.IsCompleted);
        Assert.Equal(1, reopened.Booru.ActiveCount);
        Assert.False(reopened.Booru.Snapshot().ContainsKey(secondOnA.PostId));

        BooruOriginalAdmission duplicate = await reopened.Booru.RetryAsync(firstOnA.PostId).WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalAdmissionStatus.AlreadyQueued, duplicate.Status);
        Assert.False(duplicate.Completion.IsCompleted);

        await host.StopAsync().WaitAsync(TestWait.Timeout);
        Assert.Collection(await host.Recovery,
            admission => Assert.Equal(firstOnA.PostId, admission.PostId),
            admission => Assert.Equal(onB.PostId, admission.PostId));
        Assert.Equal(BooruOriginalDownloadState.Interrupted, (await duplicate.Completion.WaitAsync(TestWait.Timeout)).State);
        Assert.Equal(0, reopened.Booru.ActiveCount);
        Assert.Equal(0, reopened.Queue.GetCapacitySnapshot().WaitingAdmission);
        pending = reopened.Booru.GetPendingOriginals();
        Assert.Equal(new[] { firstOnA.PostId, secondOnA.PostId }, pending.Select(post => post.PostId));
        Assert.All(pending, post => Assert.Equal(rootA, post.OriginalOutputRoot));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheHostStartDoesNotWaitForAQueueThatHoldsRecoveryAndItsStopCancelsTheRecovery(bool startWatchers)
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("73", Bytes(73), cdn);
        await using (Session first = new(directory.Path, cdn))
        {
            await first.Queue.SetPausedAsync(true);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, (await first.Booru.AdmitAsync(post, BooruFindingKind.OneShot)).Status);
        }

        await using Session second = new(directory.Path, cdn);
        Assert.Single(second.Booru.GetPendingOriginals());
        // The shared queue now holds every new admission back (as the free-space gate or a profile transition does).
        await second.Queue.SuspendProfileProducersAsync();
        await using DanbooruWatcherHost host = new(second.Catalog, second.Booru,
            new FakeDanbooruSearch(TimeProvider.System), startWatchers: startWatchers);
        await host.StartAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(startWatchers, host.Scheduler.GetSnapshot().Running);
        Assert.Null(host.Scheduler.GetSnapshot().FaultCode);

        // The recovery reached the queue (Queued is raised right before the queue offer) and is parked there.
        await TestWait.UntilAsync(() => second.Booru.Snapshot().TryGetValue("73", out BooruOriginalDownloadOutcome? outcome)
            && outcome.State == BooruOriginalDownloadState.Queued, "recovery parked at the queue");
        Assert.False(host.Recovery.IsCompleted);

        await host.StopAsync().WaitAsync(TestWait.Timeout);
        Assert.True(host.Recovery.IsCompletedSuccessfully);
        // The cancelled recovery still reports what it handed over: the record parked at the queue is interrupted.
        BooruOriginalAdmission parked = Assert.Single(await host.Recovery);
        Assert.Equal("73", parked.PostId);
        Assert.Equal(BooruOriginalDownloadState.Interrupted, (await parked.Completion.WaitAsync(TestWait.Timeout)).State);
        // A stopped recovery is not a cancellation by the user: the request stays pending for the next start.
        Assert.True(Assert.Single(second.Catalog.Read().Posts).HasPendingOriginal);
        Assert.Equal(BooruOriginalDownloadState.Interrupted, second.Booru.Snapshot()["73"].State);
        Assert.Empty(cdn.Requests);
    }

    [Fact]
    public async Task AnUnreadableCatalogNoLongerFailsTheHostStartSoTheLoadFaultStaysVisible()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        await using Session session = new(directory.Path, cdn);
        File.WriteAllText(session.Catalog.FilePath, "{ not json");
        await using DanbooruWatcherHost host = new(session.Catalog, session.Booru, new FakeDanbooruSearch(TimeProvider.System));

        // Before S3 the pending-original scan rethrew the InvalidDataException and the composition dropped the window.
        await host.StartAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal("catalog_unreadable", host.Scheduler.GetSnapshot().FaultCode);
        Assert.Empty(await host.Recovery.WaitAsync(TestWait.Timeout));
    }

    [Fact]
    public async Task AnUnreadableCatalogIsReadAndReportedOnlyOnceAtHostStart()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        await using Session session = new(directory.Path, cdn);
        File.WriteAllText(session.Catalog.FilePath, "{ not json");
        long readsBefore = session.Catalog.Counters.FullReads;
        await using DanbooruWatcherHost host = new(session.Catalog, session.Booru, new FakeDanbooruSearch(TimeProvider.System));

        await host.StartAsync().WaitAsync(TestWait.Timeout);
        Assert.Empty(await host.Recovery.WaitAsync(TestWait.Timeout));

        // The scheduler's load fault is the one report; the recovery does not fail on the same read and log it again.
        Assert.Equal("catalog_unreadable", host.Scheduler.GetSnapshot().FaultCode);
        Assert.Equal(readsBefore + 1, session.Catalog.Counters.FullReads);
    }
}
