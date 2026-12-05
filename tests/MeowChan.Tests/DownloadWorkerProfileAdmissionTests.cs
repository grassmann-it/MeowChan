using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MeowChan.Tests;

// Source-only W26 regression coverage. All paths/providers are synthetic.
public sealed class DownloadWorkerProfileAdmissionTests
{
    private static readonly byte[] Payload = [2, 3, 5, 7];
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public void AdmissionLivesOnlyOnPrivateClonesAndIsCheckedAgainstActualLease()
    {
        using TempDirectory root = new();
        using TempDirectory otherRoot = new();
        using ProfileLease expected = ProfileLease.Acquire(root.Path);
        using ProfileLease foreign = ProfileLease.Acquire(otherRoot.Path);
        expected.Admission.CompleteStartup();
        foreign.Admission.CompleteStartup();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, root.Path, expected);
        using ProfileAdmissionToken admission = expected.Admission.EnterOrdinaryWriter();
        DownloadItem execution = item.WithProfileWriteAdmission(admission);
        Assert.NotSame(item, execution);
        Assert.Throws<InvalidOperationException>(() => item.RequireProfileWriteAdmission(expected));
        Assert.Same(admission, execution.RequireProfileWriteAdmission(expected));
        Assert.Throws<InvalidOperationException>(() => execution.RequireProfileWriteAdmission(foreign));
        using ProfileAdmissionToken foreignAdmission = foreign.Admission.EnterOrdinaryWriter();
        Assert.Throws<InvalidOperationException>(() => item.WithProfileWriteAdmission(foreignAdmission)
            .RequireProfileWriteAdmission(expected));
        // All existing worker/queue clones retain exactly the same borrowed token.
        DownloadItem transport = execution.WithWorkAuthority("https://stub.test/g/thread/123", 4)
            .WithPublicationAuthorization(() => { }).WithPublicationFence(null).WithTransportLength(Payload.Length);
        Assert.Same(admission, transport.RequireProfileWriteAdmission(expected));
        admission.Dispose();
        Assert.Throws<InvalidOperationException>(() => transport.RequireProfileWriteAdmission(expected));
    }

    [Theory]
    [InlineData("startup")]
    [InlineData("exclusive")]
    [InlineData("unissued")]
    public async Task ProducerBoundaryRejectsEveryNonordinaryOrUnissuedRoleBeforeRestore(string role)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        if (role != "startup") lease.Admission.CompleteStartup();

        switch (role)
        {
            case "startup":
                using (ProfileAdmissionToken startup = lease.Admission.EnterStartupWriter())
                    await AssertRejectedAsync(startup);
                break;
            case "exclusive":
                using (ProfileAdmissionToken exclusive = await lease.Admission.EnterExclusiveAsync())
                    await AssertRejectedAsync(exclusive);
                break;
            default:
                using (ProfileAdmissionToken unissued = ProfileAdmissionToken.Create(lease.Admission, ProfileAdmissionKind.Ordinary))
                    await AssertRejectedAsync(unissued);
                break;
        }

        async Task AssertRejectedAsync(ProfileAdmissionToken token)
        {
            int requests = 0;
            using StubImageBoard board = Board(() => requests++);
            DownloadItem item = Item(board, root.Path, lease);
            // A valid legacy-style payload would be adopted and write a manifest if
            // Restore ran. Rejection must precede even that first writer, not just HTTP.
            Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
            await File.WriteAllBytesAsync(item.DestinationPath, Payload);
            string[] before = Directory.GetFiles(Path.GetDirectoryName(item.DestinationPath)!).Order().ToArray();
            DownloadWorker worker = Worker(item);
            Assert.Throws<InvalidOperationException>(() => { _ = worker.ExecuteAdmittedAsync(lease, token, CancellationToken.None); });
            Assert.Equal(before, Directory.GetFiles(Path.GetDirectoryName(item.DestinationPath)!).Order().ToArray());
            Assert.Null(worker.CompletedResult);
            Assert.Equal(0, requests);
        }
    }

    [Fact]
    public async Task PublicProfileExecutionCannotReenterBehindPendingExclusiveEvenForRestore()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        using StubImageBoard board = new();
        DownloadItem item = Item(board, root.Path, lease);
        Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
        await File.WriteAllBytesAsync(item.DestinationPath, Payload);
        using ProfileAdmissionToken blocker = lease.Admission.EnterOrdinaryWriter();
        Task<ProfileAdmissionToken> exclusive = lease.Admission.EnterExclusiveAsync().AsTask();
        try
        {
            Assert.False(exclusive.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => { _ = Worker(item).ExecuteAsync(CancellationToken.None); });
            Assert.Equal(new[] { item.DestinationPath }, Directory.GetFiles(Path.GetDirectoryName(item.DestinationPath)!));
        }
        finally
        {
            blocker.Dispose();
            using ProfileAdmissionToken granted = await exclusive;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectWorkerHonorsItemFenceBeforePublishingOrAdoptingMedia(bool profileBound, bool adoptExisting)
    {
        using TempDirectory root = new();
        using ProfileLease? lease = profileBound ? ProfileLease.Acquire(root.Path) : null;
        lease?.Admission.CompleteStartup();
        int requests = 0;
        using StubImageBoard board = Board(() => requests++);
        InvalidOperationException denied = new("Publication denied by the item fence.");
        DownloadItem item = Item(board, root.Path, lease).WithPublicationFence(_ => throw denied);
        string media = Path.GetDirectoryName(item.DestinationPath)!;
        if (adoptExisting)
        {
            Directory.CreateDirectory(media);
            await File.WriteAllBytesAsync(item.DestinationPath, Payload);
        }

        DownloadWorker worker = Worker(item);
        Assert.Same(denied, await Assert.ThrowsAsync<InvalidOperationException>(
            () => worker.ExecuteAsync(CancellationToken.None).WaitAsync(Deadline)));

        Assert.Equal(adoptExisting ? 0 : 1, requests);
        Assert.Null(worker.CompletedResult);
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.False(File.Exists(Path.Combine(media, MediaStore.ManifestFileName)));
        if (adoptExisting) Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
        else Assert.False(File.Exists(item.DestinationPath));
    }

    [Fact]
    public async Task AdmittedRestoreFinishesBehindPendingExclusiveWithoutFilteringOrHttp()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        int requests = 0;
        using StubImageBoard board = Board(() => requests++);
        DownloadItem item = Item(board, root.Path, lease);
        ProbeFilter filter = new();
        item.Filter = filter;
        Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
        await File.WriteAllBytesAsync(item.DestinationPath, Payload);
        using ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter();
        Task<ProfileAdmissionToken> exclusive = lease.Admission.EnterExclusiveAsync().AsTask();
        try
        {
            DownloadWorker worker = Worker(item);
            await worker.ExecuteAdmittedAsync(lease, admission, CancellationToken.None).WaitAsync(Deadline);
            Assert.True(worker.CompletedResult!.Reused);
            Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(item.DestinationPath)!, ".meowchan-manifest.json")));
            Assert.False(filter.Acquired.Task.IsCompleted);
            Assert.Equal(0, requests);
            Assert.False(exclusive.IsCompleted); // Worker borrowed; it must not dispose the caller's token.
            Assert.Same(admission, item.WithProfileWriteAdmission(admission).RequireProfileWriteAdmission(lease));
        }
        finally
        {
            admission.Dispose();
            using ProfileAdmissionToken granted = await exclusive;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicCompatibilityOwnsAdmissionThroughFilterDisposalIncludingFailure(bool failCleanup)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        using StubImageBoard board = Board();
        ProbeFilter filter = new() { BlockDisposal = true, FailDisposal = failCleanup };
        DownloadItem item = Item(board, root.Path, lease);
        item.Filter = filter;
        DownloadWorker worker = Worker(item);
        Task execution = worker.ExecuteAsync(CancellationToken.None);
        Task<ProfileAdmissionToken>? exclusive = null;
        try
        {
            await filter.Disposing.Task.WaitAsync(Deadline);
            DownloadItem acquired = Assert.IsType<DownloadItem>(filter.AcquiringItem);
            DownloadItem committed = Assert.IsType<DownloadItem>(filter.CommittingItem);
            Assert.NotSame(item, acquired);
            Assert.NotSame(item, committed);
            ProfileAdmissionToken admission = acquired.RequireProfileWriteAdmission(lease);
            Assert.Same(admission, committed.RequireProfileWriteAdmission(lease));
            Assert.Throws<InvalidOperationException>(() => item.RequireProfileWriteAdmission(lease));
            exclusive = lease.Admission.EnterExclusiveAsync().AsTask();
            Assert.False(execution.IsCompleted);
            Assert.False(exclusive.IsCompleted);
            filter.ReleaseDisposal.TrySetResult();
            if (failCleanup) await Assert.ThrowsAsync<IOException>(() => execution);
            else await execution.WaitAsync(Deadline);
            Assert.Throws<InvalidOperationException>(() => acquired.RequireProfileWriteAdmission(lease));
            Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
        }
        finally
        {
            filter.ReleaseDisposal.TrySetResult();
            await ObserveAsync(execution);
            if (exclusive != null) { using ProfileAdmissionToken granted = await exclusive; }
        }
    }

    [Fact]
    public async Task QueueUsesItsAcceptedJobAfterMonitorUseEndsAndDrainsPhysicalFilterFinally()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        using StubImageBoard board = Board();
        using ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter();
        ProfileProducerEpoch epoch = new(admission);
        await using DownloadQueue queue = new(1, long.MaxValue);
        queue.BindProfileLease(lease);
        queue.InstallProfileEpoch(epoch);
        ProbeFilter filter = new() { BlockAcquisition = true, BlockDisposal = true };
        DownloadItem item = Item(board, root.Path, null);
        item.Filter = filter;
        Task<ProfileAdmissionToken>? exclusive = null;
        try
        {
            using (ProfileProducerEpoch.Use monitor = epoch.Enter())
                Assert.True(queue.TryEnqueue(item));
            await filter.Acquired.Task.WaitAsync(Deadline);
            Task drained = epoch.Close(); // No successor epoch or new Ordinary may be used now.
            exclusive = lease.Admission.EnterExclusiveAsync().AsTask();
            Assert.Same(lease, filter.AcquiringItem!.ContentProfileLease);
            Assert.Null(item.ContentProfileLease);
            Assert.Same(admission, filter.AcquiringItem.RequireProfileWriteAdmission(lease));
            Assert.False(drained.IsCompleted);
            filter.ReleaseAcquisition.TrySetResult();
            await filter.Disposing.Task.WaitAsync(Deadline);
            Assert.Same(admission, filter.CommittingItem!.RequireProfileWriteAdmission(lease));
            Assert.False(drained.IsCompleted);
            Assert.False(exclusive.IsCompleted);
            filter.ReleaseDisposal.TrySetResult();
            await drained.WaitAsync(Deadline); // Unlike queue logical idle, includes finalization and actual Use release.
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            Assert.True(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
            Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
            Assert.DoesNotContain(Directory.GetFiles(Path.GetDirectoryName(item.DestinationPath)!), path => path.EndsWith(".part"));
            Assert.Throws<InvalidOperationException>(() => item.RequireProfileWriteAdmission(lease));
            queue.DetachProfileEpoch(epoch);
        }
        finally
        {
            filter.ReleaseAcquisition.TrySetResult();
            filter.ReleaseDisposal.TrySetResult();
            await queue.StopAllAsync();
            await epoch.Close();
            epoch.Dispose();
            if (exclusive != null) { using ProfileAdmissionToken granted = await exclusive; }
        }
    }

    [Fact]
    public async Task QueueBindingIsOneTimeAndRejectsSqliteMismatchInEitherOrder()
    {
        using TempDirectory first = new();
        using TempDirectory second = new();
        using ProfileLease lease = ProfileLease.Acquire(first.Path);
        using ProfileLease foreign = ProfileLease.Acquire(second.Path);
        WorkStateStore foreignStore = new(second.Path, foreign);
        await using DownloadQueue queue = new(1, long.MaxValue);
        await using DownloadQueue reverse = new(1, long.MaxValue);
        try
        {
            queue.BindProfileLease(lease);
            queue.BindProfileLease(lease); // Same actual reference is idempotent.
            Assert.Throws<InvalidOperationException>(() => queue.BindProfileLease(foreign));
            Assert.Throws<InvalidOperationException>(() => queue.ConfigureWorkState(foreignStore));
            reverse.ConfigureWorkState(foreignStore);
            Assert.Throws<InvalidOperationException>(() => reverse.BindProfileLease(lease));
            reverse.BindProfileLease(foreign);
        }
        finally { await queue.StopAllAsync(); await reverse.StopAllAsync(); }
    }

    [Fact]
    public async Task QueueBindingCannotBeIntroducedAfterFirstEpochOrJobEvenAfterDetach()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        using StubImageBoard board = Board();
        using ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter();
        ProfileProducerEpoch epoch = new(admission);
        await using DownloadQueue installed = new(1, long.MaxValue);
        await using DownloadQueue parked = new(1, long.MaxValue);
        try
        {
            installed.InstallProfileEpoch(epoch);
            installed.DetachProfileEpoch(epoch);
            Assert.Throws<InvalidOperationException>(() => installed.BindProfileLease(lease));
            await parked.SetPausedAsync(true);
            Assert.True(parked.TryEnqueue(Item(board, root.Path, null)));
            Assert.Throws<InvalidOperationException>(() => parked.BindProfileLease(lease));
        }
        finally
        {
            await installed.StopAllAsync(); await parked.StopAllAsync();
            await epoch.Close(); epoch.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundQueueRetainsIdentityAcrossEpochReplacementAndRejectsForeignItemOrToken(bool foreignItem)
    {
        using TempDirectory root = new();
        using TempDirectory other = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        using ProfileLease foreign = ProfileLease.Acquire(other.Path);
        lease.Admission.CompleteStartup(); foreign.Admission.CompleteStartup();
        int requests = 0;
        using StubImageBoard board = Board(() => requests++);
        ProfileProducerEpoch previous = new(lease.Admission.EnterOrdinaryWriter());
        ProfileProducerEpoch successor = new((foreignItem ? lease : foreign).Admission.EnterOrdinaryWriter());
        await using DownloadQueue queue = new(1, long.MaxValue);
        queue.BindProfileLease(lease);
        try
        {
            queue.InstallProfileEpoch(previous);
            queue.DetachProfileEpoch(previous);
            await previous.Close(); previous.Dispose();
            queue.BindProfileLease(lease); // Binding survives the empty epoch slot.
            Assert.Throws<InvalidOperationException>(() => queue.BindProfileLease(foreign));
            queue.InstallProfileEpoch(successor);
            DownloadItem item = Item(board, root.Path, foreignItem ? foreign : null);
            Assert.True(queue.TryEnqueue(item));
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            await successor.Close().WaitAsync(Deadline);
            Assert.Equal(0, requests);
            Assert.Equal(ProfileFailureMessage(foreignItem), item.Thread.MediaFailures[item.MediaIdentifier]);
            Assert.False(Directory.Exists(Path.GetDirectoryName(item.DestinationPath)));
            queue.DetachProfileEpoch(successor);
        }
        finally
        {
            await queue.StopAllAsync();
            await previous.Close(); previous.Dispose();
            await successor.Close(); successor.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForeignQueueAdmissionReportsFailureWithoutScanningReservedPathOrBindingJournal(bool foreignItem)
    {
        using TempDirectory root = new();
        using TempDirectory other = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        using ProfileLease foreign = ProfileLease.Acquire(other.Path);
        WorkStateStore work = new(root.Path, lease);
        lease.Admission.CompleteStartup(); foreign.Admission.CompleteStartup();
        int requests = 0, trashVolumeProbes = 0;
        using StubImageBoard board = Board(() => Interlocked.Increment(ref requests));
        DownloadItem item = Item(board, root.Path, foreignItem ? foreign : null);
        LegacyTrashMediaAccessTests.Reserve(lease, item.DestinationPath, Payload, LegacyTrashPhase.Parked);
        LegacyTrashMediaAccessTests.Reserve(foreign, item.DestinationPath, Payload, LegacyTrashPhase.Parked);
        var owner = work.CommitIntent(new WorkResource
        {
            Url = item.Thread.Url, Generation = 1, OutputRoot = root.Path, Intent = WorkIntent.Watching, IsThread = true
        });
        var store = new MediaStore(File.Move, readTargetVolume: _ =>
        {
            Interlocked.Increment(ref trashVolumeProbes);
            return null;
        });
        ProfileProducerEpoch wrong = new((foreignItem ? lease : foreign).Admission.EnterOrdinaryWriter());
        ProfileProducerEpoch recovered = new(lease.Admission.EnterOrdinaryWriter());
        await using DownloadQueue queue = new(1, long.MaxValue, store);
        try
        {
            queue.ConfigureWorkState(work);
            queue.BindProfileLease(lease);
            queue.InstallProfileEpoch(wrong);
            queue.BindWork(item.Thread, owner);
            await queue.SetPausedAsync(true);
            var before = work.QueryCounts;
            Assert.True(foreignItem ? queue.TryEnqueue(item) : await queue.EnqueueAsync(item).WaitAsync(Deadline));
            Assert.Empty(item.Thread.MediaFailures);
            Assert.False(queue.WaitForIdleAsync().IsCompleted);

            await ReplaceEpochAsync(queue, wrong, recovered);
            await queue.SetPausedAsync(false);
            await queue.WaitForIdleAsync().WaitAsync(Deadline);

            Assert.Equal(ProfileFailureMessage(foreignItem), item.Thread.MediaFailures[item.MediaIdentifier]);
            Assert.Equal(0, requests);
            Assert.Equal(0, trashVolumeProbes);
            Assert.False(Directory.Exists(Path.GetDirectoryName(item.DestinationPath)));
            Assert.Equal(before, work.QueryCounts);
            Assert.Empty(work.LoadMedia(owner.Url, owner.Generation));
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(Deadline);
            await wrong.Close(); wrong.Dispose();
            await recovered.Close(); recovered.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidReadmissionBeforeResumeDoesNotDisplaceAcceptedProfileFailure(bool foreignItem)
    {
        using TempDirectory root = new();
        using TempDirectory other = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        using ProfileLease foreign = ProfileLease.Acquire(other.Path);
        WorkStateStore work = new(root.Path, lease);
        lease.Admission.CompleteStartup(); foreign.Admission.CompleteStartup();
        int requests = 0;
        using StubImageBoard board = Board(() => Interlocked.Increment(ref requests));
        DownloadItem valid = Item(board, root.Path, lease);
        DownloadItem rejected = foreignItem ? Item(board, root.Path, foreign, valid.Thread) : valid;
        WorkResource owner = BindableOwner(work, valid, root.Path);
        FailureSink failures = new(() => valid.Thread.MediaFailures.GetValueOrDefault(valid.MediaIdentifier));
        using Logger logger = new LoggerConfiguration().WriteTo.Sink(failures).CreateLogger();
        await using DownloadQueue queue = new(1, long.MaxValue, maxPendingDownloads: 2, logger: logger);
        using ProfileProducerEpoch wrong = new((foreignItem ? lease : foreign).Admission.EnterOrdinaryWriter());
        using ProfileProducerEpoch recovered = new(lease.Admission.EnterOrdinaryWriter());
        try
        {
            queue.ConfigureWorkState(work);
            queue.BindProfileLease(lease);
            await queue.SetPausedAsync(true);
            queue.InstallProfileEpoch(wrong);
            queue.BindWork(valid.Thread, owner);
            var before = work.QueryCounts;
            Assert.True(queue.TryEnqueue(rejected));
            Assert.False(queue.TryEnqueue(rejected)); // Duplicate, not another accepted notice.
            Assert.Empty(failures.Messages);
            Assert.Equal(before, work.QueryCounts);

            await ReplaceEpochAsync(queue, wrong, recovered);
            Assert.True(foreignItem ? await queue.EnqueueAsync(valid).WaitAsync(Deadline) : queue.TryEnqueue(valid));
            Assert.False(queue.TryEnqueue(valid));
            if (foreignItem) Assert.False(queue.TryEnqueue(rejected));
            Assert.Equal((0, 2, 0), queue.GetCapacitySnapshot());
            Assert.Empty(failures.Messages);
            Assert.Empty(valid.Thread.MediaFailures);
            Assert.Equal(0, requests);

            await queue.SetPausedAsync(false);
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            string expectedFailure = ProfileFailureMessage(foreignItem);
            Assert.Equal((expectedFailure, (string?)expectedFailure), Assert.Single(failures.Messages));
            Assert.Equal(1, requests);
            Assert.True(valid.Thread.IsMediaDownloaded(valid.MediaIdentifier));
            Assert.Empty(valid.Thread.MediaFailures);
            Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(work.LoadMedia(owner.Url, owner.Generation)).Status);
            Assert.Equal(Payload, await File.ReadAllBytesAsync(valid.DestinationPath));
            Assert.Equal((0, 0, 0), queue.GetCapacitySnapshot());
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(Deadline);
            await wrong.Close();
            await recovered.Close();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task BlockedRevisionRechecksAcceptedDemandWithoutMoreSpace(bool manual, bool inFlight)
    {
        const long MiB = 1L << 20;
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        WorkStateStore work = new(root.Path, lease);
        lease.Admission.CompleteStartup();
        byte[] body = new byte[(int)MiB];
        ConcurrentQueue<Uri> requests = new();
        using StubImageBoard board = StubImageBoardFactory.Create((request, _) =>
        {
            requests.Enqueue(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        });
        DownloadItem first = Item(board, root.Path, lease);
        DownloadItem Revision(string revision, string mediaId, string path, long size)
        {
            string url = $"https://stub.test/media/{revision}.bin";
            MediaProviderMetadata metadata = new(mediaId, "original", url, null, size, null, null);
            return new(new Uri(url), path, board, first.Thread, mediaId, size)
            {
                ContentProfileLease = lease,
                AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(new("stub", "g", "123"), metadata)
            };
        }
        DownloadItem r1 = Revision("r1", first.MediaIdentifier, first.DestinationPath, 200 * MiB);
        DownloadItem r2 = Revision("r2", first.MediaIdentifier, first.DestinationPath, MiB);
        DownloadItem companion = Revision("companion", "companion",
            Path.Combine(Path.GetDirectoryName(r1.DestinationPath)!, "companion.bin"), 150 * MiB);
        WorkResource owner = BindableOwner(work, r1, root.Path);
        using ProfileProducerEpoch epoch = new(lease.Admission.EnterOrdinaryWriter());
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, long.MaxValue, timeProvider: clock);
        long reserve = queue.MinimumFreeSpaceBytes;
        const long freeAboveReserve = 100 * MiB;
        string volume = DownloadVolumeIdentity.Read(root.Path) ?? throw new InvalidOperationException("Test volume unavailable.");
        string path = Path.GetDirectoryName(r1.DestinationPath)!;
        ConcurrentQueue<long?> sizes = new();
        TaskCompletionSource initial = Signal(), allowInitial = Signal(), oldRecheck = Signal(), allowOld = Signal();
        TaskCompletionSource revised = Signal(), allowRevised = Signal();
        int originalProbes = 0, revisedProbes = 0;
        queue.TargetGate.VolumeOverride = target =>
        {
            Assert.Equal(path, target);
            return volume;
        };
        queue.TargetGate.ProbeOverride = async (target, observedReserve, size, _) =>
        {
            Assert.Equal(path, target);
            Assert.Equal(reserve, observedReserve);
            sizes.Enqueue(size);
            if (size == r1.ExpectedSize)
            {
                if (Interlocked.Increment(ref originalProbes) == 1)
                {
                    initial.TrySetResult();
                    await allowInitial.Task;
                }
                else
                {
                    oldRecheck.TrySetResult();
                    await allowOld.Task;
                    // Neither a stale success nor a stale I/O failure owns R2's
                    // status or its next-check deadline.
                    if (manual) return null;
                    throw new IOException("superseded probe");
                }
            }
            if (size == r2.ExpectedSize && Interlocked.Increment(ref revisedProbes) == 1)
            {
                revised.TrySetResult();
                await allowRevised.Task;
            }
            return size > freeAboveReserve ? "free-space-reserve" : null;
        };
        MediaWork Row(DownloadItem item) => work.LoadMedia(owner.Url, owner.Generation).Single(row => row.MediaIdentifier == item.MediaIdentifier);
        Task manualCheck = Task.CompletedTask;
        try
        {
            queue.ConfigureWorkState(work);
            queue.BindProfileLease(lease);
            queue.InstallProfileEpoch(epoch);
            queue.BindWork(r1.Thread, owner);
            Assert.True(queue.TryEnqueue(r1));
            await initial.Task.WaitAsync(Deadline);
            Assert.True(queue.TryEnqueue(companion)); // Already pending when the shared target blocks.
            allowInitial.TrySetResult();
            await TestWait.UntilAsync(() => queue.TargetWaitStates.Count == 1 && queue.GetCapacitySnapshot().Active == 0);
            MediaWork before = Row(r1);
            Assert.Equal(MediaWorkStatus.Ready, before.Status);
            Assert.Equal(r1.AcquisitionRevisionKey, before.AcquisitionRevisionKey);
            Assert.Equal(200 * MiB, before.ExpectedSize);
            Assert.Equal(volume, before.TargetVolume);
            Assert.Equal("free-space-reserve", Assert.Single(queue.TargetWaitStates).Reason);
            Assert.Empty(requests);

            var interval = DownloadTargetGate.RecheckInterval;
            TimeSpan elapsed = TimeSpan.Zero;
            if (!manual) await clock.WaitForTimerAtAsync(interval);
            if (manual)
            {
                await queue.SetPausedAsync(true);
                manualCheck = queue.CheckTargetsAsync();
            }
            else if (inFlight)
            {
                clock.Advance(interval);
                elapsed = interval;
            }
            if (inFlight) await oldRecheck.Task.WaitAsync(Deadline);
            Assert.True(queue.TryEnqueue(r2));
            MediaWork accepted = Row(r2);
            Assert.Equal(MediaWorkStatus.Ready, accepted.Status);
            Assert.NotEqual(before.AcquisitionRevisionKey, accepted.AcquisitionRevisionKey);
            Assert.Equal(r2.AcquisitionRevisionKey, accepted.AcquisitionRevisionKey);
            Assert.Equal(MiB, accepted.ExpectedSize);
            Assert.Equal(before.TargetVolume, accepted.TargetVolume);
            Assert.False(queue.IsInQueue(r1.DownloadUri.AbsoluteUri));
            Assert.True(queue.IsInQueue(r2.DownloadUri.AbsoluteUri));
            allowOld.TrySetResult();
            await revised.Task.WaitAsync(Deadline); // No extra clock tick, observation, or reserve update.
            Assert.Equal("free-space-reserve", Assert.Single(queue.TargetWaitStates).Reason);
            Assert.Equal(0, queue.GetCapacitySnapshot().Active);
            Assert.Empty(requests);
            allowRevised.TrySetResult();
            await manualCheck.WaitAsync(Deadline);
            if (manual) await queue.SetPausedAsync(false);

            await PayTransferBudgetAsync(clock, elapsed, () => r2.Thread.IsMediaDownloaded(r2.MediaIdentifier));
            await TestWait.UntilAsync(() => queue.GetCapacitySnapshot().Active == 0);
            Assert.Equal(r2.DownloadUri, Assert.Single(requests));
            long?[] expectedSizes = inFlight ? [200 * MiB, 200 * MiB, MiB, 150 * MiB, MiB] : [200 * MiB, MiB, 150 * MiB, MiB];
            Assert.Equal(expectedSizes, sizes.ToArray());
            MediaWork completed = Row(r2);
            Assert.Equal(MediaWorkStatus.Succeeded, completed.Status);
            Assert.Equal(accepted.AcquisitionRevisionKey, completed.AcquisitionRevisionKey);
            Assert.Equal(volume, completed.TargetVolume);
            Assert.Equal(MiB, new FileInfo(r2.DestinationPath).Length);
            Assert.Equal(reserve, queue.MinimumFreeSpaceBytes);
            Assert.Equal(MediaWorkStatus.Ready, Row(companion).Status);
            Assert.False(queue.IsInQueue(r1.DownloadUri.AbsoluteUri));
            Assert.False(queue.IsInQueue(r2.DownloadUri.AbsoluteUri));
            Assert.True(queue.IsInQueue(companion.DownloadUri.AbsoluteUri));
            Assert.Equal("free-space-reserve", Assert.Single(queue.TargetWaitStates).Reason);
            Assert.False(File.Exists(companion.DestinationPath));
            Assert.Empty(r2.Thread.MediaFailures);
        }
        finally
        {
            allowInitial.TrySetResult();
            allowOld.TrySetResult();
            allowRevised.TrySetResult();
            await queue.StopAllAsync().WaitAsync(Deadline);
            await epoch.Close().WaitAsync(Deadline);
        }
    }

    [Fact]
    public async Task BlockedTargetRechecksDoNotTouchVolumeUnderForeignEpoch()
    {
        using TempDirectory root = new();
        using TempDirectory other = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        using ProfileLease foreign = ProfileLease.Acquire(other.Path);
        WorkStateStore work = new(root.Path, lease);
        lease.Admission.CompleteStartup();
        foreign.Admission.CompleteStartup();
        using ProfileProducerEpoch original = new(lease.Admission.EnterOrdinaryWriter());
        using ProfileProducerEpoch wrong = new(foreign.Admission.EnterOrdinaryWriter());
        using ProfileProducerEpoch recovered = new(lease.Admission.EnterOrdinaryWriter());
        int requests = 0, volumes = 0, probes = 0, available = 0;
        using StubImageBoard board = Board(() => Interlocked.Increment(ref requests));
        DownloadItem item = Item(board, root.Path, lease);
        WorkResource owner = BindableOwner(work, item, root.Path);
        string directory = Path.GetDirectoryName(item.DestinationPath)!;
        string volume = DownloadVolumeIdentity.Read(root.Path) ?? throw new InvalidOperationException("Test volume unavailable.");
        BudgetTime clock = new();
        var interval = DownloadTargetGate.RecheckInterval;
        DateTimeOffset start = clock.GetUtcNow();
        await using DownloadQueue queue = new(1, long.MaxValue, timeProvider: clock);
        queue.TargetGate.VolumeOverride = target =>
        {
            Assert.Equal(directory, target);
            Interlocked.Increment(ref volumes);
            return volume;
        };
        queue.TargetGate.ProbeOverride = (target, _, _, _) =>
        {
            Assert.Equal(directory, target);
            Interlocked.Increment(ref probes);
            return Task.FromResult<string?>(Volatile.Read(ref available) == 0 ? "target-unavailable" : null);
        };
        try
        {
            queue.ConfigureWorkState(work);
            queue.BindProfileLease(lease);
            queue.InstallProfileEpoch(original);
            queue.BindWork(item.Thread, owner);
            Assert.True(queue.TryEnqueue(item));
            await TestWait.UntilAsync(() => queue.TargetWaitStates.Count == 1 && queue.GetCapacitySnapshot().Active == 0);
            DownloadTargetWaitState blocked = Assert.Single(queue.TargetWaitStates);
            Assert.Equal(directory, blocked.Path);
            Assert.Equal("target-unavailable", blocked.Reason);
            Assert.Equal(start + interval, blocked.NextCheckAt);
            MediaWork ready = Assert.Single(work.LoadMedia(owner.Url, owner.Generation));
            Assert.Equal(MediaWorkStatus.Ready, ready.Status);
            Assert.Equal(volume, ready.TargetVolume);
            Assert.Equal((2, 1), (Volatile.Read(ref volumes), Volatile.Read(ref probes))); // Capture + worker identity.

            await queue.SuspendProfileProducersAsync().WaitAsync(Deadline);
            await original.Close().WaitAsync(Deadline);
            queue.DetachProfileEpoch(original);
            queue.InstallProfileEpoch(wrong);
            int beforeResume = clock.TimerCount;
            queue.ResumeProfileProducers();
            Volatile.Write(ref available, 1); // Any incorrectly authorized probe could now unblock this job.
            await queue.CheckTargetsAsync().WaitAsync(Deadline);
            Assert.Equal((2, 1), (Volatile.Read(ref volumes), Volatile.Read(ref probes)));
            Assert.Equal(blocked.NextCheckAt, Assert.Single(queue.TargetWaitStates).NextCheckAt);

            await clock.WaitForTimerAtAsync(interval, after: beforeResume);
            clock.Advance(interval);
            await TestWait.UntilAsync(() => queue.TargetWaitStates.SingleOrDefault()?.NextCheckAt == start + interval + interval);
            await clock.WaitForTimerAtAsync(interval + interval); // The real poller declined and backed off.
            Assert.Equal((2, 1), (Volatile.Read(ref volumes), Volatile.Read(ref probes)));
            Assert.Equal(0, Volatile.Read(ref requests));
            Assert.Equal(blocked.Reason, Assert.Single(queue.TargetWaitStates).Reason);
            Assert.False(Directory.Exists(directory));
            Assert.True(queue.IsInQueue(item.DownloadUri.AbsoluteUri));
            Assert.Empty(item.Thread.MediaFailures);
            Assert.Equal(ready, Assert.Single(work.LoadMedia(owner.Url, owner.Generation)));

            await ReplaceEpochAsync(queue, wrong, recovered);
            await queue.CheckTargetsAsync().WaitAsync(Deadline);
            await PayTransferBudgetAsync(clock, interval, () => item.Thread.IsMediaDownloaded(item.MediaIdentifier));
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            Assert.Equal((4, 3), (Volatile.Read(ref volumes), Volatile.Read(ref probes)));
            Assert.Equal(1, Volatile.Read(ref requests));
            Assert.Equal(MediaWorkStatus.Succeeded, Assert.Single(work.LoadMedia(owner.Url, owner.Generation)).Status);
            Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
            Assert.Empty(queue.TargetWaitStates);
            Assert.Empty(item.Thread.MediaFailures);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(Deadline);
            await original.Close().WaitAsync(Deadline);
            await wrong.Close().WaitAsync(Deadline);
            await recovered.Close().WaitAsync(Deadline);
        }
    }

    [Theory]
    [InlineData(1L << 20)]
    [InlineData(null)]
    public async Task SmallerAsyncAdmissionPassesSharedReserveWaitWithoutReleasingLargerJob(long? expectedSize)
    {
        const long MiB = 1L << 20;
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        WorkStateStore work = new(root.Path, lease);
        lease.Admission.CompleteStartup();
        byte[] body = new byte[(int)MiB];
        ConcurrentQueue<Uri> requests = new();
        using StubImageBoard board = StubImageBoardFactory.Create((request, _) =>
        {
            requests.Enqueue(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        });
        DownloadItem template = Item(board, root.Path, lease);
        string directory = Path.GetDirectoryName(template.DestinationPath)!;
        DownloadItem Candidate(string id, long? size) => new(new Uri($"https://stub.test/media/{id}.bin"),
            Path.Combine(directory, $"{id}.bin"), board, template.Thread, id, size) { ContentProfileLease = lease };
        DownloadItem large = Candidate("large", 200 * MiB);
        DownloadItem small = Candidate("small", expectedSize);
        WorkResource owner = BindableOwner(work, large, root.Path);
        using ProfileProducerEpoch epoch = new(lease.Admission.EnterOrdinaryWriter());
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, long.MaxValue, maxPendingDownloads: 1, timeProvider: clock);
        long reserve = queue.MinimumFreeSpaceBytes;
        string volume = DownloadVolumeIdentity.Read(root.Path) ?? throw new InvalidOperationException("Test volume unavailable.");
        ConcurrentQueue<long?> sizes = new();
        queue.TargetGate.ProbeOverride = (path, observedReserve, size, _) =>
        {
            Assert.Equal(directory, path);
            Assert.Equal(reserve, observedReserve);
            sizes.Enqueue(size);
            return Task.FromResult<string?>((size ?? 0) > 100 * MiB ? "free-space-reserve" : null);
        };
        MediaWork Row(DownloadItem item) => work.LoadMedia(owner.Url, owner.Generation).Single(row => row.MediaIdentifier == item.MediaIdentifier);
        try
        {
            queue.ConfigureWorkState(work);
            queue.BindProfileLease(lease);
            queue.InstallProfileEpoch(epoch);
            queue.BindWork(large.Thread, owner);
            Assert.True(queue.TryEnqueue(large));
            await TestWait.UntilAsync(() => queue.TargetWaitStates.Count == 1 && queue.GetCapacitySnapshot().Active == 0);
            DownloadTargetWaitState blocked = Assert.Single(queue.TargetWaitStates);
            Assert.Equal("free-space-reserve", blocked.Reason);
            Assert.True(queue.IsInQueue(large.DownloadUri.AbsoluteUri));
            MediaWork parked = Assert.Single(work.LoadMedia(owner.Url, owner.Generation));
            Assert.Equal(MediaWorkStatus.Ready, parked.Status);
            Assert.Equal(volume, parked.TargetVolume);
            Assert.Empty(requests);

            // The poll clock has not advanced; only this independent async admission
            // can drive a probe of the smaller size.
            Assert.True(await queue.EnqueueAsync(small).WaitAsync(Deadline));
            await PayTransferBudgetAsync(clock, TimeSpan.Zero, () => small.Thread.IsMediaDownloaded(small.MediaIdentifier));
            await TestWait.UntilAsync(() => queue.GetCapacitySnapshot().Active == 0);

            Assert.Equal(small.DownloadUri, Assert.Single(requests));
            Assert.Equal(new long?[] { 200 * MiB, expectedSize, expectedSize }, sizes.ToArray());
            MediaWork completed = Row(small);
            Assert.Equal(MediaWorkStatus.Succeeded, completed.Status);
            Assert.Equal(expectedSize, completed.ExpectedSize);
            Assert.Equal(volume, completed.TargetVolume);
            Assert.Equal(MiB, new FileInfo(small.DestinationPath).Length);
            Assert.Equal(reserve, queue.MinimumFreeSpaceBytes);
            Assert.Equal(parked, Row(large));
            DownloadTargetWaitState stillBlocked = Assert.Single(queue.TargetWaitStates);
            Assert.Equal((blocked.Reason, blocked.NextCheckAt), (stillBlocked.Reason, stillBlocked.NextCheckAt));
            Assert.True(queue.IsInQueue(large.DownloadUri.AbsoluteUri));
            Assert.False(File.Exists(large.DestinationPath));
            Assert.Empty(small.Thread.MediaFailures);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(Deadline);
            await epoch.Close().WaitAsync(Deadline);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SchedulerLosingItsAuthorityDoesNotQuarantineAnyRevision(bool replace)
    {
        using TempDirectory root = new();
        using TempDirectory other = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        using ProfileLease foreign = ProfileLease.Acquire(other.Path);
        WorkStateStore work = new(root.Path, lease);
        lease.Admission.CompleteStartup(); foreign.Admission.CompleteStartup();
        ConcurrentQueue<Uri> requests = new();
        TaskCompletionSource requested = Signal();
        using StubImageBoard board = StubImageBoardFactory.Create((request, _) =>
        {
            requests.Enqueue(request.RequestUri!);
            requested.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        });
        DownloadItem old = Item(board, root.Path, lease);
        DownloadItem newer = new(new Uri("https://stub.test/media/revised.bin"), old.DestinationPath, board,
            old.Thread, old.MediaIdentifier, old.ExpectedSize, old.ExpectedMd5) { ContentProfileLease = lease };
        WorkResource owner = BindableOwner(work, old, root.Path);
        Assert.True(work.CommitMedia(SavedRow(owner, old, root.Path) with
        {
            Status = MediaWorkStatus.Waiting, DueAt = DateTimeOffset.UnixEpoch
        }));
        using ProfileProducerEpoch original = new(lease.Admission.EnterOrdinaryWriter());
        using ProfileProducerEpoch wrong = new(foreign.Admission.EnterOrdinaryWriter());
        using ProfileProducerEpoch recovered = new(lease.Admission.EnterOrdinaryWriter());
        await using DownloadQueue queue = new(1, long.MaxValue);
        TaskCompletionSource selected = Signal(), release = Signal(), nextPass = Signal();
        int passes = 0;
        queue.BeforeSchedulePass = () => { if (Interlocked.Increment(ref passes) == 2) nextPass.TrySetResult(); };
        queue.BeforeScheduledAdmission = _ => { selected.TrySetResult(); return release.Task; };
        ConcurrentQueue<string> warnings = new();
        queue.PersistenceFailed += warnings.Enqueue;
        try
        {
            queue.ConfigureWorkState(work);
            queue.BindProfileLease(lease);
            await queue.SetPausedAsync(true);
            queue.InstallProfileEpoch(original);
            queue.BindWork(old.Thread, owner);
            await selected.Task.WaitAsync(Deadline);
            if (replace)
            {
                Assert.True(queue.TryEnqueue(newer)); // The scheduler already captured the old row.
                Assert.Equal(newer.DownloadUri.AbsoluteUri, Assert.Single(work.LoadMedia(owner.Url, owner.Generation)).DownloadUrl);
            }

            await ReplaceEpochAsync(queue, original, wrong);
            var before = work.QueryCounts;
            release.TrySetResult();
            await nextPass.Task.WaitAsync(Deadline); // The captured retry attempted admission under the wrong token.
            Assert.Equal(before, work.QueryCounts);
            Assert.Empty(requests);
            Assert.Empty(warnings);
            Assert.Empty(old.Thread.MediaFailures);

            await ReplaceEpochAsync(queue, wrong, recovered);
            await queue.SetPausedAsync(false);
            await requested.Task.WaitAsync(Deadline);
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            DownloadItem completed = replace ? newer : old;
            Assert.Equal(completed.DownloadUri, Assert.Single(requests));
            MediaWork actual = Assert.Single(work.LoadMedia(owner.Url, owner.Generation));
            Assert.Equal(completed.DownloadUri.AbsoluteUri, actual.DownloadUrl);
            Assert.Equal(MediaWorkStatus.Succeeded, actual.Status);
            Assert.True(completed.Thread.IsMediaDownloaded(completed.MediaIdentifier));
            Assert.Empty(warnings);
            Assert.Empty(old.Thread.MediaFailures);
        }
        finally
        {
            release.TrySetResult();
            await queue.StopAllAsync().WaitAsync(Deadline);
            await original.Close();
            await wrong.Close();
            await recovered.Close();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualRetryWithForeignTokenDoesNotReadOrChangeJournal(bool memory)
    {
        using TempDirectory root = new();
        using TempDirectory other = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        using ProfileLease foreign = ProfileLease.Acquire(other.Path);
        WorkStateStore? sqlite = memory ? null : new(root.Path, lease);
        IWorkStateStore work = (IWorkStateStore?)sqlite ?? new MemoryWorkStateStore();
        lease.Admission.CompleteStartup(); foreign.Admission.CompleteStartup();
        int requests = 0;
        using StubImageBoard board = Board(() => Interlocked.Increment(ref requests));
        DownloadItem item = Item(board, root.Path, lease);
        WorkResource owner = BindableOwner(work, item, root.Path);
        MediaWork row = SavedRow(owner, item, root.Path) with { Status = MediaWorkStatus.NeedsIntervention };
        Assert.True(work.CommitMedia(row));
        using ProfileProducerEpoch wrong = new(foreign.Admission.EnterOrdinaryWriter());
        await using DownloadQueue queue = new(1, long.MaxValue);
        try
        {
            queue.ConfigureWorkState(work);
            queue.BindProfileLease(lease);
            await queue.SetPausedAsync(true);
            queue.InstallProfileEpoch(wrong);
            queue.BindWork(item.Thread, owner);
            var before = sqlite?.QueryCounts;
            var accessBefore = WorkStateAccess.For(work).Counts;

            Assert.Equal(0, queue.RequestMediaRetry(item.Thread, item.MediaIdentifier));
            Assert.Equal(0, queue.RequestMediaRetry(item.Thread));
            Assert.Equal(before, sqlite?.QueryCounts);
            Assert.Equal(accessBefore, WorkStateAccess.For(work).Counts);
            Assert.Equal(row, Assert.Single(work.LoadMedia(owner.Url, owner.Generation)));
            Assert.Equal((0, 0, 0), queue.GetCapacitySnapshot());
            Assert.Equal(0, requests);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(Deadline);
            await wrong.Close();
        }
    }

    [Fact]
    public async Task TokenBearingQueueWithoutActualLeaseFailsClosedWithRootBindingDiagnostic()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        int requests = 0;
        using StubImageBoard board = Board(() => requests++);
        using ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter();
        ProfileProducerEpoch epoch = new(admission);
        await using DownloadQueue queue = new(1, long.MaxValue);
        queue.InstallProfileEpoch(epoch);
        DownloadItem item = Item(board, root.Path, null);
        try
        {
            Assert.True(queue.TryEnqueue(item));
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            await epoch.Close().WaitAsync(Deadline);
            Assert.Equal(0, requests);
            Assert.False(Directory.Exists(Path.GetDirectoryName(item.DestinationPath)));
            Assert.Contains("Root must call BindProfileLease", Assert.Single(item.Thread.MediaFailures).Value);
            queue.DetachProfileEpoch(epoch);
        }
        finally
        {
            await queue.StopAllAsync();
            await epoch.Close();
            epoch.Dispose();
        }
    }

    [Fact]
    public async Task ExplicitActualConsumerLeaseSupportsOtherwiseUnboundMediaDescriptor()
    {
        using TempDirectory profile = new();
        using TempDirectory media = new(); // Media location is deliberately not profile identity.
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        using StubImageBoard board = Board();
        DownloadItem item = Item(board, media.Path, null);
        ProbeFilter filter = new();
        item.Filter = filter;
        using ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter();
        await Worker(item).ExecuteAdmittedAsync(lease, admission, CancellationToken.None);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
        Assert.Null(item.ContentProfileLease);
        Assert.Same(lease, filter.AcquiringItem!.ContentProfileLease);
        admission.Dispose();
        using ProfileAdmissionToken exclusive = await lease.Admission.EnterExclusiveAsync();
        Assert.Throws<InvalidOperationException>(() => { _ = Worker(filter.AcquiringItem).ExecuteAsync(CancellationToken.None); });
        Assert.Throws<InvalidOperationException>(() => item.RequireProfileWriteAdmission(lease));
    }

    [Fact]
    public void MissingForeignAndReleasedAdmissionRejectBeforeAnyNetworkOrTargetWrite()
    {
        using TempDirectory root = new();
        using TempDirectory other = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        using ProfileLease foreign = ProfileLease.Acquire(other.Path);
        lease.Admission.CompleteStartup();
        foreign.Admission.CompleteStartup();
        int requests = 0;
        using StubImageBoard board = Board(() => requests++);
        DownloadItem item = Item(board, root.Path, lease);
        DownloadWorker worker = Worker(item);
        using ProfileAdmissionToken foreignAdmission = foreign.Admission.EnterOrdinaryWriter();
        Assert.Throws<InvalidOperationException>(() => { _ = worker.ExecuteAdmittedAsync(lease, null, CancellationToken.None); });
        Assert.Throws<InvalidOperationException>(() => { _ = worker.ExecuteAdmittedAsync(lease, foreignAdmission, CancellationToken.None); });
        Assert.Throws<InvalidOperationException>(() => { _ = worker.ExecuteAdmittedAsync(foreign, foreignAdmission, CancellationToken.None); });
        using ProfileAdmissionToken released = lease.Admission.EnterOrdinaryWriter();
        released.Dispose();
        Assert.Throws<InvalidOperationException>(() => { _ = worker.ExecuteAdmittedAsync(lease, released, CancellationToken.None); });
        Assert.Throws<InvalidOperationException>(() => { _ = Worker(Item(board, root.Path, null))
            .ExecuteAdmittedAsync(null, foreignAdmission, CancellationToken.None); });
        Assert.False(Directory.Exists(Path.GetDirectoryName(item.DestinationPath)));
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task PublicCancellationBeforeDispatchDoesNotLeaveAnOwnerOrTokenOnTheItem()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        using StubImageBoard board = Board();
        DownloadItem item = Item(board, root.Path, lease);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => { _ = Worker(item).ExecuteAsync(cancelled.Token); });
        using ProfileAdmissionToken exclusive = await lease.Admission.EnterExclusiveAsync();
        Assert.Throws<InvalidOperationException>(() => item.RequireProfileWriteAdmission(lease));
        Assert.False(Directory.Exists(Path.GetDirectoryName(item.DestinationPath)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicProfileOwnerJoinsLateBodyOpenOrReadBeforeExclusive(bool opening)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        ManualDeadlineClock clock = new();
        using LateReadStream body = new();
        using DelayedContent content = new();
        using StubImageBoard board = StubImageBoardFactory.Create((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            { Content = opening ? content : new StreamContent(body) }));
        DownloadItem item = Item(board, root.Path, lease);
        DownloadWorker worker = new(item, new BandwidthLimiter(long.MaxValue), new MediaStore(),
            TimeSpan.FromSeconds(1), clock);
        Task execution = worker.ExecuteAsync(CancellationToken.None);
        Task<ProfileAdmissionToken>? exclusive = null;
        try
        {
            await (opening ? content.Started.Task : body.Started.Task).WaitAsync(Deadline);
            exclusive = lease.Admission.EnterExclusiveAsync().AsTask();
            clock.FireActiveTimers(); // Drives the real deadline callback, never a sleep-based ordering assertion.
            if (!opening) await body.Disposing.Task.WaitAsync(Deadline);
            Assert.False(execution.IsCompleted);
            Assert.False(exclusive.IsCompleted);
            if (opening) content.Body.TrySetResult(body);
            body.PendingRead.TrySetResult(0);
            await Assert.ThrowsAsync<TimeoutException>(() => execution.WaitAsync(Deadline));
            await body.Disposing.Task.WaitAsync(Deadline);
            Assert.False(File.Exists(item.DestinationPath));
        }
        finally
        {
            content.Body.TrySetResult(body);
            body.PendingRead.TrySetResult(0);
            try { await execution; } catch (TimeoutException) { }
            if (exclusive != null) { using ProfileAdmissionToken granted = await exclusive; }
        }
    }

    [Fact]
    public async Task AcquisitionOmissionReceivesTheExecutionCloneAndPublicOwnerReleasesOnFault()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        int requests = 0;
        using StubImageBoard board = Board(() => requests++);
        DownloadItem item = Item(board, root.Path, lease);
        DownloadItem? recordedItem = null;
        item.Filter = new ProbeFilter
        {
            OmitOnAcquire = executingItem =>
            {
                recordedItem = executingItem;
                executingItem.RequireProfileWriteAdmission(lease);
                Assert.NotSame(item, executingItem);
                throw new MediaFilterOmissionException(true, "synthetic_acquire_omission");
            }
        };
        MediaFilterOmissionException failure = await Assert.ThrowsAsync<MediaFilterOmissionException>(
            () => Worker(item).ExecuteAsync(CancellationToken.None));
        Assert.Equal("synthetic_acquire_omission", failure.ReasonCode);
        Assert.Equal(0, requests);
        Assert.NotNull(recordedItem);
        Assert.Throws<InvalidOperationException>(() => recordedItem!.RequireProfileWriteAdmission(lease));
        using ProfileAdmissionToken exclusive = await lease.Admission.EnterExclusiveAsync();
    }

    [Fact]
    public async Task UnboundStandaloneWorkerAndMediaStoreRemainUsable()
    {
        using TempDirectory root = new();
        int requests = 0;
        using StubImageBoard board = Board(() => requests++);
        DownloadItem item = Item(board, root.Path, null);
        await Worker(item).ExecuteAsync(CancellationToken.None);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(item.DestinationPath));
        MediaCommitResult? restored = await new MediaStore().TryRestoreAsync(item, CancellationToken.None);
        Assert.NotNull(restored);
        Assert.True(restored.Reused);
        Assert.Equal(1, requests);
    }

    private static DownloadWorker Worker(DownloadItem item) => new(item, new BandwidthLimiter(long.MaxValue), new MediaStore());
    private static string ProfileFailureMessage(bool foreignItem) => foreignItem
        ? "The queue media item belongs to a different profile lease."
        : "The profile admission token cannot be used for this operation.";
    private static DownloadItem Item(StubImageBoard board, string root, ProfileLease? lease, IThread? thread = null) => new(
        new Uri("https://stub.test/media/456.bin"), Path.Combine(root, "media", "456.bin"), board,
        thread ?? board.GetThread(new Uri("https://stub.test/g/thread/123")), "456", Payload.Length,
        Convert.ToBase64String(MD5.HashData(Payload))) { ContentProfileLease = lease };

    private static WorkResource BindableOwner(IWorkStateStore work, DownloadItem item, string root) => work.CommitIntent(new()
    {
        Url = item.Thread.Url, Generation = 1, OutputRoot = root, Intent = WorkIntent.Watching, IsThread = true
    });

    private static MediaWork SavedRow(WorkResource owner, DownloadItem item, string root) => new()
    {
        ResourceUrl = owner.Url, Generation = owner.Generation, MediaIdentifier = item.MediaIdentifier,
        DestinationPath = item.DestinationPath, DownloadUrl = item.DownloadUri.AbsoluteUri,
        ExpectedSize = item.ExpectedSize, ExpectedMd5 = item.ExpectedMd5,
        TargetVolume = DownloadVolumeIdentity.Read(root) ?? throw new InvalidOperationException("Test volume unavailable.")
    };

    private static async Task ReplaceEpochAsync(DownloadQueue queue, ProfileProducerEpoch old, ProfileProducerEpoch next)
    {
        await queue.SuspendProfileProducersAsync().WaitAsync(Deadline);
        await old.Close().WaitAsync(Deadline);
        queue.DetachProfileEpoch(old);
        queue.InstallProfileEpoch(next);
        queue.ResumeProfileProducers();
    }

    private sealed class FailureSink(Func<string?> readRecipient) : ILogEventSink
    {
        internal ConcurrentQueue<(string Reported, string? Received)> Messages { get; } = new();
        public void Emit(LogEvent logEvent)
        {
            // Emitted once after the queue calls the recipient, even if a later commit clears MediaFailures.
            if (logEvent.MessageTemplate.Text == "Error downloading {DownloadUri}" && logEvent.Exception is { } failure)
                Messages.Enqueue((failure.Message, readRecipient()));
        }
    }

    private static StubImageBoard Board(Action? request = null) => StubImageBoardFactory.Create((_, _) =>
    {
        request?.Invoke();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
    });

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task PayTransferBudgetAsync(BudgetTime clock, TimeSpan elapsed, Func<bool> completed)
    {
        var tick = TimeSpan.FromMilliseconds(1);
        while (!completed())
        {
            TimeSpan next = elapsed + tick;
            await TestWait.UntilAsync(() => completed() || clock.HasTimerAt(next));
            if (completed()) return;
            clock.Advance(tick);
            elapsed = next;
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try { await task; }
        catch (IOException) { } // Cleanup-failure variant asserts the actual failure in its normal path.
    }

    private sealed class LateReadStream : MemoryStream
    {
        public TaskCompletionSource Started { get; } = Signal();
        public TaskCompletionSource Disposing { get; } = Signal();
        public TaskCompletionSource<int> PendingRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            return new(PendingRead.Task); // Deliberately ignores cancellation and synchronous disposal.
        }
        public override ValueTask DisposeAsync()
        {
            Disposing.TrySetResult();
            return base.DisposeAsync();
        }
    }

    private sealed class DelayedContent : HttpContent
    {
        public TaskCompletionSource Started { get; } = Signal();
        public TaskCompletionSource<Stream> Body { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return Body.Task; // Deliberately ignores cancellation until the test releases actual ownership.
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long length) { length = Payload.Length; return true; }
    }

    private sealed class ManualDeadlineClock : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<DeadlineTimer> _timers = new();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            DeadlineTimer timer = new(this, callback, state);
            lock (_sync) _timers.Add(timer);
            return timer;
        }
        public void FireActiveTimers()
        {
            DeadlineTimer[] active;
            lock (_sync) active = _timers.ToArray();
            foreach (DeadlineTimer timer in active) timer.Fire();
        }
        private sealed class DeadlineTimer(ManualDeadlineClock owner, TimerCallback callback, object? state) : ITimer
        {
            public void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { lock (owner._sync) owner._timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private sealed class ProbeFilter : IOriginalMediaFilter, IOriginalMediaFilterLease
    {
        public bool BlockAcquisition { get; init; }
        public bool BlockDisposal { get; init; }
        public bool FailDisposal { get; init; }
        public Action<DownloadItem>? OmitOnAcquire { get; init; }
        public DownloadItem? AcquiringItem { get; private set; }
        public DownloadItem? CommittingItem { get; private set; }
        public TaskCompletionSource Acquired { get; } = Signal();
        public TaskCompletionSource ReleaseAcquisition { get; } = Signal();
        public TaskCompletionSource Disposing { get; } = Signal();
        public TaskCompletionSource ReleaseDisposal { get; } = Signal();
        public bool CanStart => true;
        public event Action? CapacityChanged { add { } remove { } }
        public async Task<IOriginalMediaFilterLease> AcquireAsync(DownloadItem item, CancellationToken cancellationToken)
        {
            AcquiringItem = item;
            OmitOnAcquire?.Invoke(item);
            Acquired.TrySetResult();
            if (BlockAcquisition) await ReleaseAcquisition.Task.WaitAsync(cancellationToken);
            return this;
        }
        public Task<MediaCommitResult> CommitAsync(DownloadItem item, Stream source, MediaStore store,
            Func<int, CancellationToken, Task> throttle, CancellationToken cancellationToken)
        {
            CommittingItem = item;
            return store.CommitAsync(item, source, cancellationToken, throttle);
        }
        public async ValueTask DisposeAsync()
        {
            Disposing.TrySetResult();
            if (BlockDisposal) await ReleaseDisposal.Task;
            if (FailDisposal) throw new IOException("synthetic filter cleanup failure");
        }
    }
}
