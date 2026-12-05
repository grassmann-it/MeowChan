namespace MeowChan.Downloader;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Boards.Base;
using MeowChan.Persistence;
using MeowChan.Storage;

public partial class DownloadQueue
{
    internal const int CompletedMediaVerificationMinHours = 1;
    internal const int CompletedMediaVerificationDefaultHours = 72;
    internal const int CompletedMediaVerificationMaxHours = 30 * 24;
    internal const int CompletedMediaVerificationsMinPerMinute = 1;
    internal const int CompletedMediaVerificationsDefaultPerMinute = 60;
    internal const int CompletedMediaVerificationsMaxPerMinute = 600;

    private int _completedMediaVerificationHours = CompletedMediaVerificationDefaultHours;
    internal int CompletedMediaVerificationHours
    {
        get => Volatile.Read(ref _completedMediaVerificationHours);
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, CompletedMediaVerificationMinHours);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, CompletedMediaVerificationMaxHours);
            Volatile.Write(ref _completedMediaVerificationHours, value);
        }
    }

    private int _completedMediaVerificationsPerMinute = CompletedMediaVerificationsDefaultPerMinute;
    private long? _lastCompletedMediaVerification;
    internal int CompletedMediaVerificationsPerMinute
    {
        get { lock (_stateLock) return _completedMediaVerificationsPerMinute; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, CompletedMediaVerificationsMinPerMinute);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, CompletedMediaVerificationsMaxPerMinute);
            lock (_stateLock)
            {
                _completedMediaVerificationsPerMinute = value;
                if (_scheduleTask != null) SignalScheduleLocked();
            }
        }
    }

    // Called with the resource fence and after the authoritative owner's generation and intent were checked.
    private bool HasVerifiedMediaReceipt(DownloadItem item, WorkResource owner, MediaWork saved, DateTimeOffset now,
        out bool repairNeeded)
    {
        repairNeeded = false;
        if (saved.VerificationReceipt is not { Stamp: { } stamp } receipt || saved.CommittedAssetId == null
            || saved.CommittedAssetId != stamp.AssetId || saved.TargetVolume == null || receipt.Volume != saved.TargetVolume)
        {
            // Absence of the nominal file is enough to prioritize verification, never to attest it.
            repairNeeded = RegularProfileFile.TryGetIdentity(item.DestinationPath) == null;
            return false;
        }
        lock (_stateLock)
            if (!ItemOwnerCurrentLocked(item, owner)) return false;

        string directory = TargetPath(item);
        string path = stamp.OriginalPath;
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)
            || !ProfileSnapshot.PathComparer.Equals(Path.GetDirectoryName(path), directory)
            || _targets.ReadVolume(directory) != receipt.Volume
            || LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, path))
            return false;
        // A changed or unprovable original takes the repair lane; ordinary renewal or a changed manifest
        // uses the background lane. After restart only the journal's manifest revision counts.
        bool matches = stamp.Matches(_mediaStore.FindVerifiedManifest(item), out repairNeeded);
        TimeSpan age = now - receipt.VerifiedAt;
        if (!matches || age < TimeSpan.Zero || age >= TimeSpan.FromHours(CompletedMediaVerificationHours)) return false;
        repairNeeded = item.Thread is BaseThread thread && !thread.IsMediaDownloaded(item.MediaIdentifier, item.Variant, item.DestinationPath);
        return !repairNeeded;
    }

    // The local reuse locator is not a hash-skipping receipt. Preserve it using the file
    // actually hashed by the restore, even on filesystems without a durable change sequence.
    private static LocalOriginalReceipt? RetainedLocalOriginal(MediaWork previous, MediaCommitResult committed)
    {
        if (!committed.Reused || previous.LocalOriginal is not { } receipt || previous.CommittedAssetId != committed.AssetId
            || !string.Equals(receipt.Sha256, committed.Sha256, StringComparison.OrdinalIgnoreCase)
            || receipt.FileIdentity.Size != committed.Length
            || !string.Equals(receipt.Name, Path.GetFileName(committed.Path), StringComparison.Ordinal))
            return null;
        return committed.MeasuredFile == receipt.FileIdentity ? receipt : null;
    }

    private void ScheduleCompletedMediaVerification(DownloadItem item, WorkResource owner, MediaWork row, JobIdentity key)
    {
        // A watch that still polls proposes its unverified files again at its next check. Only such a proposal may
        // be left out while the schedule is full; a finished or one-time watch would not come back with it.
        bool proposesAgain = owner.Source == ThreadSourceStateValue.Active && !owner.ArchiveOnce;
        lock (_stateLock)
        {
            if (!ItemOwnerCurrentLocked(item, owner) || _jobs.ContainsKey(key)) return;
            if (_scheduled.TryGetValue(key, out ScheduledWork? scheduled) && scheduled.Work == row) return;
            if (scheduled == null && proposesAgain && CompletedMediaVerificationBacklogFullLocked)
            {
                _completedMediaVerificationsLeftToNextCheck++;
                return;
            }
            _scheduled[key] = new ScheduledWork(item, row, VerifyCompleted: true);
            SignalScheduleLocked();
        }
    }

    private bool CanStartCompletedMediaVerificationLocked =>
        !_paused && !_deferCompletedMediaVerification
        && _activeDownloads == 0 && _pendingDownloads.Count == 0 && _admissionWaiters.Count == 0
        && _reservedExternalAdmissions == 0 && _reservedSuccessors == 0
        && !_interruptedDownloads.Any(job => job.Verification != null || !IsTargetBlocked(job.Item, job.FullTransferDemand));

    private TimeSpan CompletedMediaVerificationDelayLocked() => _lastCompletedMediaVerification is long last
        ? TimeSpan.FromTicks((TimeSpan.TicksPerMinute + _completedMediaVerificationsPerMinute - 1)
            / _completedMediaVerificationsPerMinute) - _timeProvider.GetElapsedTime(last)
        : TimeSpan.Zero;

    private async Task TryStartCompletedMediaVerificationAsync(ScheduledWork scheduled)
    {
        DownloadItem item = scheduled.Item;
        using Transition transition = await EnterDurableAsync(item, cancellationToken: StoppingToken).ConfigureAwait(false);
        if (!CanRenewCompletedMedia(item.Thread)
            || !PrepareQueueProfile(ref item, transition.Admission, out _, scheduled: true)
            || !CanRunDurableLocked(item, transition.Admission, scheduled.Work))
        {
            ReleaseScheduledWork(scheduled);
            return;
        }

        if (!TryEnqueuePrepared(item, Prepare(item), out bool busy, fromWaiter: false,
                admission: transition.Admission, verification: scheduled) && !busy)
            ReleaseScheduledWork(scheduled);
    }
}
