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

    internal const int HostBackoffStartDefaultSeconds = 15, HostBackoffStartMinSeconds = 1, HostBackoffStartMaxSeconds = 60;
    internal const int HostBackoffCapDefaultSeconds = 300, HostBackoffCapMinSeconds = 60, HostBackoffCapMaxSeconds = 3600;
    internal const int HostBackoffQuietDefaultMinutes = 10, HostBackoffQuietMinMinutes = 1, HostBackoffQuietMaxMinutes = 60;
    private (int Start, int Cap, TimeSpan QuietPeriod) _hostBackoffSettings =
        (HostBackoffStartDefaultSeconds, HostBackoffCapDefaultSeconds, TimeSpan.FromMinutes(HostBackoffQuietDefaultMinutes));

    internal void UpdateHostBackoffSettings(int startSeconds, int capSeconds, int quietMinutes)
    {
        TimeSpan quietPeriod = TimeSpan.FromMinutes(Math.Clamp(quietMinutes, HostBackoffQuietMinMinutes, HostBackoffQuietMaxMinutes));
        lock (_stateLock)
        {
            bool reschedule = quietPeriod != _hostBackoffSettings.QuietPeriod && _hostBackoffs.Count != 0;
            _hostBackoffSettings = (Math.Clamp(startSeconds, HostBackoffStartMinSeconds, HostBackoffStartMaxSeconds),
                Math.Clamp(capSeconds, HostBackoffCapMinSeconds, HostBackoffCapMaxSeconds), quietPeriod);
            if (reschedule && !_stopping) ArmHostBackoffTimerLocked();
        }
    }

    private sealed record HostRateLimitState(DateTimeOffset BackoffUntil, int ConsecutiveRateLimits)
    {
        public bool ExpiryScanned { get; set; }
    }

    // Per-host HTTP 429 cooldown so queued jobs to a rate-limited host pause without blocking other hosts.
    // Only expiry ends the cooldown: local reuse or an already admitted transfer can finish while it is active.
    private readonly Dictionary<string, HostRateLimitState> _hostBackoffs = new(StringComparer.OrdinalIgnoreCase);
    private ITimer? _hostBackoffTimer;

    internal DateTimeOffset? GetHostBackoffUntilForTests(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        lock (_stateLock)
            return _hostBackoffs.TryGetValue(host.Trim(), out HostRateLimitState? state)
                && state.BackoffUntil > _timeProvider.GetUtcNow() ? state.BackoffUntil : null;
    }

    private HostRateLimitState NextHostRateLimitLocked(string host, DateTimeOffset now, TimeSpan? retryAfter)
    {
        // Even a 1s start reaches the largest allowed cap (3600s) within 13 strikes.
        int consecutive = _hostBackoffs.TryGetValue(host, out HostRateLimitState? existing)
            && now - existing.BackoffUntil < _hostBackoffSettings.QuietPeriod
            ? Math.Min(13, existing.ConsecutiveRateLimits + 1) : 1;
        TimeSpan delay = retryAfter is TimeSpan explicitDelay && explicitDelay > TimeSpan.Zero
            ? explicitDelay : TimeSpan.FromSeconds(Math.Min(_hostBackoffSettings.Cap, _hostBackoffSettings.Start * (1 << (consecutive - 1))));
        DateTimeOffset until = now + (delay > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue - now : delay);
        return new(existing != null && existing.BackoffUntil > until ? existing.BackoffUntil : until, consecutive);
    }

    private void RecordHostRateLimit(string host, DateTimeOffset now, TimeSpan? retryAfter)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        lock (_stateLock)
        {
            if (_stopping) return;
            _hostBackoffs[host] = NextHostRateLimitLocked(host, now, retryAfter);
            ArmHostBackoffTimerLocked();
        }
    }

    private bool IsHostBackedOffLocked(Uri uri, DateTimeOffset now)
    {
        string host = uri.IdnHost;
        if (host.Length == 0 || !_hostBackoffs.TryGetValue(host, out HostRateLimitState? state)) return false;
        return state.BackoffUntil > now;
    }

    private void RecordHostTransferSuccess(string host, DateTimeOffset started)
    {
        lock (_stateLock)
        {
            // A transfer already in flight when throttling began cannot reset the history.
            if (_hostBackoffs.TryGetValue(host, out HostRateLimitState? state) && state.BackoffUntil <= started)
                _hostBackoffs.Remove(host);
        }
    }

    // Retry admission can be waiting for a slot held by this very host. Its expiry
    // must wake dispatch independently, even when there is no running worker.
    private void ArmHostBackoffTimerLocked()
    {
        if (_hostBackoffs.Count == 0) return;
        DateTimeOffset now = _timeProvider.GetUtcNow();
        TimeSpan delay = MaxTimerWait;
        foreach (HostRateLimitState state in _hostBackoffs.Values)
        {
            TimeSpan remaining = state.BackoffUntil - now;
            if (state.ExpiryScanned) remaining += _hostBackoffSettings.QuietPeriod;
            if (remaining < delay) delay = remaining;
        }
        // Sub-millisecond waits truncate to zero on the system timer.
        if (delay < TimeSpan.FromMilliseconds(1)) delay = TimeSpan.FromMilliseconds(1);
        _hostBackoffTimer ??= _timeProvider.CreateTimer(static state => ((DownloadQueue)state!).OnHostBackoffTimer(),
            this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _hostBackoffTimer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void OnHostBackoffTimer()
    {
        try
        {
            List<QueuedDownload> ready;
            lock (_stateLock)
            {
                if (_stopping) return;
                // A callback may already have been queued when another 429 extended the pause.
                DateTimeOffset now = _timeProvider.GetUtcNow();
                bool released = false;
                foreach ((string host, HostRateLimitState state) in _hostBackoffs)
                {
                    if (state.BackoffUntil > now) continue;
                    released |= !state.ExpiryScanned;
                    state.ExpiryScanned = true;
                    if (now - state.BackoffUntil >= _hostBackoffSettings.QuietPeriod)
                        _hostBackoffs.Remove(host);
                }
                ArmHostBackoffTimerLocked();
                if (!released) return;
                ready = ReserveWorkersLocked();
            }
            StartWorkers(ready);
        }
        catch (Exception failure)
        {
            _logger.Error(failure, "Could not dispatch downloads after host backoff");
        }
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

    internal void RetireArchivePreviewWorkLocked(IWorkStateStore store, WorkResource owner, DownloadItem originalItem,
        MediaWork previousOriginal, ProfileAdmissionToken? admission)
    {
        if (originalItem.PreviewOnly || originalItem.Variant != "original") return;
        if (originalItem.ThumbnailUri == null
            && previousOriginal.ThumbnailUrl == null
            && previousOriginal.FailureReason != MediaWorkFailureReason.ArchivedOriginalMissing)
            return;

        WorkStateAccess access = WorkStateAccess.For(store);
        foreach (MediaWork candidate in access.FindMediaByVariant(
            owner.Url, owner.Generation, originalItem.MediaIdentifier, ArchivePreviewMedia.Variant))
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
            RetireAdoptedSchedule(Prepare(originalItem.Thread, candidate.MediaIdentifier,
                candidate.Variant, candidate.DestinationPath).Job);
        }
    }
}
