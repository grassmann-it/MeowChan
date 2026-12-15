using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Persistence;
using TempDirectory = MeowChan.Tests.TempDirectory;

namespace MeowChan.Tests.Booru;

public sealed partial class BooruOriginalQueueTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task UnidentifiedTargetWaitsUntilItCanBindVolume(bool watcher, bool recover)
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("139", Bytes(139), cdn);
        await using Session session = new(directory.Path, cdn);
        session.Queue.UpdateMinimumFreeSpaceBytes(0);
        await session.Queue.SetPausedAsync(true);
        string target = Path.Combine(session.OutputRoot, "danbooru", post.PostId);
        string volume = Assert.IsType<string>(DownloadVolumeIdentity.Read(target));
        bool available = false;
        session.Queue.TargetGate.VolumeOverride = _ => Volatile.Read(ref available) ? volume : null;
        TaskCompletionSource unavailable = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Queue.TargetGate.Changed += () =>
        {
            if (session.Queue.TargetWaitStates.Any(state => state.Path == target && state.Reason == "target-unavailable"))
                unavailable.TrySetResult();
        };
        if (recover)
            session.Catalog.RecordObservation(post, DateTimeOffset.UtcNow, BooruFindingKind.OneShot, null, null,
                _ => new BooruOriginalIntentUpdate(BooruOriginalIntent.Requested, AwaitingAdmission: true));

        Task admission = AdmitAsync();
        await unavailable.Task.WaitAsync(TestWait.Timeout);
        Assert.False(admission.IsCompleted);
        BooruPostRecord pending = session.Catalog.TryGetPost(post.Identity)!;
        Assert.Equal(BooruOriginalIntent.Requested, pending.OriginalIntent);
        Assert.True(pending.OriginalAwaitingAdmission);
        Assert.Null(pending.OriginalOutputRoot);
        Assert.Null(pending.OriginalOutputVolume);
        Assert.Equal(0, session.Queue.GetCapacitySnapshot().Pending);
        Assert.Empty(cdn.Requests);

        Volatile.Write(ref available, true);
        await session.Queue.CheckTargetsAsync().WaitAsync(TestWait.Timeout);
        await admission.WaitAsync(TestWait.Timeout);
        BooruPostRecord bound = session.Catalog.TryGetPost(post.Identity)!;
        Assert.Equal(session.OutputRoot, bound.OriginalOutputRoot);
        Assert.Equal(volume, bound.OriginalOutputVolume);
        Assert.False(bound.OriginalAwaitingAdmission);
        await session.Queue.SetPausedAsync(false);
        await WaitUntilAsync(() => session.Catalog.TryGetPost(post.Identity)!.OriginalIntent == BooruOriginalIntent.Linked);
        Assert.Equal(OriginalUrl(post.PostId), Assert.Single(cdn.Requests));

        async Task AdmitAsync()
        {
            if (watcher)
            {
                DanbooruWatcherQueueAdmission adapter = new(session.Booru, session.Catalog);
                Assert.Equal(DanbooruWatcherAdmissionResult.Queued, await adapter.AdmitAsync(post, "w-volume", "cat", default));
            }
            else
            {
                BooruOriginalAdmission accepted = recover ? Assert.Single(await session.Booru.RecoverPendingAsync())
                    : await session.Booru.AdmitAsync(post, BooruFindingKind.OneShot);
                Assert.Equal(BooruOriginalAdmissionStatus.Queued, accepted.Status);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitingFirstOfferRechecksSwitchedTargetBeforeCapacityReturns(bool watcher)
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");
        string currentRoot = rootA;
        Action? afterRootRead = null;
        string GetOutputRoot()
        {
            string root = Volatile.Read(ref currentRoot);
            Interlocked.Exchange(ref afterRootRead, null)?.Invoke();
            return root;
        }

        BooruPostClaim blocker = Post("131", Bytes(131), cdn);
        BooruPostClaim post = Post("132", Bytes(132), cdn);
        await using (Session first = new(directory.Path, cdn, maxPendingDownloads: 1,
            getOutputRoot: GetOutputRoot))
        {
            first.Queue.UpdateMinimumFreeSpaceBytes(0);
            await first.Queue.SetPausedAsync(true);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued,
                (await first.Booru.AdmitAsync(blocker, BooruFindingKind.OneShot).WaitAsync(TestWait.Timeout)).Status);
            TaskCompletionSource checkedB = new(TaskCreationOptions.RunContinuationsAsynchronously);
            string targetA = Path.Combine(rootA, "danbooru", "132", "132.png");
            string targetB = Path.Combine(rootB, "danbooru", "132", "132.png");
            first.Queue.BeforeFinalAdmission = item =>
            {
                if (item.DestinationPath == targetA)
                {
                    // The next read is the selected waiter's target check after capturing the capacity
                    // signal. Return the captured A, but publish and pulse B before the signal is refreshed.
                    Volatile.Write(ref afterRootRead, () =>
                    {
                        Volatile.Write(ref currentRoot, rootB);
                        first.Queue.NotifyAdmissionTargetsChanged();
                    });
                }
                if (item.DestinationPath == targetB) checkedB.TrySetResult();
                return Task.CompletedTask;
            };
            Task<BooruOriginalAdmission> waiting = first.Booru.AdmitAsync(post,
                watcher ? BooruFindingKind.Watcher : BooruFindingKind.OneShot,
                watcher ? "w-switch" : null, watcher ? "cat" : null);

            // B must be probed while the queue is still paused and full; freeing capacity would hide a lost pulse.
            await checkedB.Task.WaitAsync(TestWait.Timeout);
            Assert.Equal((0, 1, 1), first.Queue.GetCapacitySnapshot());
            Assert.False(waiting.IsCompleted);
            Assert.Null(first.Catalog.TryGetPost(post.Identity)!.OriginalOutputRoot);
            Assert.Equal(rootA, first.Catalog.TryGetPost(blocker.Identity)!.OriginalOutputRoot);
            Assert.True(await first.Booru.CancelAsync(blocker.PostId).WaitAsync(TestWait.Timeout));
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, (await waiting.WaitAsync(TestWait.Timeout)).Status);
            BooruPostRecord bound = first.Catalog.TryGetPost(post.Identity)!;
            Assert.Equal(rootB, bound.OriginalOutputRoot);
            Assert.NotNull(bound.OriginalOutputVolume);
            Assert.False(bound.OriginalAwaitingAdmission);
            Assert.Empty(cdn.Requests);
        }

        await using Session reopened = new(directory.Path, cdn, outputRoot: rootA);
        BooruOriginalAdmission recovered = Assert.Single(await reopened.Booru.RecoverPendingAsync().WaitAsync(TestWait.Timeout));
        BooruOriginalDownloadOutcome result = await recovered.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, result.State);
        Assert.Equal(Path.Combine(rootB, "danbooru", "132", "132.png"), result.LocalPath);
        Assert.False(Directory.Exists(rootA));
        Assert.Equal(OriginalUrl(post.PostId), Assert.Single(cdn.Requests));
    }

    [Fact]
    public async Task RestartDoesNotPublishToTheExposedParentFilesystem()
    {
        // A symlink to a different mounted filesystem models the same volume change as
        // unmounting A, without mount permissions or writing any test data to /dev/shm.
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return;
        using TempDirectory directory = new();
        string? volumeA = DownloadVolumeIdentity.Read("/dev/shm");
        Assert.NotNull(volumeA);
        if (volumeA == DownloadVolumeIdentity.Read(directory.Path)) return;
        using FakeCdn cdn = new();
        string rootA = Path.Combine(directory.Path, "mounted-a");
        string rootB = Path.Combine(directory.Path, "media-b");
        BooruPostClaim onA = Post("137", Bytes(137), cdn);
        BooruPostClaim onB = Post("138", Bytes(138), cdn);
        string currentRoot = rootA;
        Directory.CreateSymbolicLink(rootA, "/dev/shm");
        await using (Session first = new(directory.Path, cdn, getOutputRoot: () => currentRoot))
        {
            first.Queue.UpdateMinimumFreeSpaceBytes(0);
            await first.Queue.SetPausedAsync(true);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued,
                (await first.Booru.AdmitAsync(onA, BooruFindingKind.OneShot).WaitAsync(TestWait.Timeout)).Status);
            Assert.Equal(volumeA, first.Catalog.TryGetPost(onA.Identity)!.OriginalOutputVolume);
            currentRoot = rootB;
            Assert.Equal(BooruOriginalAdmissionStatus.Queued,
                (await first.Booru.AdmitAsync(onB, BooruFindingKind.OneShot).WaitAsync(TestWait.Timeout)).Status);
        }
        Directory.Delete(rootA);
        Directory.CreateDirectory(rootA);

        await using Session reopened = new(directory.Path, cdn, outputRoot: rootB);
        reopened.Queue.UpdateMinimumFreeSpaceBytes(0);
        using CancellationTokenSource recoveryStop = new();
        Task<IReadOnlyList<BooruOriginalAdmission>> recovery = reopened.Booru.RecoverPendingAsync(recoveryStop.Token);
        try
        {
            string directoryA = Path.Combine(rootA, "danbooru", onA.PostId);
            await WaitUntilAsync(() => reopened.Queue.TargetWaitStates.Any(state =>
                state.Path == directoryA && state.Reason == "target-unavailable"));
            await WaitUntilAsync(() => reopened.Catalog.TryGetPost(onB.Identity)!.OriginalIntent == BooruOriginalIntent.Linked);
            Assert.Equal(OriginalUrl(onB.PostId), Assert.Single(cdn.Requests));
            Assert.Empty(Directory.EnumerateFileSystemEntries(rootA));
            Assert.False(recovery.IsCompleted);
        }
        finally
        {
            recoveryStop.Cancel();
            await recovery.WaitAsync(TestWait.Timeout);
        }
        BooruPostRecord pending = Assert.Single(reopened.Booru.GetPendingOriginals());
        Assert.Equal(rootA, pending.OriginalOutputRoot);
        Assert.Equal(volumeA, pending.OriginalOutputVolume);
    }

    [Fact]
    public async Task CancelWhileWaitingForCapacityLeavesRootUnboundAndSubsequentRequestUsesB()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim blocker = Post("131", Bytes(131), cdn);
        BooruPostClaim waiter = Post("132", Bytes(132), cdn);
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");

        await using (Session first = new(directory.Path, cdn, maxPendingDownloads: 1, outputRoot: rootA))
        {
            await first.Queue.SetPausedAsync(true);
            BooruOriginalAdmission admitted = await first.Booru.AdmitAsync(blocker, BooruFindingKind.OneShot);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, admitted.Status);
            Assert.Equal(rootA, first.Catalog.TryGetPost("danbooru", "131")!.OriginalOutputRoot);

            TaskCompletionSource queuedSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnOutcome(BooruOriginalDownloadOutcome outcome)
            {
                if (outcome.PostId == "132" && outcome.State == BooruOriginalDownloadState.Queued)
                    queuedSeen.TrySetResult();
            }
            first.Booru.OutcomeChanged += OnOutcome;
            Task<BooruOriginalAdmission> waiting = first.Booru.AdmitAsync(waiter, BooruFindingKind.OneShot);
            await queuedSeen.Task.WaitAsync(TestWait.Timeout);
            await WaitUntilAsync(() => first.Queue.GetCapacitySnapshot().WaitingAdmission == 1);
            first.Booru.OutcomeChanged -= OnOutcome;

            // Waiting for capacity has not passed TryCommitAdmission, so OriginalOutputRoot stays null.
            BooruPostRecord waitingRecord = first.Catalog.TryGetPost("danbooru", "132")!;
            Assert.Equal(BooruOriginalIntent.Requested, waitingRecord.OriginalIntent);
            Assert.Null(waitingRecord.OriginalOutputRoot);

            Assert.True(await first.Booru.CancelAsync("132").WaitAsync(TestWait.Timeout));
            BooruOriginalAdmission cancelledAdmission = await waiting.WaitAsync(TestWait.Timeout);
            Assert.Equal(BooruOriginalAdmissionStatus.NotAdmitted, cancelledAdmission.Status);
            Assert.Equal(BooruOriginalDownloadState.Cancelled, (await cancelledAdmission.Completion.WaitAsync(TestWait.Timeout)).State);

            BooruPostRecord cancelledRecord = first.Catalog.TryGetPost("danbooru", "132")!;
            Assert.Equal(BooruOriginalIntent.Cancelled, cancelledRecord.OriginalIntent);
            Assert.Null(cancelledRecord.OriginalOutputRoot);
        }

        await using Session reopened = new(directory.Path, cdn, outputRoot: rootB);
        var recovered = await reopened.Booru.RecoverPendingAsync();
        BooruOriginalAdmission onlyBlocker = Assert.Single(recovered);
        Assert.Equal("131", onlyBlocker.PostId);
        BooruOriginalDownloadOutcome blockerDone = await onlyBlocker.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, blockerDone.State);
        Assert.Equal(Path.Combine(rootA, "danbooru", "131", "131.png"), blockerDone.LocalPath);

        BooruOriginalAdmission explicitRetry = await reopened.Booru.RetryAsync("132");
        Assert.Equal(BooruOriginalAdmissionStatus.Queued, explicitRetry.Status);
        BooruOriginalDownloadOutcome waiterDone = await explicitRetry.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, waiterDone.State);
        Assert.Equal(Path.Combine(rootB, "danbooru", "132", "132.png"), waiterDone.LocalPath);
        Assert.Equal(rootB, reopened.Catalog.TryGetPost("danbooru", "132")!.OriginalOutputRoot);
        Assert.False(File.Exists(Path.Combine(rootA, "danbooru", "132", "132.png")));
    }

    [Fact]
    public async Task CancelOfAdmittedOriginalClearsRootAndWatcherKeepsCancellationWhileExplicitUsesB()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("133", Bytes(133), cdn);
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");
        string activeRoot = rootA;

        await using Session session = new(directory.Path, cdn, getOutputRoot: () => activeRoot);
        await session.Queue.SetPausedAsync(true);
        BooruOriginalAdmission admitted = await session.Booru.AdmitAsync(post, BooruFindingKind.OneShot);
        Assert.Equal(BooruOriginalAdmissionStatus.Queued, admitted.Status);
        Assert.Equal(rootA, session.Catalog.TryGetPost("danbooru", "133")!.OriginalOutputRoot);

        Assert.True(await session.Booru.CancelAsync("133").WaitAsync(TestWait.Timeout));
        BooruPostRecord cancelled = session.Catalog.TryGetPost("danbooru", "133")!;
        Assert.Equal(BooruOriginalIntent.Cancelled, cancelled.OriginalIntent);
        Assert.Null(cancelled.OriginalOutputRoot);

        activeRoot = rootB;
        BooruOriginalAdmission watcher = await session.Booru.AdmitAsync(post, BooruFindingKind.Watcher, watcherId: "w-1", query: "cat");
        Assert.Equal(BooruOriginalAdmissionStatus.NotAdmitted, watcher.Status);
        Assert.Equal(BooruOriginalDownloadState.Cancelled, (await watcher.Completion.WaitAsync(TestWait.Timeout)).State);
        Assert.Null(session.Catalog.TryGetPost("danbooru", "133")!.OriginalOutputRoot);

        await session.Queue.SetPausedAsync(false);
        BooruOriginalAdmission explicitRequest = await session.Booru.AdmitAsync(post, BooruFindingKind.OneShot);
        Assert.Equal(BooruOriginalAdmissionStatus.Queued, explicitRequest.Status);
        BooruOriginalDownloadOutcome linked = await explicitRequest.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, linked.State);
        Assert.Equal(Path.Combine(rootB, "danbooru", "133", "133.png"), linked.LocalPath);
        Assert.Equal(rootB, session.Catalog.TryGetPost("danbooru", "133")!.OriginalOutputRoot);
        Assert.False(Directory.Exists(rootA));
    }

    [Fact]
    public async Task WithdrawOfAdmittedOriginalClearsRootAndRestartDoesNotRecoverIt()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("136", Bytes(136), cdn);
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");

        await using (Session first = new(directory.Path, cdn, outputRoot: rootA))
        {
            await first.Queue.SetPausedAsync(true);
            BooruOriginalAdmission admitted = await first.Booru.AdmitAsync(post, BooruFindingKind.OneShot);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, admitted.Status);
            Assert.Equal(rootA, first.Catalog.TryGetPost(post.Identity)!.OriginalOutputRoot);

            Assert.True(await first.Booru.WithdrawOriginalAsync(post.Identity, CancellationToken.None).WaitAsync(TestWait.Timeout));
            Assert.Equal(BooruOriginalDownloadState.Unavailable, (await admitted.Completion.WaitAsync(TestWait.Timeout)).State);
            BooruPostRecord withdrawn = first.Catalog.TryGetPost(post.Identity)!;
            Assert.Equal(BooruOriginalIntent.Unavailable, withdrawn.OriginalIntent);
            Assert.Null(withdrawn.OriginalOutputRoot);
        }

        await using Session reopened = new(directory.Path, cdn, outputRoot: rootB);
        Assert.Empty(await reopened.Booru.RecoverPendingAsync().WaitAsync(TestWait.Timeout));
        Assert.Empty(cdn.Requests);
        BooruOriginalAdmission fresh = await reopened.Booru.AdmitAsync(post, BooruFindingKind.OneShot);
        Assert.Equal(BooruOriginalAdmissionStatus.Queued, fresh.Status);
        BooruOriginalDownloadOutcome linked = await fresh.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, linked.State);
        Assert.Equal(Path.Combine(rootB, "danbooru", "136", "136.png"), linked.LocalPath);
    }

    [Fact]
    public async Task CrashBeforeVsAfterQueueAdmissionSeparatesUnboundWriteAheadFromBoundRoot()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim beforeQueue = Post("134", Bytes(134), cdn);
        BooruPostClaim afterQueue = Post("135", Bytes(135), cdn);
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");

        await using (Session first = new(directory.Path, cdn, outputRoot: rootA))
        {
            await first.Queue.SetPausedAsync(true);
            // Simulate a crash right after rootless write-ahead (before queue admission).
            first.Catalog.RecordObservation(beforeQueue, DateTimeOffset.UtcNow, BooruFindingKind.OneShot,
                null, null, _ => new BooruOriginalIntentUpdate(BooruOriginalIntent.Requested, AwaitingAdmission: true));
            Assert.Null(first.Catalog.TryGetPost("danbooru", "134")!.OriginalOutputRoot);

            // Simulate a crash right after queue admission (inside AfterQueueAcceptedForTests).
            string? rootAtAcceptHook = null;
            first.Booru.AfterQueueAcceptedForTests = id =>
            {
                rootAtAcceptHook = first.Catalog.TryGetPost("danbooru", id)!.OriginalOutputRoot;
                return Task.CompletedTask;
            };
            BooruOriginalAdmission admitted = await first.Booru.AdmitAsync(afterQueue, BooruFindingKind.OneShot);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, admitted.Status);
            Assert.Equal(rootA, rootAtAcceptHook);
        }

        await using Session reopened = new(directory.Path, cdn, outputRoot: rootB);
        var recovered = await reopened.Booru.RecoverPendingAsync();
        Assert.Equal(2, recovered.Count);
        await Task.WhenAll(recovered.Select(item => item.Completion)).WaitAsync(TestWait.Timeout);

        BooruPostRecord unaccepted = reopened.Catalog.TryGetPost("danbooru", "134")!;
        Assert.Equal(BooruOriginalIntent.Linked, unaccepted.OriginalIntent);
        Assert.Equal(rootB, unaccepted.OriginalOutputRoot);
        Assert.Equal(Path.Combine(rootB, "danbooru", "134", "134.png"), unaccepted.LocalPath);

        BooruPostRecord accepted = reopened.Catalog.TryGetPost("danbooru", "135")!;
        Assert.Equal(BooruOriginalIntent.Linked, accepted.OriginalIntent);
        Assert.Equal(rootA, accepted.OriginalOutputRoot);
        Assert.Equal(Path.Combine(rootA, "danbooru", "135", "135.png"), accepted.LocalPath);
    }

    [Fact]
    public async Task RefusalPendingLeavesNoBoundRootAndSaveRefusalAllowsFreshBAdmission()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("136", Bytes(136), cdn);
        string rootA = Path.Combine(directory.Path, "media-a");
        string rootB = Path.Combine(directory.Path, "media-b");
        string activeRoot = rootA;

        await using Session session = new(directory.Path, cdn, getOutputRoot: () => activeRoot);
        await session.Queue.StopAllAsync();
        bool blocked = false;
        void OnQueued(BooruOriginalDownloadOutcome outcome)
        {
            if (outcome.PostId != "136" || outcome.State != BooruOriginalDownloadState.Queued) return;
            blocked = true;
            // Make SetOriginalIntent(NotAdmitted) fail closed -> RefusalPending.
            session.Catalog.BeforeAdmittedMutationForTests = _ => throw new IOException("synthetic refusal write failure");
        }
        session.Booru.OutcomeChanged += OnQueued;
        BooruOriginalAdmission refused;
        try { refused = await session.Booru.AdmitAsync(post, BooruFindingKind.OneShot); }
        finally { session.Booru.OutcomeChanged -= OnQueued; }

        Assert.True(blocked);
        Assert.Equal(BooruOriginalAdmissionStatus.RefusalPending, refused.Status);
        Assert.Equal(BooruOriginalDownloadState.RefusalPending, (await refused.Completion.WaitAsync(TestWait.Timeout)).State);
        // Write-ahead never bound A!
        BooruPostRecord pending = session.Catalog.TryGetPost("danbooru", "136")!;
        Assert.Equal(BooruOriginalIntent.Requested, pending.OriginalIntent);
        Assert.Null(pending.OriginalOutputRoot);

        // Clear the injected write failure, save the refusal, then restart under B and re-request.
        session.Catalog.BeforeAdmittedMutationForTests = null;
        BooruOriginalAdmission saved = await session.Booru.SaveRefusalAsync("136", CancellationToken.None);
        Assert.Equal(BooruOriginalAdmissionStatus.NotAdmitted, saved.Status);
        BooruPostRecord settled = session.Catalog.TryGetPost("danbooru", "136")!;
        Assert.Equal(BooruOriginalIntent.NotAdmitted, settled.OriginalIntent);
        Assert.Null(settled.OriginalOutputRoot);
        await session.DisposeAsync();

        await using Session reopened = new(directory.Path, cdn, outputRoot: rootB);
        Assert.Empty(await reopened.Booru.RecoverPendingAsync());
        BooruOriginalAdmission fresh = await reopened.Booru.AdmitAsync(post, BooruFindingKind.OneShot);
        BooruOriginalDownloadOutcome linked = await fresh.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, linked.State);
        Assert.Equal(Path.Combine(rootB, "danbooru", "136", "136.png"), linked.LocalPath);
        Assert.Equal(rootB, reopened.Catalog.TryGetPost("danbooru", "136")!.OriginalOutputRoot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartRelinksTheVerifiedOriginalAtItsBoundRootWithoutAnotherTransfer(bool revokeFirstReplay)
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("801", Bytes(81), cdn);
        string rootA = Path.Combine(directory.Path, "media");
        string rootB = Path.Combine(directory.Path, "new-media");
        string configuredA = Path.Combine(directory.Path, "unused", "..", "media") + Path.DirectorySeparatorChar;
        string original = Path.Combine(rootA, "danbooru", "801", "801.png");
        string? assetId;
        await using (Session first = new(directory.Path, cdn, outputRoot: configuredA))
        {
            first.Booru.LinkingForTests = (_, _) => throw new IOException("simulated failure after the manifest commit");
            BooruOriginalAdmission accepted = await first.Booru.AdmitAsync(post, BooruFindingKind.OneShot);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, accepted.Status);
            BooruOriginalDownloadOutcome outcome = await accepted.Completion.WaitAsync(TestWait.Timeout);
            Assert.Equal(BooruOriginalDownloadState.LinkFailed, outcome.State);
            assetId = outcome.AssetId;
            Assert.NotNull(assetId);
            Assert.Equal(original, outcome.LocalPath);
            Assert.Equal(rootA, Assert.Single(first.Booru.GetPendingOriginals()).OriginalOutputRoot);
        }

        bool enabled = true;
        await using Session reopened = new(directory.Path, cdn, outputRoot: rootB, isEnabled: () => enabled);
        if (revokeFirstReplay)
        {
            void RevokeBeforeQueueOffer(BooruOriginalDownloadOutcome outcome)
            {
                if (outcome.State == BooruOriginalDownloadState.Queued) enabled = false;
            }

            reopened.Booru.OutcomeChanged += RevokeBeforeQueueOffer;
            BooruOriginalAdmission refused = Assert.Single(await reopened.Booru.RecoverPendingAsync());
            reopened.Booru.OutcomeChanged -= RevokeBeforeQueueOffer;
            Assert.Equal(BooruOriginalAdmissionStatus.SourceUnavailable, refused.Status);
            Assert.Equal(BooruOriginalDownloadState.Interrupted, (await refused.Completion.WaitAsync(TestWait.Timeout)).State);
            Assert.Equal(rootA, Assert.Single(reopened.Booru.GetPendingOriginals()).OriginalOutputRoot);
            enabled = true;
        }
        BooruOriginalAdmission recovered = Assert.Single(await reopened.Booru.RecoverPendingAsync());
        BooruOriginalDownloadOutcome linked = await recovered.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, linked.State);
        Assert.Equal(assetId, linked.AssetId);
        Assert.Equal(original, linked.LocalPath);
        BooruPostRecord stored = Assert.Single(reopened.Catalog.Read().Posts);
        Assert.Equal(rootA, stored.OriginalOutputRoot);
        Assert.Equal(original, stored.LocalPath);
        Assert.Single(cdn.Requests);
        Assert.False(Directory.Exists(rootB));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyPendingOriginalDoesNotAdoptAnUnverifiedVolume(bool hasHistoricalRoot)
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("802", Bytes(82), cdn);
        string? oldRoot = hasHistoricalRoot ? Path.Combine(directory.Path, "old-media") : null;
        string rootB = Path.Combine(directory.Path, "new-media");
        await using (Session first = new(directory.Path, cdn))
        {
            first.Catalog.RecordObservation(post, DateTimeOffset.UtcNow, BooruFindingKind.OneShot,
                null, null, _ => new BooruOriginalIntentUpdate(BooruOriginalIntent.Requested, oldRoot));
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(first.Catalog.FilePath));
            var stored = document.RootElement.GetProperty("posts")[0];
            Assert.Equal(hasHistoricalRoot, stored.TryGetProperty("originalOutputRoot", out _));
            Assert.False(stored.TryGetProperty("originalOutputVolume", out _));
            Assert.False(stored.TryGetProperty("originalAwaitingAdmission", out _));
        }

        await using Session reopened = new(directory.Path, cdn, outputRoot: rootB);
        BooruOriginalAdmission blocked = Assert.Single(await reopened.Booru.RecoverPendingAsync().WaitAsync(TestWait.Timeout));
        Assert.Equal(BooruOriginalAdmissionStatus.NotAdmitted, blocked.Status);
        Assert.Equal(BooruOriginalDownloadState.Interrupted, (await blocked.Completion).State);
        Assert.Equal(BooruOriginalAdmissionStatus.NotAdmitted, (await reopened.Booru.RetryAsync("802")).Status);
        BooruPostRecord pending = Assert.Single(reopened.Booru.GetPendingOriginals());
        Assert.Equal(oldRoot, pending.OriginalOutputRoot);
        Assert.Null(pending.OriginalOutputVolume);
        Assert.Empty(cdn.Requests);
        Assert.False(Directory.Exists(rootB));
        if (oldRoot != null) Assert.False(Directory.Exists(oldRoot));

        Assert.True(await reopened.Booru.CancelAsync("802").WaitAsync(TestWait.Timeout));
        BooruOriginalAdmission fresh = await reopened.Booru.RetryAsync("802").WaitAsync(TestWait.Timeout);
        BooruOriginalDownloadOutcome linked = await fresh.Completion.WaitAsync(TestWait.Timeout);
        Assert.Equal(BooruOriginalDownloadState.Linked, linked.State);
        Assert.Equal(Path.Combine(rootB, "danbooru", "802", "802.png"), linked.LocalPath);
        Assert.Single(cdn.Requests);
    }

    [Fact]
    public async Task FirstRootBindingObeysCatalogDocumentLimitWhileRefusalAndCancelStillSucceed()
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("803", Bytes(83), cdn) with
        {
            Tags = Enumerable.Range(0, 600).Select(index => new BooruPostClaimTag(
                index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + new string('t', 15_000),
                BooruPostClaimTagCategory.General)).ToArray()
        };
        string rootA = Path.Combine(directory.Path, "media-a");

        await using Session session = new(directory.Path, cdn, outputRoot: rootA);
        // About 9 MiB in one post: above MinimumDocumentLimitBytes, under DefaultDocumentLimitBytes.
        session.Catalog.RecordObservation(post, DateTimeOffset.UtcNow, BooruFindingKind.OneShot, null, null);
        session.Catalog.DocumentLimitBytes = BooruCatalogStore.MinimumDocumentLimitBytes;

        // First-time binding of OriginalOutputRoot grows the document past MinimumDocumentLimitBytes -> CatalogFull -> NotAdmitted.
        BooruOriginalAdmission refused = await session.Booru.RetryAsync("803");
        Assert.Equal(BooruOriginalAdmissionStatus.NotAdmitted, refused.Status);
        Assert.Equal(BooruOriginalDownloadState.NotAdmitted, (await refused.Completion.WaitAsync(TestWait.Timeout)).State);
        BooruPostRecord stored = Assert.Single(session.Catalog.Read().Posts);
        Assert.Equal(BooruOriginalIntent.NotAdmitted, stored.OriginalIntent);
        Assert.Null(stored.OriginalOutputRoot);
        Assert.Empty(cdn.Requests);

        // Transitioning to Cancelled still succeeds at the limit (stateChangeOnly: true).
        session.Catalog.SetOriginalIntent(post.Identity, BooruOriginalIntent.Requested);
        Assert.True(await session.Booru.CancelAsync("803").WaitAsync(TestWait.Timeout));
        Assert.Equal(BooruOriginalIntent.Cancelled, Assert.Single(session.Catalog.Read().Posts).OriginalIntent);
    }

    [Theory]
    [InlineData("None")]
    [InlineData("Cancelled")]
    [InlineData("NotAdmitted")]
    [InlineData("Unavailable")]
    public async Task CatalogRejectsStoredOutputRootOutsideRequestedOrLinkedFailClosed(string invalidIntentName)
    {
        using TempDirectory directory = new();
        using FakeCdn cdn = new();
        BooruPostClaim post = Post("804", Bytes(84), cdn);
        string rootA = Path.Combine(directory.Path, "media-a");
        string catalogPath;
        await using (Session first = new(directory.Path, cdn, outputRoot: rootA))
        {
            await first.Queue.SetPausedAsync(true);
            BooruOriginalAdmission admitted = await first.Booru.AdmitAsync(post, BooruFindingKind.OneShot);
            Assert.Equal(BooruOriginalAdmissionStatus.Queued, admitted.Status);
            catalogPath = first.Catalog.FilePath;
        }

        // Tamper the stored intent while leaving originalOutputRoot present: reopening must fail closed.
        JsonNode rootNode = JsonNode.Parse(File.ReadAllText(catalogPath))!;
        JsonObject postNode = rootNode["posts"]![0]!.AsObject();
        Assert.Equal(rootA, postNode["originalOutputRoot"]!.GetValue<string>());
        postNode["originalIntent"] = invalidIntentName;
        postNode.Remove("originalOutputVolume");
        File.WriteAllText(catalogPath, rootNode.ToJsonString());

        using ProfileLease lease = ProfileLease.Acquire(Path.Combine(directory.Path, "profile"));
        BooruCatalogStore reopened = new(lease.ProfileDirectory, lease);
        Assert.Throws<InvalidDataException>(() => reopened.Read());
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + TestWait.Timeout;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException("Timed out waiting for queue state.");
            await Task.Delay(10);
        }
    }
}
