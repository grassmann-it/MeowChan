namespace MeowChan.Downloader;

using System;
using System.IO;
using System.Threading;
using MeowChan.Boards.Base;
using MeowChan.Persistence;
using MeowChan.Storage;

public partial class DownloadQueue
{
    internal const int SessionVerifiedOriginalHoursDefault = 0;
    internal const int SessionVerifiedOriginalHoursMinimum = 0;
    internal const int SessionVerifiedOriginalHoursMaximum = CompletedMediaVerificationMaxHours;

    private readonly SessionVerifiedOriginals _sessionVerifiedOriginals = new();
    private int _sessionVerifiedOriginalHours = SessionVerifiedOriginalHoursDefault;

    /// <summary>
    /// A setting, off (0) by default. Storage without a durable file-version proof (every Unix filesystem, Windows
    /// volumes without a change journal) never yields a verification receipt, so every check of a watch proposes each
    /// saved file for another full read and the background recheck never runs dry. With a value, a file this session
    /// measured in full waits that many hours for its next read while it keeps the measured identity (device, file
    /// number, size, modification and change time). The record lives in memory only; a restart measures every file again.
    /// </summary>
    internal int SessionVerifiedOriginalHours
    {
        get => Volatile.Read(ref _sessionVerifiedOriginalHours);
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, SessionVerifiedOriginalHoursMinimum);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, SessionVerifiedOriginalHoursMaximum);
            Volatile.Write(ref _sessionVerifiedOriginalHours, value);
            if (value == 0) _sessionVerifiedOriginals.Clear();
        }
    }

    /// <summary>Originals this session measured without a durable receipt and still remembers (tests, diagnostics).</summary>
    internal int SessionVerifiedOriginalCount => _sessionVerifiedOriginals.Count;

    private static UInt128 SessionVerificationKey(JobIdentity job, string assetId, string volume) =>
        SessionVerifiedOriginals.Key([job.Thread.Source, job.Thread.Board, job.Thread.ThreadId, job.MediaId, job.Variant,
            job.DestinationPath, assetId, volume]);

    // Called with the resource fence, after HasVerifiedMediaReceipt found no usable receipt and no repair need.
    // The identity includes the device, so another volume at the same path fails the comparison without a mount
    // table read per file.
    private bool HasSessionVerifiedOriginal(DownloadItem item, WorkResource owner, MediaWork saved, JobIdentity job, DateTimeOffset now)
    {
        int hours = SessionVerifiedOriginalHours;
        if (hours == 0 || saved.CommittedAssetId is not { } asset || saved.TargetVolume is not { } volume
            || _sessionVerifiedOriginals.Count == 0) return false;
        string destination = item.DestinationPath;
        if (!_sessionVerifiedOriginals.IsUnchanged(SessionVerificationKey(job, asset, volume), now,
                TimeSpan.FromHours(hours), () => RegularProfileFile.TryGetIdentity(destination)))
            return false;
        // Like a receipt, the record only stands while the live watch counts this destination as saved.
        if (item.Thread is BaseThread thread && !thread.IsMediaDownloaded(item.MediaIdentifier, item.Variant, destination))
            return false;
        lock (_stateLock) return ItemOwnerCurrentLocked(item, owner);
    }

    // After the journal accepted a completed transfer or recheck. Only a result without a receipt is remembered,
    // and only for the nominal destination: its identity either bracketed the full read of the recheck
    // (MeasuredFile) or belongs to the file this transfer just published from verified bytes (PublishedFile).
    private void RememberSessionVerifiedOriginal(JobIdentity job, DownloadItem item, MediaWork saved, MediaCommitResult committed)
    {
        int hours = SessionVerifiedOriginalHours;
        if (hours == 0 || saved.Status != MediaWorkStatus.Succeeded || saved.VerificationReceipt != null
            || saved.CommittedAssetId is not { } asset || saved.TargetVolume is not { } volume
            || (committed.MeasuredFile ?? committed.PublishedFile) is not { } measured) return;
        try
        {
            if (!ProfileSnapshot.PathComparer.Equals(Path.GetFullPath(committed.Path), Path.GetFullPath(item.DestinationPath))
                || RegularProfileFile.TryGetIdentity(committed.Path) != measured) return;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return; }
        _sessionVerifiedOriginals.Remember(SessionVerificationKey(job, asset, volume), measured, _timeProvider.GetUtcNow(),
            TimeSpan.FromHours(hours));
    }
}
