namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

public partial class DownloadQueue
{
    internal const int CompletedMediaVerificationMinHours = 1;
    internal const int CompletedMediaVerificationDefaultHours = 24;
    internal const int CompletedMediaVerificationMaxHours = 168;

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

    private sealed record VerifiedMediaReceipt(VerifiedOriginalStamp Stamp, string AssetId,
        string? AcquisitionKey, IReadOnlyList<AttachmentRevisionReference> References, long VerifiedAt);

    // Per live watch and generation. Only access the dictionaries with _stateLock held.
    private readonly ConditionalWeakTable<IThread, Dictionary<MediaWorkKey, VerifiedMediaReceipt>> _verifiedMediaReceipts = new();

    // Called with the resource fence and after the authoritative owner's generation and intent were checked.
    private bool HasVerifiedMediaReceipt(DownloadItem item, WorkResource owner, MediaWork saved)
    {
        if (saved.TargetVolume == null || saved.ManualAttempt || saved.DueAt != null) return false;
        VerifiedMediaReceipt? receipt;
        lock (_stateLock)
        {
            if (!ItemOwnerCurrentLocked(item, owner) || !_verifiedMediaReceipts.TryGetValue(item.Thread, out var savedReceipts)
                || !savedReceipts.TryGetValue(MediaWorkKey.Of(saved), out receipt)) return false;
        }

        TimeSpan age = _timeProvider.GetElapsedTime(receipt.VerifiedAt);
        if (age < TimeSpan.Zero || age >= TimeSpan.FromHours(CompletedMediaVerificationHours)
            || receipt.AssetId != saved.CommittedAssetId || receipt.AcquisitionKey != saved.AcquisitionRevisionKey
            || !Equals(receipt.References, saved.AttachmentReferences)
            || item.Thread is BaseThread thread && !thread.IsMediaDownloaded(item.MediaIdentifier, item.Variant, item.DestinationPath)
            || !receipt.Stamp.Matches() || _targets.ReadVolume(TargetPath(item)) != saved.TargetVolume)
            return false;
        return !LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, receipt.Stamp.OriginalPath);
    }

    private void ForgetVerifiedMediaReceipt(DownloadItem item, MediaWork row)
    {
        lock (_stateLock)
            if (_verifiedMediaReceipts.TryGetValue(item.Thread, out var savedReceipts))
                savedReceipts.Remove(MediaWorkKey.Of(row));
    }

    private bool RememberVerifiedMediaReceipt(DownloadItem item, WorkResource owner, MediaWork row, MediaCommitResult? committed)
    {
        lock (_stateLock)
        {
            if (!ItemOwnerCurrentLocked(item, owner)) return false;
            if (row.Status == MediaWorkStatus.Succeeded && committed is { Verification: { } proof, AssetId: { } asset })
                _verifiedMediaReceipts.GetOrCreateValue(item.Thread)[MediaWorkKey.Of(row)] =
                    new(proof, asset, row.AcquisitionRevisionKey, row.AttachmentReferences, _timeProvider.GetTimestamp());
            else if (_verifiedMediaReceipts.TryGetValue(item.Thread, out var savedReceipts))
                savedReceipts.Remove(MediaWorkKey.Of(row));
            return true;
        }
    }
}
