namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Storage;

public partial class DownloadQueue
{
    private bool _downloadArchivedThumbnailsOnMissingOriginals = true;

    /// <summary>
    /// When true (default), an original returning HTTP 404 in an archived thread triggers a clearly marked
    /// preview-only thumbnail download instead of leaving the post without any saved preview.
    /// </summary>
    internal bool DownloadArchivedThumbnailsOnMissingOriginals
    {
        get => Volatile.Read(ref _downloadArchivedThumbnailsOnMissingOriginals);
        set => Volatile.Write(ref _downloadArchivedThumbnailsOnMissingOriginals, value);
    }

    private sealed record HostRateLimitState(DateTimeOffset BackoffUntil, int ConsecutiveRateLimits);

    // Per-host HTTP 429 cooldown so queued jobs to a rate-limited host pause without blocking other hosts.
    private readonly Dictionary<string, HostRateLimitState> _hostBackoffs = new(StringComparer.OrdinalIgnoreCase);

    internal DateTimeOffset? GetHostBackoffUntilForTests(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        lock (_stateLock)
            return _hostBackoffs.TryGetValue(host.Trim(), out HostRateLimitState? state) ? state.BackoffUntil : null;
    }

    private DateTimeOffset RecordHostRateLimit(string? host, DateTimeOffset now, TimeSpan? retryAfter)
    {
        if (string.IsNullOrWhiteSpace(host)) return now;
        string key = host.Trim().ToLowerInvariant();
        lock (_stateLock)
        {
            int consecutive = _hostBackoffs.TryGetValue(key, out HostRateLimitState? existing)
                ? existing.ConsecutiveRateLimits + 1 : 1;
            TimeSpan exponential = TimeSpan.FromSeconds(Math.Min(300, 15 * (1 << Math.Min(4, consecutive - 1))));
            TimeSpan delay = retryAfter is TimeSpan explicitDelay && explicitDelay > TimeSpan.Zero
                ? explicitDelay : exponential;
            DateTimeOffset until = now + delay;
            if (existing != null && existing.BackoffUntil > until) until = existing.BackoffUntil;
            _hostBackoffs[key] = new HostRateLimitState(until, consecutive);
            SignalScheduleLocked();
            return until;
        }
    }

    private void ClearHostRateLimit(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        string key = host.Trim().ToLowerInvariant();
        lock (_stateLock)
        {
            if (!_hostBackoffs.Remove(key)) return;
            if (_pendingDownloads.Count > 0 || _interruptedDownloads.Count > 0)
                SignalScheduleLocked();
        }
    }

    private bool IsHostBackedOffLocked(Uri uri, DateTimeOffset now)
    {
        string host = uri.IdnHost;
        if (host.Length == 0 || !_hostBackoffs.TryGetValue(host, out HostRateLimitState? state)) return false;
        if (state.BackoffUntil > now) return true;
        _hostBackoffs.Remove(host);
        return false;
    }

    private bool ScanHostBackoffsLocked(DateTimeOffset now, ref TimeSpan? delay)
    {
        if (_hostBackoffs.Count == 0) return false;
        List<string>? expired = null;
        foreach (KeyValuePair<string, HostRateLimitState> entry in _hostBackoffs)
        {
            TimeSpan remaining = entry.Value.BackoffUntil - now;
            if (remaining <= TimeSpan.Zero)
                (expired ??= new List<string>()).Add(entry.Key);
            else if (delay == null || remaining < delay)
                delay = remaining;
        }
        if (expired == null) return false;
        foreach (string host in expired) _hostBackoffs.Remove(host);
        return true;
    }

    internal static DownloadItem CreateArchivePreviewFallback(DownloadItem original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Uri thumbnailUri = original.ThumbnailUri
            ?? throw new InvalidOperationException("Archive preview fallback requires a thumbnail URL.");
        string destination = StorageLayout.GetArchivePreviewPath(
            original.DestinationPath, original.MediaIdentifier, thumbnailUri);
        string? previewKeys = ArchivePreviewMedia.JoinRevisionKeys(
            original.AttachmentReferences.Select(reference => reference.RevisionKey));
        return new DownloadItem(thumbnailUri, destination, original.ImageBoard, original.Thread,
            original.MediaIdentifier, expectedSize: null, expectedMd5: null, originalFileName: null,
            legacyPath: null, variant: ArchivePreviewMedia.Variant)
        {
            PreviewOnly = true,
            PreviewForRevisionKeys = previewKeys,
            ContentProfileLease = original.ContentProfileLease,
            MediaIntegrityPolicy = original.MediaIntegrityPolicy
        }.WithConfirmedChanRoot(original.ConfirmedChanRoot);
    }

    private async Task TryEnqueueArchivePreviewFallbackAsync(QueuedDownload originalJob, ProfileAdmissionToken? admission)
    {
        DownloadItem original = originalJob.Item;
        if (!DownloadArchivedThumbnailsOnMissingOriginals
            || original.PreviewOnly
            || original.Variant != "original"
            || original.ThumbnailUri == null)
            return;

        try
        {
            DownloadItem fallback = CreateArchivePreviewFallback(original);
            PreparedDownload prepared = Prepare(fallback);
            using (await EnterDurableAsync(fallback, admission, continuation: true).ConfigureAwait(false))
            {
                if (!PrepareDurableAdmission(ref fallback, prepared, admission: admission,
                    cancellationToken: originalJob.ThreadState.Token))
                    return;
            }
            lock (_stateLock)
            {
                if (_stopping
                    || originalJob.ThreadState.Token.IsCancellationRequested
                    || _cancelledThreads.TryGetValue(fallback.Thread, out _)
                    || _jobs.ContainsKey(prepared.Job))
                    return;
                QueuedDownload queued = new(prepared.Job, fallback.DownloadUri.ToString(), fallback, originalJob.ThreadState);
                _jobs.Add(prepared.Job, queued);
                _pendingDownloads.AddLast(queued);
                originalJob.ThreadState.OutstandingJobs++;
            }
        }
        catch (OperationCanceledException) when (_stopping || originalJob.ThreadState.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            _logger.Warning(error, "Could not queue archive thumbnail fallback for {MediaId}", original.MediaIdentifier);
        }
    }

    private void RetireArchivePreviewWorkLocked(IWorkStateStore store, WorkResource owner, DownloadItem originalItem,
        MediaWork previousOriginal, ProfileAdmissionToken? admission)
    {
        if (originalItem.PreviewOnly || originalItem.Variant != "original") return;
        if (originalItem.ThumbnailUri == null
            && previousOriginal.ThumbnailUrl == null
            && previousOriginal.FailureReason != MediaWorkFailureReason.ArchivedOriginalMissing)
            return;

        WorkStateAccess access = WorkStateAccess.For(store);
        foreach (MediaWork candidate in store.LoadMedia(owner.Url, owner.Generation))
        {
            if (!ArchivePreviewMedia.IsPreviewVariant(candidate.Variant)
                || !string.Equals(candidate.MediaIdentifier, originalItem.MediaIdentifier, StringComparison.Ordinal)
                || candidate.Status == MediaWorkStatus.Excluded)
                continue;
            MediaWork retired = candidate with
            {
                Status = MediaWorkStatus.Excluded,
                CommittedAssetId = null,
                DueAt = null,
                Failure = null,
                FailureReason = null,
                HttpStatus = null,
                ManualAttempt = false,
                ResumeReceipt = null,
                VerificationReceipt = null
            };
            access.TryCommitMedia(retired, candidate, admission);
            JobIdentity previewJob = new(GetThreadIdentity(originalItem.Thread), candidate.MediaIdentifier,
                candidate.Variant, candidate.DestinationPath);
            lock (_stateLock) _scheduled.Remove(previewJob);
        }
    }
}
