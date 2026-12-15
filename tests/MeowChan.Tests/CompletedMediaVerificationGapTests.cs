using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class CompletedMediaVerificationGapTests
{
    private const string ThreadUrl = "https://stub.test/g/thread/901";

    [Fact]
    public async Task VerificationHoursAndPerMinuteRateValidateBoundsAndRetainPreviousValues()
    {
        await using DownloadQueue queue = new(1, 1L << 30);
        Assert.Equal((72, 1, 720), (DownloadQueue.CompletedMediaVerificationDefaultHours,
            DownloadQueue.CompletedMediaVerificationMinHours, DownloadQueue.CompletedMediaVerificationMaxHours));
        Assert.Equal((60, 1, 600), (DownloadQueue.CompletedMediaVerificationsDefaultPerMinute,
            DownloadQueue.CompletedMediaVerificationsMinPerMinute, DownloadQueue.CompletedMediaVerificationsMaxPerMinute));

        Assert.Equal(DownloadQueue.CompletedMediaVerificationDefaultHours, queue.CompletedMediaVerificationHours);
        Assert.Equal(DownloadQueue.CompletedMediaVerificationsDefaultPerMinute, queue.CompletedMediaVerificationsPerMinute);

        queue.CompletedMediaVerificationHours = 24;
        Assert.Equal(24, queue.CompletedMediaVerificationHours);
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationHours = 0; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationHours = 721; });
        Assert.Equal(24, queue.CompletedMediaVerificationHours);

        queue.CompletedMediaVerificationsPerMinute = 15;
        Assert.Equal(15, queue.CompletedMediaVerificationsPerMinute);
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationsPerMinute = 0; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationsPerMinute = 601; });
        Assert.Equal(15, queue.CompletedMediaVerificationsPerMinute);
    }

    [Fact]
    public async Task DeferCompletedMediaVerificationParksRechecksAndBlocksInventoryWithoutBlockingNewDownloads()
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        MemoryWorkStateStore store = new();
        int httpRequests = 0;
        using StubImageBoard board = new((_, _) =>
        {
            Interlocked.Increment(ref httpRequests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) });
        });
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        WorkResource owner = store.CommitIntent(new()
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        queue.CheckInactiveMediaOnlyOnChange = false;
        try
        {
            DownloadItem first = new(new Uri("https://stub.test/m1.bin"), Path.Combine(directory.Path, "m1.bin"), board, thread, "m1");
            Assert.True(await queue.EnqueueObservedMediaAsync(first, CancellationToken.None));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(1, Volatile.Read(ref httpRequests));

            // Expire any platform receipt so both Windows and non-Windows enter completed-media verification.
            clock.Advance(TimeSpan.FromHours(DownloadQueue.CompletedMediaVerificationDefaultHours));
            Assert.True(queue.CanRunMediaInventory);

            ConcurrentQueue<string> admitted = new();
            queue.BeforeScheduledAdmission = item =>
            {
                admitted.Enqueue(item.MediaIdentifier);
                return Task.CompletedTask;
            };
            queue.DeferCompletedMediaVerification = true;
            Assert.False(queue.CanRunMediaInventory);

            Assert.False(await queue.EnqueueObservedMediaAsync(first, CancellationToken.None));
            Assert.Equal(1, queue.ScheduledWorkCount);

            // Regular downloads must continue uninterrupted while maintenance verification is deferred.
            DownloadItem second = new(new Uri("https://stub.test/m2.bin"), Path.Combine(directory.Path, "m2.bin"), board, thread, "m2");
            Assert.True(await queue.EnqueueObservedMediaAsync(second, CancellationToken.None));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(2, Volatile.Read(ref httpRequests));
            Assert.Empty(admitted);
            Assert.Equal(1, queue.ScheduledWorkCount);
            Assert.False(queue.CanRunMediaInventory);

            queue.DeferCompletedMediaVerification = false;
            await TestWait.UntilAsync(() => admitted.Contains("m1") && queue.ScheduledWorkCount == 0,
                "Deferred completed-media verification did not resume after release.");
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(2, Volatile.Read(ref httpRequests));
            Assert.True(queue.CanRunMediaInventory);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task CompletedMediaVerificationPacingHonorsPerMinuteRateAndWakesWhenRateIncreases()
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        MemoryWorkStateStore store = new();
        int httpRequests = 0;
        using StubImageBoard board = new((_, _) =>
        {
            Interlocked.Increment(ref httpRequests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([5, 6, 7, 8]) });
        });
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        WorkResource owner = store.CommitIntent(new()
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        queue.CheckInactiveMediaOnlyOnChange = false;
        queue.CompletedMediaVerificationsPerMinute = 1;
        try
        {
            DownloadItem first = new(new Uri("https://stub.test/m1.bin"), Path.Combine(directory.Path, "m1.bin"), board, thread, "m1");
            DownloadItem second = new(new Uri("https://stub.test/m2.bin"), Path.Combine(directory.Path, "m2.bin"), board, thread, "m2");
            Assert.True(await queue.EnqueueObservedMediaAsync(first, CancellationToken.None));
            Assert.True(await queue.EnqueueObservedMediaAsync(second, CancellationToken.None));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(2, Volatile.Read(ref httpRequests));

            TimeSpan expiry = TimeSpan.FromHours(DownloadQueue.CompletedMediaVerificationDefaultHours);
            clock.Advance(expiry);

            ConcurrentQueue<string> admitted = new();
            queue.BeforeScheduledAdmission = item =>
            {
                admitted.Enqueue(item.MediaIdentifier);
                return Task.CompletedTask;
            };
            queue.DeferCompletedMediaVerification = true;
            Assert.False(await queue.EnqueueObservedMediaAsync(first, CancellationToken.None));
            Assert.False(await queue.EnqueueObservedMediaAsync(second, CancellationToken.None));
            Assert.Equal(2, queue.ScheduledWorkCount);

            queue.DeferCompletedMediaVerification = false;
            await TestWait.UntilAsync(() => admitted.Count == 1, "First completed-media verification did not start.");
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            await clock.WaitForTimerAtAsync(expiry + TimeSpan.FromMinutes(1));
            Assert.Single(admitted);
            Assert.Equal(1, queue.ScheduledWorkCount);

            // Advancing less than one minute keeps the second recheck parked at 1/min.
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.Single(admitted);
            Assert.Equal(1, queue.ScheduledWorkCount);

            // Raising the rate to 60/min (1 s spacing) wakes the sleeping scheduler so the 10 s elapsed window suffices.
            queue.CompletedMediaVerificationsPerMinute = 60;
            await TestWait.UntilAsync(() => admitted.Count == 2 && queue.ScheduledWorkCount == 0,
                "Raising CompletedMediaVerificationsPerMinute did not wake the parked recheck.");
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(2, Volatile.Read(ref httpRequests));
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task ActiveDownloadsAndDueRetriesPreemptCompletedMediaVerificationAndInventory()
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        MemoryWorkStateStore store = new();
        TaskCompletionSource blockerStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseBlocker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using StubImageBoard board = new(async (request, ct) =>
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/m0.bin", StringComparison.Ordinal) == true)
            {
                blockerStarted.TrySetResult();
                await releaseBlocker.Task.WaitAsync(ct);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 3, 5, 7]) };
        });
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        WorkResource owner = store.CommitIntent(new()
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        queue.CheckInactiveMediaOnlyOnChange = false;
        try
        {
            DownloadItem verified = new(new Uri("https://stub.test/m1.bin"), Path.Combine(directory.Path, "m1.bin"), board, thread, "m1");
            Assert.True(await queue.EnqueueObservedMediaAsync(verified, CancellationToken.None));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

            string? targetVolume = Assert.Single(store.LoadMedia(owner.Url, owner.Generation)).TargetVolume;
            Assert.False(string.IsNullOrEmpty(targetVolume));

            TimeSpan expiry = TimeSpan.FromHours(DownloadQueue.CompletedMediaVerificationDefaultHours);
            clock.Advance(expiry);

            ConcurrentQueue<string> admitted = new();
            queue.BeforeScheduledAdmission = item =>
            {
                admitted.Enqueue(item.MediaIdentifier);
                return Task.CompletedTask;
            };

            // Register the future retry BEFORE starting the active blocker so BindWork only schedules m2.
            Assert.True(store.CommitMedia(new()
            {
                ResourceUrl = owner.Url,
                Generation = owner.Generation,
                MediaIdentifier = "m2",
                DestinationPath = Path.Combine(directory.Path, "m2.bin"),
                DownloadUrl = "https://stub.test/m2.bin",
                TargetVolume = targetVolume,
                Status = MediaWorkStatus.Waiting,
                DueAt = clock.GetUtcNow().AddMinutes(5)
            }));
            queue.BindWork(thread, owner);
            Assert.Equal(1, queue.ScheduledWorkCount);
            await clock.WaitForTimerAtAsync(expiry + TimeSpan.FromMinutes(5));

            // Hold an active transfer so verification and inventory are blocked while due retries remain admissible.
            DownloadItem blocker = new(new Uri("https://stub.test/m0.bin"), Path.Combine(directory.Path, "m0.bin"), board, thread, "m0");
            Assert.True(await queue.EnqueueObservedMediaAsync(blocker, CancellationToken.None));
            await blockerStarted.Task.WaitAsync(TestWait.Timeout);
            Assert.False(queue.IsTransferIdle);
            Assert.False(queue.CanRunMediaInventory);

            int timersBeforeVerification = clock.TimerCount;
            Assert.False(await queue.EnqueueObservedMediaAsync(verified, CancellationToken.None));
            Assert.Equal(2, queue.ScheduledWorkCount);

            await clock.WaitForTimerAtAsync(expiry + TimeSpan.FromMinutes(5), after: timersBeforeVerification);
            Assert.Empty(admitted);

            // When the regular retry becomes due while m0 is still running, m2 is admitted into the pending queue
            // while m1 stays parked until both m0 and m2 finish.
            clock.Advance(TimeSpan.FromMinutes(5));
            await TestWait.UntilAsync(() => admitted.Contains("m2") && queue.ScheduledWorkCount == 1,
                "Due regular retry was not admitted and removed from the schedule while the active transfer ran.");
            Assert.Equal(["m2"], admitted.ToArray());
            Assert.Equal(1, queue.ScheduledWorkCount);

            releaseBlocker.TrySetResult();
            await TestWait.UntilAsync(() => admitted.Count == 2 && queue.ScheduledWorkCount == 0,
                "Completed-media verification did not run after downloads drained.");
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(["m2", "m1"], admitted.ToArray());
            Assert.True(queue.IsTransferIdle);
            Assert.True(queue.CanRunMediaInventory);
        }
        finally
        {
            releaseBlocker.TrySetResult();
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public void VerifiedManifestStampHonorsMinimumHistoryLimitUnknownRevisionsAndRepeatedIdentityPosition()
    {
        static RegularProfileFileIdentity Revision(long inode) => new(1, inode, 64, 0, 0, 0, 0);
        RegularProfileFileIdentity r1 = Revision(1), r2 = Revision(2), r3 = Revision(3), unknown = Revision(99);

        // historyLimit == 1 exhausts immediately on the first advance.
        VerifiedManifestStamp single = new(r1);
        single.Advance(r2, null, historyLimit: VerifiedManifestStamp.HistoryMinimum);
        Assert.True(single.IsCurrent(r2));
        Assert.False(single.Vouches(r1, r2, "a"));

        // Repeated identity keeps its earliest chain position so a change after the first occurrence stays visible.
        VerifiedManifestStamp chain = new(r1);
        chain.Advance(r2, "a", historyLimit: 10);
        chain.Advance(r1, null, historyLimit: 10);
        chain.Advance(r3, null, historyLimit: 10);

        Assert.True(chain.IsCurrent(r3));
        Assert.False(chain.Vouches(unknown, r3, "b"));
        Assert.False(chain.Vouches(r1, r2, "b")); // r2 is no longer current
        Assert.False(chain.Vouches(r1, r3, "a")); // r1 stayed at position 0, before "a" changed at position 1
        Assert.True(chain.Vouches(r1, r3, "b"));  // "b" never changed
        Assert.True(chain.Vouches(r2, r3, "a"));  // verified at position 1, no later change to "a"
    }

    [Fact]
    public void VerifiedOriginalStampRejectsIncompleteOrCrossVolumeProofsAndIgnoresPublicationsInEquality()
    {
        RegularProfileFileIdentity validFile = new(Device: 7, Inode: 10, Size: 12, 1, 2, 3, 4, ChangeSequence: 100, ChangeJournal: 55);
        RegularProfileFileIdentity validManifest = new(Device: 7, Inode: 11, Size: 64, 1, 2, 3, 4, ChangeSequence: 101, ChangeJournal: 55);
        VerifiedManifestStamp publications = new(validManifest);

        Assert.Null(VerifiedOriginalStamp.Create("/tmp/a.bin", null, publications, "asset-1"));
        Assert.Null(VerifiedOriginalStamp.Create("/tmp/a.bin", validFile, null, "asset-1"));
        Assert.Null(VerifiedOriginalStamp.Create("/tmp/a.bin", validFile, publications, null));

        VerifiedOriginalStamp[] invalidStamps =
        [
            new("/tmp/a.bin", validFile with { ChangeJournal = null }, validManifest, "asset-1"),
            new("/tmp/a.bin", validFile with { ChangeSequence = null }, validManifest, "asset-1"),
            new("/tmp/a.bin", validFile, validManifest with { ChangeJournal = null }, "asset-1"),
            new("/tmp/a.bin", validFile, validManifest with { ChangeSequence = null }, "asset-1"),
            new("/tmp/a.bin", validFile, validManifest with { ChangeJournal = 99 }, "asset-1"),
            new("/tmp/a.bin", validFile, validManifest with { Device = 8 }, "asset-1")
        ];
        foreach (VerifiedOriginalStamp invalid in invalidStamps)
        {
            Assert.False(invalid.Matches(publications, out bool originalMismatch));
            Assert.False(originalMismatch);
        }

        VerifiedOriginalStamp withPublications = new("/tmp/a.bin", validFile, validManifest, "asset-1") { Publications = publications };
        VerifiedOriginalStamp withoutPublications = new("/tmp/a.bin", validFile, validManifest, "asset-1");
        VerifiedOriginalStamp otherAsset = new("/tmp/a.bin", validFile, validManifest, "asset-2");
        Assert.Equal(withPublications, withoutPublications);
        Assert.Equal(withPublications.GetHashCode(), withoutPublications.GetHashCode());
        Assert.NotEqual(withPublications, otherAsset);
    }

    [Theory]
    [InlineData("match", true)]
    [InlineData("notReused", false)]
    [InlineData("assetMismatch", false)]
    [InlineData("shaMismatch", false)]
    [InlineData("lengthMismatch", false)]
    [InlineData("nameMismatch", false)]
    [InlineData("measuredFileMismatch", false)]
    [InlineData("measuredFileMissing", false)]
    public async Task RetainedLocalOriginalPreservesReceiptOnlyForExactReusedMeasuredIdentity(string scenario, bool expectRetained)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        using StubImageBoard board = new((_, _) => throw new InvalidOperationException("Unexpected network request."));
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        WorkResource owner = store.CommitIntent(new()
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });

        const string volume = "fixture-volume";
        string asset = new('a', 64);
        string sha = new('b', 64);
        string path = Path.Combine(directory.Path, "original.bin");
        RegularProfileFileIdentity measured = new(Device: 3, Inode: 42, Size: 16, 10, 20, 30, 40);
        LocalOriginalReceipt originalReceipt = new(sha, "original.bin", "profile-id", "dir-id", measured);

        DownloadItem item = new DownloadItem(new Uri("https://stub.test/original.bin"), path, board, thread, "m1")
            .WithWorkAuthority(owner.Url, owner.Generation)
            .WithTargetVolume(volume);
        Assert.True(store.CommitMedia(new()
        {
            ResourceUrl = owner.Url,
            Generation = owner.Generation,
            MediaIdentifier = item.MediaIdentifier,
            DestinationPath = path,
            DownloadUrl = item.DownloadUri.AbsoluteUri,
            TargetVolume = volume,
            Status = MediaWorkStatus.Succeeded,
            CommittedAssetId = asset,
            LocalOriginal = originalReceipt
        }));
        lease.Admission.CompleteStartup();

        await using DownloadQueue queue = new(1, 1024);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        string commitPath = scenario == "nameMismatch" ? Path.Combine(directory.Path, "renamed.bin") : path;
        long commitLength = scenario == "lengthMismatch" ? 32 : 16;
        string commitSha = scenario == "shaMismatch" ? new string('c', 64) : sha.ToUpperInvariant();
        string commitAsset = scenario == "assetMismatch" ? new string('d', 64) : asset;
        bool reused = scenario != "notReused";
        RegularProfileFileIdentity? commitMeasured = scenario switch
        {
            "measuredFileMismatch" => measured with { Inode = 43 },
            "measuredFileMissing" => null,
            _ => measured
        };

        MediaCommitResult committed = new(commitPath, commitLength, commitSha, Reused: reused)
        {
            AssetId = commitAsset,
            MeasuredFile = commitMeasured
        };
        MethodInfo record = typeof(DownloadQueue).GetMethod("RecordDurableResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MediaWork saved = Assert.IsType<MediaWork>(record.Invoke(queue, [item, null, committed, null, null]));
        MediaWork persisted = Assert.Single(store.LoadMedia(owner.Url, owner.Generation));
        if (expectRetained)
        {
            Assert.Equal(originalReceipt, saved.LocalOriginal);
            Assert.Equal(originalReceipt, persisted.LocalOriginal);
        }
        else
        {
            Assert.Null(saved.LocalOriginal);
            Assert.Null(persisted.LocalOriginal);
        }
    }
}
