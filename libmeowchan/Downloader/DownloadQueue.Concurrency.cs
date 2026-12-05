namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;

public partial class DownloadQueue
{
    // Retained as the compatible default; each queue may opt into a different bounded fence.
    public const int ProtectiveParallelDownloadsCeiling = 32;
    public const int MaximumParallelDownloadsSafetyLimit = 256;

    private int _parallelDownloadsSafetyLimit = ProtectiveParallelDownloadsCeiling;
    private int _parallelDownloadsPerSource = MaximumParallelDownloadsSafetyLimit;
    private readonly Dictionary<string, int> _activeDownloadsBySource = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _externalAdmissionsBySource = new(StringComparer.Ordinal);
    private int _reservedExternalWorkerAdmissions;

    /// <summary>The instance's resource safety fence, independent of the requested parallelism.</summary>
    public int ParallelDownloadsSafetyLimit
    {
        get { lock (_stateLock) { return _parallelDownloadsSafetyLimit; } }
    }

    private int EffectiveParallelDownloadsLocked => Math.Min(_maxParallelDownloads, _parallelDownloadsSafetyLimit);
    private bool SourceLimitBindsLocked => _parallelDownloadsPerSource < EffectiveParallelDownloadsLocked;
    private int PendingReservationsLocked => _pendingDownloads.Count + _reservedSuccessors
        + _reservedExternalAdmissions - _reservedExternalWorkerAdmissions;
    private int FilterWorkerLimitLocked => Math.Max(1, Math.Min(2, EffectiveParallelDownloadsLocked - 1));

    private bool HasPendingSlotLocked(string source)
    {
        int pending = PendingReservationsLocked;
        if (pending >= _maxPendingDownloads) return false;
        if (!SourceLimitBindsLocked) return true;

        // Share the backlog between providers when their worker ceiling is lower than the
        // global limit. A one-entry buffer keeps its single slot for ordinary work or a successor.
        int limit = Math.Max(1, _maxPendingDownloads / 2);
        if (pending < limit) return true;
        int used = _externalAdmissionsBySource.GetValueOrDefault(source);
        foreach (QueuedDownload job in _pendingDownloads)
            if (job.Identity.Thread.Source == source) used++;
        if (_reservedSuccessors != 0)
            foreach (QueuedDownload job in _jobs.Values)
                if (job.Replacement != null && job.Identity.Thread.Source == source) used++;
        return used < limit;
    }

    private bool HasWorkerAdmissionSlotLocked(DownloadItem item, string source) =>
        !_paused && !_producerSuspended && _activeDownloads + _reservedExternalWorkerAdmissions < EffectiveParallelDownloadsLocked
        && _activeDownloadsBySource.GetValueOrDefault(source) + _externalAdmissionsBySource.GetValueOrDefault(source) < _parallelDownloadsPerSource
        && (item.Filter == null || _activeFilteredDownloads < FilterWorkerLimitLocked && item.Filter.CanStart);

    private bool HasTotalAdmissionSpaceLocked()
    {
        long limit = (long)_maxPendingDownloads + EffectiveParallelDownloadsLocked;
        long used = (long)_jobs.Count + _reservedSuccessors + _reservedExternalAdmissions;
        if (used < limit) return true;
        foreach (QueuedDownload job in _interruptedDownloads)
            if (IsTargetBlocked(job.Item, job.FullTransferDemand) && --used < limit) return true;
        return false;
    }

    private void ReserveExternalAdmissionLocked(string source, bool workerSlot)
    {
        _reservedExternalAdmissions++;
        if (workerSlot) _reservedExternalWorkerAdmissions++;
        _externalAdmissionsBySource[source] = _externalAdmissionsBySource.GetValueOrDefault(source) + 1;
    }

    private void ReleaseExternalAdmissionLocked(string source, bool workerSlot)
    {
        _reservedExternalAdmissions--;
        if (workerSlot) _reservedExternalWorkerAdmissions--;
        int remaining = _externalAdmissionsBySource[source] - 1;
        if (remaining == 0) _externalAdmissionsBySource.Remove(source);
        else _externalAdmissionsBySource[source] = remaining;
    }

    /// <summary>
    /// Changes the safety fence without cancelling or restarting active transfers.
    /// Reductions drain existing reservations; increases can immediately dispatch queued work.
    /// </summary>
    public void UpdateParallelDownloadsSafetyLimit(int safetyLimit)
    {
        ValidateParallelDownloadsSafetyLimit(safetyLimit);
        List<QueuedDownload> ready;
        lock (_stateLock)
        {
            _parallelDownloadsSafetyLimit = safetyLimit;
            ready = ReserveWorkersLocked();
        }
        StartWorkers(ready);
        _changes.Signal();
    }

    /// <summary>
    /// Atomically changes requested parallelism and its safety fence before reserving workers.
    /// Applying two separate setters could transiently admit work above the new effective limit.
    /// Existing active transfers still drain normally after a reduction.
    /// </summary>
    public void UpdateConcurrencyLimits(int requested, int safetyLimit)
        => UpdateConcurrencyLimitsCore(requested, safetyLimit, null);

    /// <summary>Atomically changes both global limits and the maximum worker reservations per provider.</summary>
    public void UpdateConcurrencyLimits(int requested, int safetyLimit, int perSource)
    {
        if (perSource is < 1 or > MaximumParallelDownloadsSafetyLimit)
            throw new ArgumentOutOfRangeException(nameof(perSource));
        UpdateConcurrencyLimitsCore(requested, safetyLimit, perSource);
    }

    private void UpdateConcurrencyLimitsCore(int requested, int safetyLimit, int? perSource)
    {
        if (requested <= 0) throw new ArgumentOutOfRangeException(nameof(requested), "Max parallel downloads must be greater than zero.");
        ValidateParallelDownloadsSafetyLimit(safetyLimit);
        List<QueuedDownload> ready;
        lock (_stateLock)
        {
            _maxParallelDownloads = requested;
            _parallelDownloadsSafetyLimit = safetyLimit;
            if (perSource.HasValue) _parallelDownloadsPerSource = perSource.Value;
            ready = ReserveWorkersLocked();
        }
        StartWorkers(ready);
        _changes.Signal();
    }

    private static void ValidateParallelDownloadsSafetyLimit(int safetyLimit)
    {
        if (safetyLimit is < 1 or > MaximumParallelDownloadsSafetyLimit)
            throw new ArgumentOutOfRangeException(nameof(safetyLimit), "The parallel download safety limit must be between 1 and 256.");
    }

    /// <summary>
    /// Atomic diagnostic snapshot. Configured remains the user's positive persisted value.
    /// Active can temporarily exceed Effective after a reduction: existing transfers drain,
    /// never abort/restart merely to enforce a new limit. DeferredSlots is suppressed requested
    /// concurrency, not a count of files or waiters. StateChanged invalidates this snapshot.
    /// </summary>
    public (int Configured, int Effective, int Active, int DeferredSlots) GetConcurrencySnapshot()
    {
        lock (_stateLock)
            return (_maxParallelDownloads, EffectiveParallelDownloadsLocked, _activeDownloads,
                _maxParallelDownloads - EffectiveParallelDownloadsLocked);
    }
}
