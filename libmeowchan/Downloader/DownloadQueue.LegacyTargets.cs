namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

public partial class DownloadQueue
{
    internal volatile StorageConfirmationResult? LatestStorageConfirmation;

    internal bool RestoreLegacyTargets(WorkResource owner, IThread? thread, IReadOnlyList<MediaWork> media,
        DownloadRootBinding? root, string configuredPath, ProfileAdmissionToken? admission, CancellationToken token,
        StorageConfirmationResult? bulk = null)
    {
        List<(MediaWork Old, MediaWork Next)> changes = new();
        var manifest = new MediaStore.LegacyTargetManifest();
        foreach (MediaWork row in media)
        {
            if (!row.NeedsStorageCheck) continue;
            token.ThrowIfCancellationRequested();
            MediaWork next = CheckStoredTarget(row, root, configuredPath, token, out bool missing, manifest, classifyMissing: bulk != null);
            if (bulk != null)
            {
                if (missing) bulk.TrackMissing(row);
                if (missing && thread != null)
                {
                    next = row with { TargetVolume = root!.Volume, Status = MediaWorkStatus.Ready, ManualAttempt = true,
                        DueAt = null, LegacyTarget = null, VerificationReceipt = null,
                        LocalOriginal = null, ResumeReceipt = row.TargetVolume == root.Volume ? row.ResumeReceipt : null };
                }
                else if (next.Status != MediaWorkStatus.Succeeded)
                {
                    bulk.Unresolved++;
                    // A retry already waiting for this folder must not fetch over an unverified occupant.
                    if (next.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting
                        && IsUnderRoot(next.DestinationPath, root!.Path) && File.Exists(next.DestinationPath))
                        next = next with { Status = MediaWorkStatus.NeedsIntervention, ManualAttempt = false, DueAt = null };
                }
            }
            if (next != row || bulk != null && missing && thread != null) changes.Add((row, next));
        }
        if (changes.Count == 0) return false;

        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        List<MediaWork> committed;
        bool scheduled = false;
        using (access.Enter(owner.Url))
        {
            // A live worker owns its result. A scheduler or waiter that has not started yet
            // will validate the replaced row again before transferring.
            token.ThrowIfCancellationRequested();
            changes.RemoveAll(change =>
            {
                var row = change.Next;
                bool busy = false;
                if (thread != null)
                {
                    var key = Prepare(thread, row.MediaIdentifier, row.Variant, row.DestinationPath).Job;
                    lock (_stateLock) busy = _jobs.ContainsKey(key);
                }
                // Files earlier in the batch may have changed while later ones were hashed.
                if (!busy && CanPublishStorageCheck(row, configuredPath, root)) return false;
                if (bulk != null && row.Status is MediaWorkStatus.Succeeded or MediaWorkStatus.Ready) bulk.Unresolved++;
                return true;
            });
            if (changes.Count == 0) return false;
            if (store is WorkStateStore sqlite && admission != null)
                committed = sqlite.CommitLegacyTargets(changes, admission);
            else
            {
                committed = new();
                foreach (var (old, next) in changes)
                    if (access.TryCommitMedia(next, old, admission)) committed.Add(next);
            }
            if (bulk != null && committed.Count < changes.Count)
            {
                var published = committed.Select(MediaWorkKey.Of).ToHashSet();
                bulk.Unresolved += changes.Count(change => change.Next.Status is (MediaWorkStatus.Succeeded or MediaWorkStatus.Ready)
                    && !published.Contains(MediaWorkKey.Of(change.Old)));
            }
            foreach (MediaWork row in committed)
            {
                if (row.Status == MediaWorkStatus.Succeeded)
                {
                    bulk?.RecordAdopted();
                    if (thread != null) RetireAdoptedSchedule(Prepare(thread, row.MediaIdentifier, row.Variant, row.DestinationPath).Job);
                }
                else if (thread != null && row.Status == MediaWorkStatus.NeedsIntervention)
                {
                    var key = Prepare(thread, row.MediaIdentifier, row.Variant, row.DestinationPath).Job;
                    lock (_stateLock) if (_scheduled.Remove(key)) SignalScheduleLocked();
                }
                else if (bulk != null && row is { ManualAttempt: true, Status: MediaWorkStatus.Ready } && thread != null)
                {
                    scheduled = true;
                    bulk.Scheduled++;
                    var item = RestoreItem(thread, row, explicitRetry: true);
                    lock (_stateLock)
                    {
                        if (ItemOwnerCurrentLocked(item, owner))
                        {
                            var key = Prepare(item).Job;
                            _quarantined.Remove(key);
                            _scheduled[key] = new ScheduledWork(item, row);
                            SignalScheduleLocked();
                        }
                    }
                }
            }
        }
        if (thread is BaseThread live)
        {
            foreach (MediaWork row in committed)
                if (row.Status == MediaWorkStatus.Succeeded)
                    live.MarkMediaAsDownloaded(row.MediaIdentifier, row.DestinationPath, row.Variant);
        }
        return scheduled;
    }

    internal async Task ReconcileUnobservedTargetsAsync(BaseThread thread, ThreadWorkSnapshot journal,
        IReadOnlyList<DownloadItem> selected, CancellationToken token)
    {
        if (_workStore == null) return;
        var observed = selected.Select(item => (item.MediaIdentifier, item.Variant, item.DestinationPath)).ToHashSet();
        foreach (MediaWork row in journal.Media)
        {
            token.ThrowIfCancellationRequested();
            if (!row.NeedsStorageCheck || observed.Contains((row.MediaIdentifier, row.Variant, row.DestinationPath)) || !File.Exists(row.DestinationPath)) continue;
            var item = RestoreItem(thread, row);
            if (!await WaitForProducerAsync(token, thread).ConfigureAwait(false)) return;
            using var routing = await thread.EnterChanMediaAdmissionAsync(token).ConfigureAwait(false);
            try
            {
                using var transition = await EnterDurableAsync(item, cancellationToken: token).ConfigureAwait(false);
                var key = Prepare(item).Job;
                WorkResource? owner;
                lock (_stateLock)
                    if (!_workOwners.TryGetValue(thread, out owner) || !ItemOwnerCurrentLocked(item, owner)
                        || CleanupWaitLocked(item) != null || _jobs.ContainsKey(key)) continue;
                if (GetQueueProfileError(item, transition.Admission, out _, requireToken: true) == null
                    && WorkStateComparison.Equal(FindMedia(_workStore, owner, item), row))
                    ReconcileObservedTarget(item, owner, row, key, transition.Admission, token);
            }
            catch (ProducerSuspendedException) { return; }
        }
    }

    private bool ReconcileObservedTarget(DownloadItem item, WorkResource owner, MediaWork row, JobIdentity key,
        ProfileAdmissionToken? admission, CancellationToken token)
    {
        var thread = item.Thread as BaseThread;
        var recovered = CheckStoredTarget(row, item.ConfirmedChanRoot ?? thread?.ConfirmedChanRoot,
            thread?.MediaOutputRoot ?? owner.OutputRoot, token, out _);
        if (recovered == row) return false;
        if (WorkStateAccess.For(_workStore!).TryCommitMedia(recovered, row, admission))
        {
            if (recovered.Status == MediaWorkStatus.Succeeded)
            {
                RetireAdoptedSchedule(key);
                LatestStorageConfirmation?.RecordSaved(recovered, fromNetwork: false);
                if (thread != null) thread.MarkMediaAsDownloaded(row.MediaIdentifier, row.DestinationPath, row.Variant);
                else item.Thread.MarkMediaAsDownloaded(row.MediaIdentifier, row.DestinationPath);
            }
            _changes.Signal();
        }
        return true;
    }

    private void RetireAdoptedSchedule(JobIdentity key)
    {
        MediaDownloadPartial? partial;
        lock (_stateLock)
        {
            if (_scheduled.Remove(key)) SignalScheduleLocked();
            _downloadPartials.Remove(key, out partial);
            _quarantined.Remove(key);
        }
        if (partial != null) _mediaStore.DiscardDownloadPartial(partial);
    }

    private bool CanPublishStorageCheck(MediaWork row, string configuredPath, DownloadRootBinding? root)
    {
        if (row.Status != MediaWorkStatus.Succeeded && !row.ManualAttempt || row.RequiresTargetConfirmation) return true;
        string path = row.DestinationPath;
        try
        {
            string directory = Path.GetDirectoryName(path)!;
            string rootPath = root?.Path ?? configuredPath;
            if (!Directory.Exists(rootPath) || ProfileSnapshot.FindLinkedEntry(path) != null
                || _targets.ReadVolume(rootPath) != row.TargetVolume || _targets.ReadVolume(directory) != row.TargetVolume
                || LegacyTrashMediaAccess.IsReserved((_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory, path))
                return false;
            if (row.Status == MediaWorkStatus.Succeeded)
                return row.LegacyTarget?.File is { } file && RegularProfileFile.TryGetIdentity(path) == file;
            return Directory.Exists(directory) ? !RegularProfileFile.TryGetEntryAttributes(path, out _)
                : DownloadVolumeIdentity.FindExistingDirectory(directory) != null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private void RecheckBoundLegacyTarget(DownloadItem item, MediaWork row, ProfileAdmissionToken? admission, CancellationToken token)
    {
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        string directory = TargetPath(item);
        // This generation already owns a volume for this exact path, independent of later settings changes.
        DownloadRootBinding bound = new(directory, row.TargetVolume!);
        MediaWork next = InspectOriginal(row, directory, bound, token, null, out _) ?? UnconfirmedLegacyTarget(row);
        using (EnterDurable(item, admission, continuation: true))
        {
            token.ThrowIfCancellationRequested();
            if (!CanRunDurableLocked(item, admission, row) || !access.TryCommitMedia(next, row, admission)) return;
        }
        if (next.RequiresTargetConfirmation && item.Thread is BaseThread thread)
            thread.MarkMediaPending(item.MediaIdentifier, item.DestinationPath, item.Variant);
    }

    private static bool IsUnderRoot(string path, string root) => Path.GetDirectoryName(path) is { } directory
        && ProfileSnapshot.PathComparer.Equals(path, Path.GetFullPath(path))
        && DownloadTargetGate.IsInside(directory, root, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private MediaWork CheckStoredTarget(MediaWork row, DownloadRootBinding? root,
        string configuredPath, CancellationToken token, out bool missing, MediaStore.LegacyTargetManifest? manifest = null, bool classifyMissing = false)
    {
        missing = false;
        // An INT-R4 retry recorded the volume for this exact destination. It can prove this
        // row under the current configured root even when the profile predates root bindings.
        bool hasConfirmedRoot = root != null;
        if (root == null && !string.IsNullOrWhiteSpace(row.TargetVolume))
            root = new(configuredPath, row.TargetVolume);
        string path = row.DestinationPath;
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (root != null && directory != null && IsUnderRoot(path, root.Path) && (classifyMissing || File.Exists(path))
                && InspectOriginal(row, directory, root, token, manifest, out missing, hasConfirmedRoot) is { } saved)
                return saved;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        return row.CanRecoverLegacyTarget ? UnconfirmedLegacyTarget(row) : row;
    }

    private MediaWork? InspectOriginal(MediaWork row, string directory, DownloadRootBinding root, CancellationToken token,
        MediaStore.LegacyTargetManifest? manifest, out bool missing, bool hasConfirmedRoot = false)
    {
        missing = false;
        string path = row.DestinationPath;
        string? profile = (_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory;
        try
        {
            if (!hasConfirmedRoot && row.VerificationReceipt is { } receipt && receipt.Volume != root.Volume
                || !MediaStore.IsStorageTargetName(Path.GetFileName(path)) || ProfileSnapshot.FindLinkedEntry(path) != null
                || !Directory.Exists(root.Path) || _targets.ReadVolume(root.Path) != root.Volume
                || _targets.ReadVolume(directory) != root.Volume || LegacyTrashMediaAccess.IsReserved(profile, path)) return null;
            // Windows distinguishes a missing directory from a missing leaf in GetEntryAttributes.
            if (!Directory.Exists(directory) || !RegularProfileFile.TryGetEntryAttributes(path, out _))
            {
                missing = DownloadVolumeIdentity.FindExistingDirectory(directory) != null;
                return null;
            }
            if (_mediaStore.IdentifyLegacyOriginal(row, manifest, token) is not { } proof
                || ProfileSnapshot.FindLinkedEntry(path) != null || _targets.ReadVolume(directory) != root.Volume
                || RegularProfileFile.TryGetIdentity(path) != proof.File) return null;
            return row with { TargetVolume = root.Volume, Status = MediaWorkStatus.Succeeded,
                LegacyTarget = new(proof.File, proof.Sha256, _timeProvider.GetUtcNow()), DueAt = null,
                ManualAttempt = false, Attempts = 0, ConsecutiveNotFound = 0, Failure = null, FailureReason = null,
                HttpStatus = null, ResumeReceipt = null, VerificationReceipt = null,
                LocalOriginal = row.LocalOriginal?.FileIdentity == proof.File ? row.LocalOriginal : null };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException) { return null; }
    }

    private static MediaWork UnconfirmedLegacyTarget(MediaWork row) => row with
    {
        Status = MediaWorkStatus.NeedsIntervention, TargetVolume = null, LegacyTarget = new(null, row.LegacyTarget?.Sha256, null),
        DueAt = null
    };
}
