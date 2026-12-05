namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

public partial class DownloadQueue
{
    internal void RestoreLegacyTargets(WorkResource owner, IThread? thread, IReadOnlyList<MediaWork> media, DownloadRootBinding? root,
        ProfileAdmissionToken? admission, CancellationToken token)
    {
        List<(MediaWork Old, MediaWork Next)>? changes = null;
        var manifest = new MediaStore.LegacyTargetManifest();
        foreach (MediaWork row in media)
        {
            if (!row.CanRecoverLegacyTarget) continue;
            token.ThrowIfCancellationRequested();
            MediaWork next = CheckLegacyTarget(row, owner, thread, root, token, manifest);
            if (next != row) (changes ??= new()).Add((row, next));
        }
        if (changes == null) return;

        // All rows came from one owner's snapshot. Validate the generation and exact old
        // payloads at publication. No file reads under a SQLite write transaction.
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        using var fence = access.Enter(changes[0].Old.ResourceUrl);
        if (store is WorkStateStore sqlite && admission != null)
            sqlite.CommitLegacyTargets(changes, admission);
        else
            foreach (var (old, next) in changes) access.TryCommitMedia(next, old, admission);
    }

    private void RecheckBoundLegacyTarget(DownloadItem item, MediaWork row, ProfileAdmissionToken? admission, CancellationToken token)
    {
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        string directory = TargetPath(item);
        // This generation already owns a volume for this exact path, independent of later settings changes.
        DownloadRootBinding bound = new(directory, row.TargetVolume!);
        MediaWork next = CheckOriginalOnVolume(row, directory, bound, token);
        using (EnterDurable(item, admission, continuation: true))
        {
            token.ThrowIfCancellationRequested();
            if (!CanRunDurableLocked(item, admission, row) || !access.TryCommitMedia(next, row, admission)) return;
        }
        if (next.RequiresTargetConfirmation && item.Thread is BaseThread thread)
            thread.MarkMediaPending(item.MediaIdentifier, item.DestinationPath, item.Variant);
    }

    private MediaWork CheckLegacyTarget(MediaWork row, WorkResource owner, IThread? thread, DownloadRootBinding? root,
        CancellationToken token, MediaStore.LegacyTargetManifest? manifest = null)
    {
        string path = row.DestinationPath;
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (root != null && !string.IsNullOrWhiteSpace(root.Volume) && directory != null
                && ProfileSnapshot.PathComparer.Equals(path, Path.GetFullPath(path))
                && DownloadTargetGate.IsInside(directory, root.Path, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && (ProfileSnapshot.PathComparer.Equals(ProfileLease.NormalizeDirectory(owner.OutputRoot), root.Path)
                    || thread != null && ProfileSnapshot.PathComparer.Equals(StorageLayout.FindThreadRoot(directory, thread), root.Path)))
            {
                using MeowChan.Diagnostics.PerformanceReadScope legacyRead = MeowChan.Diagnostics.PerformanceReadScope.BeginIfActive();
                try { return CheckOriginalOnVolume(row, directory, root, token, manifest); }
                finally
                {
                    if (legacyRead.Bytes > 0)
                        MeowChan.Diagnostics.PerformanceWorkCounters.Shared.AddLegacyTarget(legacyRead.Bytes);
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { }
        return UnconfirmedLegacyTarget(row);
    }

    private MediaWork CheckOriginalOnVolume(MediaWork row, string directory, DownloadRootBinding root, CancellationToken token,
        MediaStore.LegacyTargetManifest? manifest = null)
    {
        string path = row.DestinationPath;
        string? profile = (_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory;
        try
        {
            if ((row.VerificationReceipt == null || row.VerificationReceipt.Volume == root.Volume)
                && ProfileSnapshot.FindLinkedEntry(path) == null && !LegacyTrashMediaAccess.IsReserved(profile, path)
                && _targets.ReadVolume(root.Path) == root.Volume && _targets.ReadVolume(directory) == root.Volume
                && _mediaStore.IdentifyLegacyOriginal(row, manifest, token) is { } proof
                && ProfileSnapshot.FindLinkedEntry(path) == null && _targets.ReadVolume(directory) == root.Volume
                && RegularProfileFile.TryGetIdentity(path) == proof.File)
                return row with { TargetVolume = root.Volume, Status = MediaWorkStatus.Succeeded,
                    LegacyTarget = new(proof.File, proof.Sha256, _timeProvider.GetUtcNow()), DueAt = null };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException)
        {
            // An inaccessible or ambiguous saved target remains available for explicit confirmation.
        }
        return UnconfirmedLegacyTarget(row);
    }

    private static MediaWork UnconfirmedLegacyTarget(MediaWork row) => row with
    {
        Status = MediaWorkStatus.NeedsIntervention, TargetVolume = null, LegacyTarget = new(null, row.LegacyTarget?.Sha256, null),
        DueAt = null
    };
}
