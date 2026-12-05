using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ProvisionalLinuxReceiptTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private static readonly byte[] Bytes = [1, 2, 3];
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private long _ticks = now.UtcTicks;

        internal Action<TimeSpan>? OnCreateTimer { get; set; }

        internal void SetUtcNow(DateTimeOffset value) => Interlocked.Exchange(ref _ticks, value.UtcTicks);

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            OnCreateTimer?.Invoke(dueTime);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    [UnixMediaReceiptFact]
    public async Task RestoreIssuesAndPersistsStaggeredReceiptsThenHashesEvenWithoutALiveWatch()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        var rows = WriteManifest(downloads.Path, "a", "b");
        // Corruption predates the first statx capture and leaves the manifest length intact.
        // Choose the later slot so the first renewal independently exercises successful promotion.
        var damaged = rows.OrderBy(r => r.CommittedAssetId, StringComparer.Ordinal).Last();
        File.WriteAllBytes(damaged.DestinationPath, [1, 2, 4]);
        using (var seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, seed);
            store.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
            // An unbound journal with only the old manifest hash, and a bound completion with its original asset id.
            Assert.True(store.CommitMedia(rows[0] with { CommittedAssetId = null }));
            Assert.True(store.CommitMedia(rows[1] with { TargetVolume = root.Volume }));
        }

        int hashes = 0;
        var start = DateTimeOffset.UtcNow;
        var first = await RestoreAt(start,
            waitFor: r => r.All(m => m.VerificationReceipt?.ProvisionalUntil != null));
        Assert.Equal(0, hashes);
        Assert.All(first, row =>
        {
            Assert.Equal(root.Volume, row.TargetVolume);
            Assert.Equal(rows.Single(r => r.MediaIdentifier == row.MediaIdentifier).CommittedAssetId, row.CommittedAssetId);
            var receipt = Assert.IsType<VerifiedMediaReceipt>(row.VerificationReceipt);
            Assert.True(receipt.Stamp.Matches());
            Assert.Equal(start, receipt.VerifiedAt);
            Assert.InRange(receipt.ProvisionalUntil!.Value, start.AddTicks(1), start.AddHours(72));
        });
        var ordered = first.OrderBy(r => r.VerificationReceipt!.ProvisionalUntil).ToArray();
        DateTimeOffset due = ordered[0].VerificationReceipt!.ProvisionalUntil!.Value;
        Assert.True(due < ordered[1].VerificationReceipt!.ProvisionalUntil!.Value);

        var beforeDue = await RestoreAt(due.AddTicks(-1));
        Assert.Equal(first, beforeDue);
        Assert.Equal(0, hashes);
        var renewed = await RestoreAt(due, waitFor: r => r.Any(m => m.VerificationReceipt?.ProvisionalUntil == null));
        var full = Assert.Single(renewed, r => r.MediaIdentifier == ordered[0].MediaIdentifier);
        Assert.Equal(MediaWorkStatus.Succeeded, full.Status);
        Assert.True(full.VerificationReceipt!.Stamp.Matches());
        Assert.Null(full.VerificationReceipt.ProvisionalUntil);
        Assert.Equal(due, full.VerificationReceipt.VerifiedAt);
        Assert.Contains(ordered[1], renewed);
        Assert.Equal(1, hashes);

        var checkedBoth = await RestoreAt(ordered[1].VerificationReceipt!.ProvisionalUntil!.Value,
            waitFor: r => r.Any(m => m.Status == MediaWorkStatus.NeedsIntervention));
        var failed = Assert.Single(checkedBoth, r => r.MediaIdentifier == damaged.MediaIdentifier);
        Assert.True(failed.RequiresTargetConfirmation);
        Assert.True(failed.LegacyTarget!.IsKnownMismatch(failed.DestinationPath));
        Assert.Equal(2, hashes);

        async Task<MediaWork[]> RestoreAt(DateTimeOffset now, Func<MediaWork[], bool>? waitFor = null)
        {
            using var lease = ProfileLease.Acquire(profile.Path);
            WorkStateStore store = new(profile.Path, lease);
            MediaStore media = new(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes));
            await using DownloadQueue queue = new(1, 1L << 30, media, timeProvider: new Clock(now)) { DeferLegacyTargetChecks = true };
            await using Registry registry = new([], queue, root.Path, TimeSpan.FromHours(1), 60,
                persistSession: false, workStore: store) { ConfirmedDownloadRoot = root };
            await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);
            MediaWork[] Read() => store.LoadMedia(Url, 1).OrderBy(r => r.MediaIdentifier).ToArray();
            if (waitFor != null)
            {
                queue.DeferLegacyTargetChecks = false;
                await TestWait.UntilAsync(() => waitFor(Read()));
            }
            return Read();
        }
    }

    [UnixMediaReceiptFact]
    public async Task LegacyManifestBootstrapWaitsForTheBackgroundLane()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        var row = Assert.Single(WriteManifest(root.Path, "a"));
        File.AppendAllText(Path.Combine(root.Path, MediaStore.ManifestFileName), new string(' ', 512 * 1024));
        using (var seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, seed);
            store.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
            Assert.True(store.CommitMedia(row));
        }

        using var lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        int hashes = 0;
        await using DownloadQueue queue = new(1, 1L << 30,
            new MediaStore(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes)))
        { DeferLegacyTargetChecks = true, CompletedMediaVerificationReadMiBPerMinute = 256 };
        await using Registry registry = new([], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);

        // Desktop opens the lane after Ready. Commands can use the registry while the receipt is still pending.
        Assert.Equal(1, queue.DeferredLegacyTargetCount);
        Assert.Null(Assert.Single(work.LoadMedia(Url, 1)).VerificationReceipt);
        await registry.ApplyOptionsAsync(new() { DownloadPath = root.Path, ConfirmedDownloadRoot = root },
            persistSession: false).WaitAsync(TestWait.Timeout);

        queue.DeferLegacyTargetChecks = false;
        await TestWait.UntilAsync(() => Assert.Single(work.LoadMedia(Url, 1)).VerificationReceipt?.ProvisionalUntil != null);
        Assert.Equal(0, hashes);
        Assert.Equal(root.Volume, Assert.Single(work.LoadMedia(Url, 1)).TargetVolume);
    }

    [UnixMediaReceiptFact]
    public async Task RestoreRequiresByteProofForAConfirmedRetryAndRowsWithFailureEvidence()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        var rows = WriteManifest(downloads.Path, "manual", "failure", "mismatch");
        foreach (var row in rows) File.WriteAllBytes(row.DestinationPath, [1, 2, 4]);
        // The mismatch stamp can become stale without making the replacement file trustworthy.
        var mismatch = RegularProfileFile.TryGetIdentity(rows[2].DestinationPath);
        Assert.NotNull(mismatch);
        File.Delete(rows[2].DestinationPath);
        File.WriteAllBytes(rows[2].DestinationPath, [1, 2, 5]);
        Assert.NotEqual(mismatch, RegularProfileFile.TryGetIdentity(rows[2].DestinationPath));

        using (var seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, seed);
            store.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
            // A confirmed retry clears the previous mismatch and receipts before the worker starts.
            Assert.True(store.CommitMedia(rows[0] with { TargetVolume = root.Volume, Status = MediaWorkStatus.Ready, ManualAttempt = true }));
            Assert.True(store.CommitMedia(rows[1] with { Status = MediaWorkStatus.NeedsIntervention, Failure = "previous verification failed" }));
            Assert.True(store.CommitMedia(rows[2] with { Status = MediaWorkStatus.NeedsIntervention, LegacyTarget = new(null, null, null, mismatch) }));
        }

        using var lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        int hashes = 0;
        await using DownloadQueue queue = new(1, 1L << 30,
            new MediaStore(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes))) { DeferLegacyTargetChecks = true };
        await using Registry registry = new([], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);

        var restored = work.LoadMedia(Url, 1);
        Assert.Equal(0, hashes);
        Assert.Equal(3, restored.Count);
        Assert.All(restored, row =>
        {
            Assert.NotEqual(MediaWorkStatus.Succeeded, row.Status);
            Assert.Null(row.VerificationReceipt);
        });
        Assert.Equal(MediaWorkStatus.Ready, Assert.Single(restored, row => row.ManualAttempt).Status);

        var retry = Assert.Single(restored, row => row.ManualAttempt);
        var failed = await queue.MeasureStorageTargetAsync(retry, root, root.Path, CancellationToken.None).WaitAsync(TestWait.Timeout);
        Assert.Equal(retry, failed.Next);
        File.WriteAllBytes(retry.DestinationPath, Bytes);
        var verified = await queue.MeasureStorageTargetAsync(retry, root, root.Path, CancellationToken.None).WaitAsync(TestWait.Timeout);
        Assert.Equal(2, hashes);
        Assert.Equal(MediaWorkStatus.Succeeded, verified.Next.Status);
        Assert.False(verified.Next.ManualAttempt);
    }

    [UnixMediaReceiptFact]
    public async Task RestoreRequiresByteProofForUncompletedAndExpiredRowsWithoutFailureText()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        var rows = WriteManifest(downloads.Path, "ready", "waiting", "expired");
        // Corrupt all three files while keeping the manifest length intact.
        foreach (var row in rows) File.WriteAllBytes(row.DestinationPath, [1, 2, 4]);

        using (var seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, seed);
            store.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
            Assert.True(store.CommitMedia(rows[0] with { TargetVolume = root.Volume, Status = MediaWorkStatus.Ready }));
            Assert.True(store.CommitMedia(rows[1] with { TargetVolume = root.Volume, Status = MediaWorkStatus.Waiting,
                DueAt = DateTimeOffset.UtcNow.AddHours(1) }));
            Assert.True(store.CommitMedia(rows[2] with { TargetVolume = root.Volume, Status = MediaWorkStatus.Expired,
                HttpStatus = 404, Attempts = 1, ConsecutiveNotFound = 1 }));
        }

        using var lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        int hashes = 0;
        await using DownloadQueue queue = new(1, 1L << 30,
            new MediaStore(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes)))
        { DeferLegacyTargetChecks = true, CompletedMediaVerificationsPerMinute = 600 };
        await using Registry registry = new([], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);

        Assert.Equal(0, Volatile.Read(ref hashes));
        Assert.Equal(3, queue.DeferredLegacyTargetCount);

        queue.DeferLegacyTargetChecks = false;
        await TestWait.UntilAsync(() => queue.AutomaticStorageProgress == null);

        Assert.Equal(3, Volatile.Read(ref hashes));
        var restored = work.LoadMedia(Url, 1).ToDictionary(row => row.MediaIdentifier, StringComparer.Ordinal);
        Assert.Equal(MediaWorkStatus.Ready, restored["ready"].Status);
        Assert.Equal(MediaWorkStatus.Waiting, restored["waiting"].Status);
        Assert.Equal(MediaWorkStatus.Expired, restored["expired"].Status);
        Assert.All(restored.Values, row => Assert.Null(row.VerificationReceipt));

        File.WriteAllBytes(rows[0].DestinationPath, Bytes);
        var verified = await queue.MeasureStorageTargetAsync(restored["ready"], root, root.Path, CancellationToken.None)
            .WaitAsync(TestWait.Timeout);
        Assert.Equal(4, Volatile.Read(ref hashes));
        Assert.Equal(MediaWorkStatus.Succeeded, verified.Next.Status);
    }

    [UnixMediaReceiptFact]
    public Task ConfirmStorageHashesPublishedConflictWithoutAProvisionalReceipt() =>
        CheckConflictConfirmationAsync(legacy: false);

    [UnixMediaReceiptFact]
    public Task ConfirmStorageHashesPublishedConflictWithOnlyALegacySha256() =>
        CheckConflictConfirmationAsync(legacy: true);

    [UnixMediaReceiptFact]
    public Task ConfirmStorageKeepsLegacySha256WhenThePublishedConflictIsMissing() =>
        CheckConflictConfirmationAsync(legacy: true, missing: true);

    private static async Task CheckConflictConfirmationAsync(bool legacy, bool missing = false)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        string sha = Convert.ToHexStringLower(SHA256.HashData(Bytes));
        string actualName = $"a.{sha}.bin";
        string actualPath = Path.Combine(root.Path, actualName);
        var row = Assert.Single(WriteManifest(root.Path, ["a"], actualName));
        if (missing) File.Delete(actualPath);
        using var lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
        Assert.True(work.CommitMedia(legacy
            ? row with { CommittedAssetId = null, LegacyTarget = new(null, sha, null) }
            : row with { Status = MediaWorkStatus.Ready, TargetVolume = root.Volume }));

        System.Collections.Concurrent.ConcurrentQueue<string> hashes = new();
        using StubImageBoard board = new();
        await using DownloadQueue queue = new(1, 1L << 30,
            new MediaStore(File.Move, onFileHashStarting: hashes.Enqueue)) { DeferLegacyTargetChecks = true };
        if (legacy) await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        await using Registry registry = new([board], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);
        Assert.Empty(hashes);
        var before = Assert.Single(work.LoadMedia(Url, 1));
        Assert.Null(before.VerificationReceipt);
        if (legacy)
        {
            Assert.Null(before.CommittedAssetId);
            Assert.Null(before.TargetVolume);
            Assert.Equal(sha, before.LegacyTarget?.Sha256);
        }
        Assert.False(File.Exists(row.DestinationPath));

        var result = await registry.ConfirmStorageAsync(root, new Dictionary<string, long> { [Url] = 1 },
            progress: null, CancellationToken.None).WaitAsync(TestWait.Timeout);
        var saved = Assert.Single(work.LoadMedia(Url, 1));
        if (missing)
        {
            Assert.Empty(hashes);
            Assert.Equal(1, result.Missing);
            Assert.Equal(1, result.Scheduled);
            Assert.Equal(MediaWorkStatus.Ready, saved.Status);
            Assert.True(saved.ManualAttempt);
            Assert.Equal(sha, saved.LegacyTarget?.Sha256);
            Assert.Null(saved.VerificationReceipt);
            return;
        }

        Assert.Equal(actualPath, Assert.Single(hashes));
        Assert.Equal(0, result.Missing);
        Assert.Equal(0, result.Scheduled);
        Assert.Equal(0, result.Unresolved);
        Assert.Equal(MediaWorkStatus.Succeeded, saved.Status);
        var receipt = Assert.IsType<VerifiedMediaReceipt>(saved.VerificationReceipt);
        Assert.Equal(actualPath, receipt.Stamp.OriginalPath);
        Assert.Equal(root.Volume, receipt.Volume);
        Assert.Equal(row.CommittedAssetId, saved.CommittedAssetId);
        Assert.Equal(saved.CommittedAssetId, receipt.Stamp.AssetId);
        Assert.Null(receipt.ProvisionalUntil);
    }

    [UnixMediaReceiptFact]
    public async Task ReconfirmingTheSameRootDuringTheFirstHashKeepsTheReceiptScheduled()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        var row = Assert.Single(WriteManifest(downloads.Path, "a"));
        var stamp = Assert.IsType<VerifiedOriginalStamp>(new MediaStore.LegacyTargetManifest()
            .CaptureLinuxStamp(row, CancellationToken.None, upgrade: true));
        var now = DateTimeOffset.UtcNow;
        using (var seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, seed);
            store.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
            Assert.True(store.CommitMedia(row with { TargetVolume = root.Volume,
                VerificationReceipt = new(stamp, root.Volume, now.AddMinutes(-1), now) }));
        }

        using var lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        TaskCompletionSource hashing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        int hashes = 0;
        await using DownloadQueue queue = new(1, 1L << 30, new MediaStore(File.Move, onFileHashStarting: _ =>
        {
            if (Interlocked.Increment(ref hashes) != 1) return;
            hashing.TrySetResult();
            if (!release.Wait(TestWait.Timeout)) throw new TimeoutException("The root confirmation did not release the first hash.");
        }), timeProvider: new Clock(now)) { DeferLegacyTargetChecks = true };
        await using Registry registry = new([], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);

        queue.DeferLegacyTargetChecks = false;
        try
        {
            await hashing.Task.WaitAsync(TestWait.Timeout);
            using var admission = lease.Admission.EnterStoreWriter();
            await registry.ApplyOptionsAdmittedAsync(new() { DownloadPath = root.Path, ConfirmedDownloadRoot = root },
                persistSession: false, commitSettings: null, admission: admission, reconfirmedRoot: true).WaitAsync(TestWait.Timeout);
            Assert.Equal(now, Assert.Single(work.LoadMedia(Url, 1)).VerificationReceipt!.ProvisionalUntil);
        }
        finally { release.Set(); }

        await TestWait.UntilAsync(() => Assert.Single(work.LoadMedia(Url, 1)).VerificationReceipt is { ProvisionalUntil: null });
        Assert.Equal(2, hashes);
    }

    [UnixMediaReceiptFact]
    public Task FirstHashRetriesAfterRemountWithoutRestart() => CheckFirstHashRetryAsync(changeDuringRead: false, missingOnRemount: false);

    [UnixMediaReceiptFact]
    public Task MissingFileAfterRemountClearsReceiptWithoutRestart() => CheckFirstHashRetryAsync(changeDuringRead: false, missingOnRemount: true);

    [UnixMediaReceiptFact]
    public Task FileReplacedDuringFirstHashKeepsReceiptUntilStableRead() => CheckFirstHashRetryAsync(changeDuringRead: true, missingOnRemount: false);

    private static async Task CheckFirstHashRetryAsync(bool changeDuringRead, bool missingOnRemount)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        var row = Assert.Single(WriteManifest(downloads.Path, "a"));
        var stamp = Assert.IsType<VerifiedOriginalStamp>(new MediaStore.LegacyTargetManifest()
            .CaptureLinuxStamp(row, CancellationToken.None, upgrade: true));
        BudgetTime clock = new();
        var now = clock.GetUtcNow();
        var provisional = new VerifiedMediaReceipt(stamp, root.Volume, now.AddMinutes(-1), now);
        using (var seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, seed);
            store.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
            Assert.True(store.CommitMedia(row with { TargetVolume = root.Volume, VerificationReceipt = provisional }));
        }

        using var lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        int hashes = 0, volumeProbes = 0, mounted = changeDuringRead ? 1 : 0;
        string replacement = row.DestinationPath + ".replacement";
        if (changeDuringRead) File.WriteAllBytes(replacement, Bytes);
        await using DownloadQueue queue = new(1, 1L << 30,
            new MediaStore(File.Move, onFileHashStarting: _ =>
            {
                if (Interlocked.Increment(ref hashes) == 1 && changeDuringRead)
                    File.Move(replacement, row.DestinationPath, overwrite: true);
            }), timeProvider: clock) { DeferLegacyTargetChecks = true };
        queue.TargetGate.VolumeOverride = _ =>
        {
            Interlocked.Increment(ref volumeProbes);
            return Volatile.Read(ref mounted) != 0 ? root.Volume : "fixture:offline-volume";
        };
        await using Registry registry = new([], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);
        Assert.Empty(registry.Threads);

        queue.DeferLegacyTargetChecks = false;
        await TestWait.UntilAsync(() => Volatile.Read(ref volumeProbes) > 0 && queue.AutomaticStorageProgress == null);
        MediaWork Read() => Assert.Single(work.LoadMedia(Url, 1));
        MediaWork preserved = Read();
        Assert.Equal(changeDuringRead ? 1 : 0, Volatile.Read(ref hashes));
        Assert.Equal(MediaWorkStatus.Succeeded, preserved.Status);
        Assert.Equal(root.Volume, preserved.TargetVolume);
        Assert.Equal(provisional, preserved.VerificationReceipt);
        Assert.Equal(1, queue.GetVerificationDiagnostics().PendingProvisionalRenewals);

        if (missingOnRemount) File.Delete(row.DestinationPath);
        Volatile.Write(ref mounted, 1);
        await clock.WaitForTimerAtAsync(DownloadTargetGate.RecheckInterval);
        clock.Advance(DownloadTargetGate.RecheckInterval);

        if (missingOnRemount)
        {
            await TestWait.UntilAsync(() => Read().Status == MediaWorkStatus.NeedsIntervention);
            MediaWork demoted = Read();
            Assert.Null(demoted.TargetVolume);
            Assert.Null(demoted.VerificationReceipt);
            Assert.Equal(0, Volatile.Read(ref hashes));
        }
        else
        {
            await TestWait.UntilAsync(() => Read().VerificationReceipt is { ProvisionalUntil: null });
            Assert.Equal(MediaWorkStatus.Succeeded, Read().Status);
            Assert.Equal(root.Volume, Read().TargetVolume);
            Assert.Equal(changeDuringRead ? 2 : 1, Volatile.Read(ref hashes));
        }
    }

    [UnixMediaReceiptFact]
    public async Task ReconfirmingRootWhileProvisionalRenewalIsPausedPreservesItsFirstHash()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        var row = Assert.Single(WriteManifest(downloads.Path, "a"));
        var stamp = Assert.IsType<VerifiedOriginalStamp>(new MediaStore.LegacyTargetManifest()
            .CaptureLinuxStamp(row, CancellationToken.None, upgrade: true));
        var now = DateTimeOffset.UtcNow;
        using (var seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, seed);
            store.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
            Assert.True(store.CommitMedia(row with { TargetVolume = root.Volume,
                VerificationReceipt = new(stamp, root.Volume, now.AddMinutes(-1), now) }));
        }

        using var lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        TaskCompletionSource hashing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        int hashes = 0;
        await using DownloadQueue queue = new(1, 1L << 30, new MediaStore(File.Move, onFileHashStarting: _ =>
        {
            if (Interlocked.Increment(ref hashes) != 1) return;
            hashing.TrySetResult();
            if (!release.Wait(TestWait.Timeout)) throw new TimeoutException("The pause transition did not release the first hash.");
        }), timeProvider: new Clock(now)) { DeferLegacyTargetChecks = true };
        await using Registry registry = new([], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);

        queue.DeferLegacyTargetChecks = false;
        try
        {
            await hashing.Task.WaitAsync(TestWait.Timeout);
            await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
            release.Set();
            await TestWait.UntilAsync(() => queue.DeferredLegacyTargetCount == 1);

            using (var admission = lease.Admission.EnterStoreWriter())
                await registry.ApplyOptionsAdmittedAsync(new() { DownloadPath = root.Path, ConfirmedDownloadRoot = root },
                    persistSession: false, commitSettings: null, admission: admission, reconfirmedRoot: true).WaitAsync(TestWait.Timeout);

            await queue.SetPausedAsync(false).WaitAsync(TestWait.Timeout);
        }
        finally { release.Set(); }

        await TestWait.UntilAsync(() => Assert.Single(work.LoadMedia(Url, 1)).VerificationReceipt is { ProvisionalUntil: null });
        Assert.Equal(2, Volatile.Read(ref hashes));
    }

    [UnixMediaReceiptFact]
    public async Task BackwardClockSkewBeyondTimerLimitDoesNotFaultTheStorageLane()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        var root = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(downloads.Path));
        var row = Assert.Single(WriteManifest(downloads.Path, "a"));
        var stamp = Assert.IsType<VerifiedOriginalStamp>(new MediaStore.LegacyTargetManifest()
            .CaptureLinuxStamp(row, CancellationToken.None, upgrade: true));
        var now = DateTimeOffset.UtcNow;
        using (var seed = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, seed);
            store.CommitIntent(new() { Url = Url, OutputRoot = root.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed });
            Assert.True(store.CommitMedia(row with { TargetVolume = root.Volume,
                VerificationReceipt = new(stamp, root.Volume, now, now.AddHours(24)) }));
        }

        using var lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        Clock clock = new(now);
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock) { DeferLegacyTargetChecks = true };
        await using Registry registry = new([], queue, root.Path, TimeSpan.FromHours(1), 60,
            persistSession: false, workStore: work) { ConfirmedDownloadRoot = root };
        await registry.StartAsync(lease).WaitAsync(TestWait.Timeout);

        // Step the clock back > 49.7 days so the queued provisional renewal's delay exceeds .NET's timer ceiling.
        TaskCompletionSource<TimeSpan> scheduledWait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.OnCreateTimer = due => scheduledWait.TrySetResult(due);
        clock.SetUtcNow(now.AddDays(-60));
        queue.DeferLegacyTargetChecks = false;

        TimeSpan waited = await scheduledWait.Task.WaitAsync(TestWait.Timeout);
        Assert.Equal(TimeSpan.FromDays(7), waited);

        MediaWork saved = Assert.Single(work.LoadMedia(Url, 1));
        var measured = await queue.MeasureStorageTargetAsync(saved, root, root.Path, CancellationToken.None)
            .WaitAsync(TestWait.Timeout);
        Assert.Equal(MediaWorkStatus.Succeeded, measured.Next.Status);
        await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
    }

    [UnixMediaReceiptFact]
    public void EveryAvailableOldStampMustAgreeAndSizeAloneNeverQualifies()
    {
        using TempDirectory directory = new();
        var row = Assert.Single(WriteManifest(directory.Path, "a"));
        var cache = new MediaStore.LegacyTargetManifest();
        var stamp = Assert.IsType<VerifiedOriginalStamp>(Capture(row));
        var weak = stamp with { File = stamp.File.WithoutReceiptVersion, Manifest = stamp.Manifest.WithoutReceiptVersion };
        var old = new VerifiedMediaReceipt(weak, "volume", DateTimeOffset.UnixEpoch);
        Assert.Equal(stamp, Capture(row with { VerificationReceipt = old }));
        foreach (var changed in new[] { weak.File with { Device = -1 }, weak.File with { Inode = -1 },
            weak.File with { Size = 0 }, weak.File with { ModifiedNanoseconds = -1 } })
        {
            Assert.Null(Capture(row with { VerificationReceipt = old with { Stamp = weak with { File = changed } } }));
            Assert.Null(Capture(row with { LegacyTarget = new(changed, Convert.ToHexStringLower(SHA256.HashData(Bytes)), null) }));
        }
        Assert.Null(Capture(row with { VerificationReceipt = old with { Stamp = weak with { Manifest = weak.Manifest with { Inode = -1 } } } }));
        Assert.Null(Capture(row with { CommittedAssetId = new string('0', 64) }));
        Assert.Null(Capture(row with { ExpectedSha256 = new string('0', 64) }));
        using (var writer = File.Open(row.DestinationPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            Assert.Null(Capture(row));
        File.WriteAllBytes(row.DestinationPath, [1]);
        Assert.Null(Capture(row));
        File.Delete(Path.Combine(directory.Path, MediaStore.ManifestFileName));
        File.WriteAllBytes(row.DestinationPath, Bytes);
        Assert.Null(Capture(row with { ExpectedSize = Bytes.Length, CommittedAssetId = null }));

        VerifiedOriginalStamp? Capture(MediaWork saved) => cache.CaptureLinuxStamp(saved, CancellationToken.None, upgrade: true);
    }

    private static MediaWork[] WriteManifest(string directory, params string[] ids) => WriteManifest(directory, ids, null);

    private static MediaWork[] WriteManifest(string directory, string[] ids, string? actualName)
    {
        Dictionary<string, object> entries = new();
        List<MediaWork> rows = new();
        string sha = Convert.ToHexStringLower(SHA256.HashData(Bytes));
        foreach (string id in ids)
        {
            string name = id + ".bin", url = "https://stub.test/" + name;
            string path = Path.Combine(directory, name);
            string published = actualName ?? name;
            File.WriteAllBytes(Path.Combine(directory, published), Bytes);
            entries[name] = new { MediaIdentifier = id, Variant = "original", SourceUrl = url, FileName = published, Length = Bytes.Length, Sha256 = sha };
            string asset = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { name, id, published, sha })));
            rows.Add(new() { ResourceUrl = Url, Generation = 1, MediaIdentifier = id, DestinationPath = path,
                DownloadUrl = url, Status = MediaWorkStatus.Succeeded, CommittedAssetId = asset });
        }
        File.WriteAllText(Path.Combine(directory, MediaStore.ManifestFileName), JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        return rows.ToArray();
    }
}
