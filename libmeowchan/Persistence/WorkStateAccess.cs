namespace MeowChan.Persistence;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Diagnostics;

// Optional internal capability: no new member is required from existing IWorkStateStore callers.
// Conditional writes must compare the complete expected row (null means absent), AND current
// owner generation/suppression in the same transaction. Point reads validate key/payload identity.
internal interface IConditionalWorkStateStore
{
    WorkResource? FindResource(string url);
    MediaWork? FindMedia(MediaWorkKey key);
    bool TryCommitMedia(MediaWork next, MediaWork? expected);
    WorkResource CommitIntentUnderFence(WorkResource resource);
    WorkResource? CommitStateUnderFence(WorkResource resource);
    WorkResource? CommitEndUnderFence(string url, long generation, ThreadSourceStateValue source, DateTimeOffset observedAt, string? finalSnapshotJson);
}

// Optional internal capability: reads every target row matching (resource_url, generation, media_id, variant)
// in ascending target order without loading or parsing unrelated media rows of the resource.
internal interface IMediaVariantWorkStateStore
{
    IReadOnlyList<MediaWork> FindMediaByVariant(string url, long generation, string mediaId, string variant);
}

internal readonly record struct MediaWorkKey(string Url, long Generation, string MediaId, string Variant, string Target)
{
    internal static MediaWorkKey Of(MediaWork media) => new(media.ResourceUrl, media.Generation,
        media.MediaIdentifier, media.Variant, media.DestinationPath);
}

internal readonly record struct WorkCacheChange(string Url, MediaWorkKey[]? MediaKeys);

/// <summary>
/// The two facts of a watch row that every owner check of a media admission or media commit reads. A finished
/// thread's row also holds its final snapshot; an owner check never needs that text.
/// </summary>
internal readonly record struct WorkOwner(long Generation, WorkIntent Intent);

/// <summary>
/// Scalar watch metadata read in place from SQLite without materializing a finished thread's
/// <see cref="WorkResource.FinalSnapshotJson"/> blob on admission, execution, result commits or cache rebuilds.
/// </summary>
internal readonly record struct WorkResourceSummary(string Url, long Generation, WorkIntent Intent,
    ThreadSourceStateValue Source, bool IsThread, DateTimeOffset? EndObservedAt, bool CapturePending, bool ArchiveOnce)
{
    internal WorkOwner Owner => new(Generation, Intent);

    internal static WorkResourceSummary From(WorkResource resource) => new(
        resource.Url, resource.Generation, resource.Intent, resource.Source, resource.IsThread,
        resource.EndObservedAt, resource.CapturePending, resource.ArchiveOnce);
}

internal static class WorkStateComparison
{
    // MediaAttachmentReferences supplies immutable value equality, including JSON roundtrips.
    internal static bool Equal(MediaWork? first, MediaWork? second) => first == second;
}

internal readonly record struct WorkQueryCounts(long ResourcePoints, long MediaPoints, long ConditionalWrites,
    long FallbackReads, long FallbackWrites);

/// <summary>
/// One coordinator per store instance, shared by queue and Registry. Only live transitions retain
/// gates; there is no URL-history cache. Order: directory/file/integrity leases -> resource fence
/// -> short queue state OR profile lease. Never take a directory lease or drain under this fence.
/// Foreign stores retain their existing API; fallback read/modify/write is serialized for these
/// participants, but cannot provide a transaction against uncoordinated foreign writers.
/// </summary>
internal sealed class WorkStateAccess
{
    private static readonly ConditionalWeakTable<object, WorkStateAccess> Instances = new();
    private readonly IWorkStateStore _store;
    private readonly object _sync = new();
    private readonly KeyedGate _gates = new(StringComparer.Ordinal);
    /// <summary>Distinct dirty resources tracked between two projections before one full, consistent reread (P-072).</summary>
    internal const int DirtyResourceBudgetDefault = 256, DirtyResourceBudgetMinimum = 32, DirtyResourceBudgetMaximum = 4_096;
    private int _dirtyBudget = DirtyResourceBudgetDefault;
    /// <summary>
    /// Changed media rows remembered per resource. Beyond it the resource is reread as a whole: one batch read is then
    /// cheaper than that many point reads. Both ways publish the same rows, so this is a crossover, not a user limit.
    /// </summary>
    internal const int DirtyMediaRowLimit = 32;
    // Value null: the resource itself changed (or too many of its rows); otherwise exactly these media rows changed.
    private readonly Dictionary<string, HashSet<MediaWorkKey>?> _dirty = new(StringComparer.Ordinal);
    private bool _rebuild = true;
    private long _dirtyOverflows;
    private long _committedWrites;
    private long _resourcePoints, _mediaPoints, _conditionalWrites, _fallbackReads, _fallbackWrites;
    internal static WorkStateAccess For(IWorkStateStore store) => Instances.GetValue(
        store is WorkStateStore sqlite ? sqlite.CoordinationIdentity : store, _ => new(store));
    private WorkStateAccess(IWorkStateStore store) => _store = store;
    internal WorkQueryCounts Counts => new(Interlocked.Read(ref _resourcePoints), Interlocked.Read(ref _mediaPoints),
        Interlocked.Read(ref _conditionalWrites), Interlocked.Read(ref _fallbackReads), Interlocked.Read(ref _fallbackWrites));
    internal int GateCount => _gates.Count;
    internal bool HasDirtyChanges { get { lock (_sync) return _rebuild || _dirty.Count > 0; } }
    internal long CommittedWrites => Interlocked.Read(ref _committedWrites);
    internal void NoteCommittedWrite() => Interlocked.Increment(ref _committedWrites);
    /// <summary>
    /// True when the store answers a single row directly. A store without that capability serves a point read by
    /// loading every row of the resource, so reading rows one by one would cost more than one batch read.
    /// </summary>
    internal bool SupportsPointReads => _store is IConditionalWorkStateStore;

    /// <summary>
    /// A setting. Repeated changes of one resource count once: the projection reads its latest row. Only the first resource
    /// beyond the budget turns the batch into a full reread; lowering the budget applies from the next new resource.
    /// </summary>
    internal int DirtyResourceBudget
    {
        get { lock (_sync) return _dirtyBudget; }
        set { lock (_sync) _dirtyBudget = Math.Clamp(value, DirtyResourceBudgetMinimum, DirtyResourceBudgetMaximum); }
    }

    /// <summary>Real overflows that turned a targeted batch into a full reread (tests, diagnostics).</summary>
    internal long DirtyOverflows => Interlocked.Read(ref _dirtyOverflows);

    internal WorkResource? FindResource(string url)
    {
        Interlocked.Increment(ref _resourcePoints);
        PerformanceDiagnostics.Record("work.query", "resource-point", watch: url, value: 1);
        if (_store is IConditionalWorkStateStore fast) return fast.FindResource(url);
        Interlocked.Increment(ref _fallbackReads);
        PerformanceDiagnostics.Record("work.query", "fallback-batch", value: 1);
        return _store.LoadResources().SingleOrDefault(resource => resource.Url == url);
    }

    /// <summary>
    /// Generation and intent of the watch row for an owner check. The built-in journal reads them in place, without
    /// materializing the row; other stores answer from their ordinary point read.
    /// </summary>
    internal WorkOwner? FindOwner(string url) => FindOwnerSummary(url)?.Owner;

    /// <summary>
    /// Scalar watch facts (generation, intent, source, thread flag, end deadline, capture and archive-once flags)
    /// without materializing <see cref="WorkResource.FinalSnapshotJson"/>. The built-in journal reads them in place;
    /// other stores answer from their ordinary point read.
    /// </summary>
    internal WorkResourceSummary? FindOwnerSummary(string url)
    {
        if (_store is not WorkStateStore sqlite)
        {
            WorkResource? resource = FindResource(url);
            return resource == null ? null : WorkResourceSummary.From(resource);
        }
        Interlocked.Increment(ref _resourcePoints);
        PerformanceDiagnostics.Record("work.query", "resource-point", watch: url, value: 1);
        return sqlite.FindOwnerSummary(url);
    }

    // Only restore and the presentation cache tolerate unreadable rows. Foreign stores keep their strict API.
    internal WorkResourceLoad LoadReadableResources() => _store is WorkStateStore sqlite ? sqlite.LoadReadableResources()
        : new WorkResourceLoad(_store.LoadResources(), Array.Empty<UnreadableWorkRow>());

    internal MediaWork? FindMedia(MediaWorkKey key)
    {
        Interlocked.Increment(ref _mediaPoints);
        PerformanceDiagnostics.Record("work.query", "media-point", watch: key.Url, asset: key.MediaId, epoch: key.Generation, value: 1);
        if (_store is IConditionalWorkStateStore fast) return fast.FindMedia(key);
        Interlocked.Increment(ref _fallbackReads);
        PerformanceDiagnostics.Record("work.query", "fallback-batch", value: 1);
        return _store.LoadMedia(key.Url, key.Generation).SingleOrDefault(media => MediaWorkKey.Of(media) == key);
    }

    internal IReadOnlyList<MediaWork> FindMediaByVariant(string url, long generation, string mediaId, string variant)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(mediaId);
        ArgumentNullException.ThrowIfNull(variant);
        Interlocked.Increment(ref _mediaPoints);
        PerformanceDiagnostics.Record("work.query", "media-variant", watch: url, asset: mediaId, epoch: generation, value: 1);
        if (_store is IMediaVariantWorkStateStore fast) return fast.FindMediaByVariant(url, generation, mediaId, variant);
        Interlocked.Increment(ref _fallbackReads);
        PerformanceDiagnostics.Record("work.query", "fallback-batch", value: 1);
        List<MediaWork>? matches = null;
        foreach (MediaWork media in _store.LoadMedia(url, generation))
        {
            if (media.Generation == generation
                && string.Equals(media.ResourceUrl, url, StringComparison.Ordinal)
                && string.Equals(media.MediaIdentifier, mediaId, StringComparison.Ordinal)
                && string.Equals(media.Variant, variant, StringComparison.Ordinal))
            {
                (matches ??= new List<MediaWork>()).Add(media);
            }
        }
        if (matches == null) return Array.Empty<MediaWork>();
        return matches.AsReadOnly();
    }

    // Caller owns the URL fence, including in the compatibility case.
    internal bool TryCommitMedia(MediaWork next, MediaWork? expected, ProfileAdmissionToken? admission = null)
    {
        if (_store is not WorkStateStore sqlite) return TryCommitMediaCore(next, expected, admission);
        if (admission != null) return sqlite.RunAdmitted(admission, () => TryCommitMediaCore(next, expected, admission));
        using ProfileAdmissionToken local = sqlite.ProfileLease.Admission.EnterStoreWriter();
        return sqlite.RunAdmitted(local, () => TryCommitMediaCore(next, expected, local));
    }

    private bool TryCommitMediaCore(MediaWork next, MediaWork? expected, ProfileAdmissionToken? admission)
    {
        Interlocked.Increment(ref _conditionalWrites);
        if (expected != null && MediaWorkKey.Of(next) != MediaWorkKey.Of(expected))
            throw new ArgumentException("A conditional update cannot change its media key.", nameof(next));
        bool committed;
        try
        {
            using (PerformanceDiagnostics.Measure("work.conditional", watch: next.ResourceUrl, asset: next.MediaIdentifier, epoch: next.Generation))
            {
                if (_store is WorkStateStore sqlite) committed = sqlite.TryCommitMediaCore(next, expected);
                else if (_store is IConditionalWorkStateStore fast) committed = fast.TryCommitMedia(next, expected);
                else
                {
                    Interlocked.Increment(ref _fallbackWrites);
                    PerformanceDiagnostics.Record("work.query", "fallback-write", watch: next.ResourceUrl, value: 1);
                    WorkResource? owner = FindResource(next.ResourceUrl);
                    committed = owner != null && owner.Generation == next.Generation && owner.Intent != WorkIntent.Suppressed
                        && WorkStateComparison.Equal(FindMedia(MediaWorkKey.Of(next)), expected) && _store.CommitMedia(next);
                }
            }
        }
        catch (Exception error) when (_store is not WorkStateStore || error is not InvalidOperationException)
        {
            // A write can throw after adopting its transaction. Do not retry or announce success
            // until an authoritative read confirms the exact row and its still-current owner.
            bool confirmed = false;
            try
            {
                WorkOwner? owner = FindOwner(next.ResourceUrl);
                confirmed = owner != null && owner.Value.Generation == next.Generation && owner.Value.Intent != WorkIntent.Suppressed
                    && WorkStateComparison.Equal(FindMedia(MediaWorkKey.Of(next)), next);
            }
            catch { /* Keep the original persistence failure when recovery cannot establish authority. */ }
            if (!confirmed) throw;
            PerformanceDiagnostics.Record("work.conditional", "confirmed-after-error", watch: next.ResourceUrl, asset: next.MediaIdentifier, epoch: next.Generation);
            committed = true;
        }
        if (committed)
        {
            if (SupportsPointReads) MarkMediaDirty(MediaWorkKey.Of(next));
            else MarkDirty(next.ResourceUrl);
        }
        return committed;
    }

    // Caller owns the URL fence. Commits all matching rows in one FULL-sync transaction on SQLite.
    internal List<MediaWork> TryCommitMediaBatch(string url, long generation,
        IReadOnlyList<(MediaWork Next, MediaWork Expected)> updates, ProfileAdmissionToken? admission = null)
    {
        if (updates.Count == 0) return new();
        if (_store is not WorkStateStore sqlite)
        {
            List<MediaWork> fallback = new(updates.Count);
            foreach (var (next, expected) in updates)
                if (TryCommitMedia(next, expected, admission)) fallback.Add(next);
            return fallback;
        }
        if (admission != null) return sqlite.RunAdmitted(admission, () => TryCommitMediaBatchCore(sqlite, url, generation, updates));
        using ProfileAdmissionToken local = sqlite.ProfileLease.Admission.EnterStoreWriter();
        return sqlite.RunAdmitted(local, () => TryCommitMediaBatchCore(sqlite, url, generation, updates));
    }

    private List<MediaWork> TryCommitMediaBatchCore(WorkStateStore sqlite, string url, long generation,
        IReadOnlyList<(MediaWork Next, MediaWork Expected)> updates)
    {
        Interlocked.Increment(ref _conditionalWrites);
        List<MediaWork> committed;
        try
        {
            using (PerformanceDiagnostics.Measure("work.conditional", watch: url, epoch: generation))
                committed = sqlite.TryCommitMediaBatchCore(url, generation, updates);
        }
        catch (Exception error) when (error is not InvalidOperationException)
        {
            // A write can throw after adopting its transaction. Confirm committed rows before reporting success.
            List<MediaWork> confirmed = new();
            try
            {
                WorkOwner? owner = FindOwner(url);
                if (owner != null && owner.Value.Generation == generation && owner.Value.Intent != WorkIntent.Suppressed)
                {
                    foreach (var (next, _) in updates)
                        if (WorkStateComparison.Equal(FindMedia(MediaWorkKey.Of(next)), next)) confirmed.Add(next);
                }
            }
            catch { /* Keep the original persistence failure when recovery cannot establish authority. */ }
            if (confirmed.Count == 0) throw;
            PerformanceDiagnostics.Record("work.conditional", "confirmed-after-error", watch: url, epoch: generation, value: confirmed.Count);
            committed = confirmed;
        }
        foreach (MediaWork row in committed) MarkMediaDirty(MediaWorkKey.Of(row));
        return committed;
    }

    internal void MarkDirty(string url) => MarkDirty(url, null);
    internal void MarkMediaDirty(MediaWorkKey key) => MarkDirty(key.Url, key);

    private void MarkDirty(string url, MediaWorkKey? key)
    {
        lock (_sync)
        {
            if (_rebuild) return;
            if (_dirty.TryGetValue(url, out HashSet<MediaWorkKey>? keys))
            {
                if (keys == null) return;
                if (key == null || keys.Add(key.Value) && keys.Count > DirtyMediaRowLimit)
                    _dirty[url] = null;
                return;
            }
            if (_dirty.Count >= _dirtyBudget)
            {
                int count = _dirty.Count;
                _dirty.Clear();
                _rebuild = true;
                Interlocked.Increment(ref _dirtyOverflows);
                PerformanceDiagnostics.Record("work.dirty", "overflow", value: count + 1);
                return;
            }
            else _dirty.Add(url, key == null ? null : new() { key.Value });
        }
    }

    // Called under the URL fence: include writes committed since the batch was detached.
    // A global rebuild still belongs to the next batch and must not be consumed here.
    internal MediaWorkKey[]? MergeLatestMediaKeys(WorkCacheChange change)
    {
        lock (_sync)
        {
            if (_rebuild) return null;
            if (!_dirty.Remove(change.Url, out HashSet<MediaWorkKey>? newer)) return change.MediaKeys;
            if (newer == null || change.MediaKeys == null) return null;
            newer.UnionWith(change.MediaKeys);
            return newer.Count <= DirtyMediaRowLimit ? newer.ToArray() : null;
        }
    }

    internal bool IsDirty(string url) { lock (_sync) return _rebuild || _dirty.ContainsKey(url); }
    internal void ClearDirty(string url) { lock (_sync) if (!_rebuild) _dirty.Remove(url); }
    internal void InvalidateAll() { lock (_sync) { _rebuild = true; _dirty.Clear(); } }
    internal (bool Full, string[] Urls) TakeDirty()
    {
        var (full, changes) = TakeDirtyChanges();
        return (full, changes.Select(change => change.Url).ToArray());
    }

    internal (bool Full, WorkCacheChange[] Changes) TakeDirtyChanges()
    {
        lock (_sync)
        {
            WorkCacheChange[] changes = _dirty.Select(entry => new WorkCacheChange(entry.Key, entry.Value?.ToArray())).ToArray();
            bool full = _rebuild;
            _rebuild = false; _dirty.Clear();
            return (full, changes);
        }
    }
    internal (bool Full, int Count) DirtyCount { get { lock (_sync) return (_rebuild, _dirty.Count); } }

    // Caller owns the resource fence. These bypass the built-in public entry point's fence,
    // not its validation, transaction, generation rules or profile lease.
    internal WorkResource CommitIntentUnderFence(WorkResource resource, ProfileAdmissionToken? admission = null)
    {
        if (_store is not WorkStateStore sqlite) return CommitIntentUnderFenceCore(resource, admission);
        if (admission != null) return sqlite.RunAdmitted(admission, () => CommitIntentUnderFenceCore(resource, admission));
        using ProfileAdmissionToken local = sqlite.ProfileLease.Admission.EnterStoreWriter();
        return sqlite.RunAdmitted(local, () => CommitIntentUnderFenceCore(resource, local));
    }

    private WorkResource CommitIntentUnderFenceCore(WorkResource resource, ProfileAdmissionToken? admission)
    {
        WorkResource result;
        try { result = _store is WorkStateStore sqlite ? sqlite.CommitIntentCore(resource)
            : _store is IConditionalWorkStateStore fast ? fast.CommitIntentUnderFence(resource) : _store.CommitIntent(resource); }
        catch (Exception error) when (_store is not WorkStateStore || error is not InvalidOperationException)
        {
            bool confirmed = false;
            try { confirmed = FindResource(resource.Url) == resource; } catch { }
            if (!confirmed) throw;
            result = resource;
        }
        MarkDirty(resource.Url);
        return result;
    }
    internal WorkResource? CommitStateUnderFence(WorkResource resource, ProfileAdmissionToken? admission = null,
        WorkResource? expected = null, (long Connection, long Version)? projectionVersion = null)
    {
        if (_store is not WorkStateStore sqlite) return CommitStateUnderFenceCore(resource, expected, projectionVersion);
        if (admission != null) return sqlite.RunAdmitted(admission, () => CommitStateUnderFenceCore(resource, expected, projectionVersion));
        using ProfileAdmissionToken local = sqlite.ProfileLease.Admission.EnterStoreWriter();
        return sqlite.RunAdmitted(local, () => CommitStateUnderFenceCore(resource, expected, projectionVersion));
    }

    private WorkResource? CommitStateUnderFenceCore(WorkResource resource, WorkResource? expected,
        (long Connection, long Version)? projectionVersion)
    {
        WorkResource? result;
        try { result = _store is WorkStateStore sqlite ? sqlite.CommitStateCore(resource, expected, projectionVersion)
            : _store is IConditionalWorkStateStore fast ? fast.CommitStateUnderFence(resource) : _store.CommitState(resource); }
        catch (Exception error) when (_store is not WorkStateStore || error is not InvalidOperationException)
        {
            bool confirmed = false;
            try { confirmed = FindResource(resource.Url) == resource; } catch { }
            if (!confirmed) throw;
            result = resource;
        }
        if (result != null) MarkDirty(resource.Url);
        return result;
    }

    internal WorkResource? CommitEndUnderFence(string url, long generation, ThreadSourceStateValue source,
        DateTimeOffset observedAt, string? finalSnapshotJson, ProfileAdmissionToken? admission = null)
    {
        if (_store is not WorkStateStore sqlite) return CommitEndUnderFenceCore(url, generation, source, observedAt, finalSnapshotJson, admission);
        if (admission != null) return sqlite.RunAdmitted(admission, () => CommitEndUnderFenceCore(url, generation, source, observedAt, finalSnapshotJson, admission));
        using ProfileAdmissionToken local = sqlite.ProfileLease.Admission.EnterStoreWriter();
        return sqlite.RunAdmitted(local, () => CommitEndUnderFenceCore(url, generation, source, observedAt, finalSnapshotJson, local));
    }

    private WorkResource? CommitEndUnderFenceCore(string url, long generation, ThreadSourceStateValue source,
        DateTimeOffset observedAt, string? finalSnapshotJson, ProfileAdmissionToken? admission)
    {
        WorkResource? before = FindResource(url);
        WorkResource? expected = before == null || before.Generation != generation || before.Intent != WorkIntent.Watching ? null
            : before with { Source = source, EndObservedAt = before.EndObservedAt ?? observedAt,
                CapturePending = before.Source == ThreadSourceStateValue.Active || before.CapturePending,
                FinalSnapshotJson = finalSnapshotJson ?? before.FinalSnapshotJson };
        WorkResource? result;
        try
        {
            result = _store is WorkStateStore sqlite ? sqlite.CommitEndCore(url, generation, source, observedAt, finalSnapshotJson)
                : _store is IConditionalWorkStateStore fast
                ? fast.CommitEndUnderFence(url, generation, source, observedAt, finalSnapshotJson)
                : _store.CommitEnd(url, generation, source, observedAt, finalSnapshotJson);
        }
        catch (Exception error) when (_store is not WorkStateStore || error is not InvalidOperationException)
        {
            bool confirmed = false;
            try { confirmed = expected != null && FindResource(url) == expected; } catch { }
            if (!confirmed) throw;
            result = expected;
        }
        if (result != null) MarkDirty(url);
        return result;
    }

    internal IDisposable Enter(string url) => _gates.Enter(url);

    internal ValueTask<IDisposable> EnterAsync(string url, CancellationToken token = default) =>
        _gates.EnterAsync(url, token);
}
