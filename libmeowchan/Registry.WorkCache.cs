namespace MeowChan;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MeowChan.Persistence;
using MeowChan.Diagnostics;

public sealed partial class Registry
{
    // _gate owns cache construction. Readers see immutable published copies only.
    // Keep the generation needed by the journal fences. A WorkResource can also own
    // a full final thread in JSON, which the published media projection never reads.
    private sealed record WorkCacheEntry(long Generation, ThreadWorkSnapshot Snapshot);
    private Dictionary<string, WorkCacheEntry> _workCacheEntries = new(StringComparer.Ordinal);

    private WorkResource CommitWorkIntent(WorkResource resource, ProfileAdmissionToken? admission)
    {
        WorkStateAccess access = WorkStateAccess.For(_workStore!);
        using IDisposable fence = access.Enter(resource.Url);
        return access.CommitIntentUnderFence(resource, admission);
    }

    private WorkResource? CommitWorkState(WorkResource resource, ProfileAdmissionToken? admission)
    {
        WorkStateAccess access = WorkStateAccess.For(_workStore!);
        using IDisposable fence = access.Enter(resource.Url);
        return access.CommitStateUnderFence(resource, admission);
    }

    private WorkResource? CommitWorkEnd(string url, long generation, ThreadSourceStateValue source,
        DateTimeOffset observedAt, string? finalSnapshotJson, ProfileAdmissionToken? admission)
    {
        WorkStateAccess access = WorkStateAccess.For(_workStore!);
        using IDisposable fence = access.Enter(url);
        return access.CommitEndUnderFence(url, generation, source, observedAt, finalSnapshotJson, admission);
    }

    private static WorkCacheEntry CreateWorkCacheEntry(WorkResource resource, IReadOnlyList<MediaWork> media)
        => new(resource.Generation, new ThreadWorkSnapshot(resource.Url, resource.Intent, resource.Source,
            resource.EndObservedAt, resource.CapturePending, Array.AsReadOnly(media.ToArray())) { ArchiveOnce = resource.ArchiveOnce });

    private void RefreshWorkCache(List<string>? warnings = null)
    {
        if (_workStore == null) return;
        WorkStateAccess access = WorkStateAccess.For(_workStore);
        (bool full, KeyValuePair<string, MediaWorkKey[]?>[] dirty) = access.TakeDirtyRows();
        if (!full && dirty.Length == 0) return;
        using var measurement = PerformanceDiagnostics.Measure("registry.work-cache");
        try
        {
            Dictionary<string, WorkCacheEntry> next = full ? new(StringComparer.Ordinal) : new(_workCacheEntries, StringComparer.Ordinal);
            // Full reconstruction is explicit: startup/recovery, unknown invalidation or bounded-set overflow.
            if (full) dirty = access.LoadReadableResources().Resources.Where(resource => resource.IsThread)
                .Select(resource => new KeyValuePair<string, MediaWorkKey[]?>(resource.Url, null)).ToArray();
            long rowRefreshes = 0;
            foreach (KeyValuePair<string, MediaWorkKey[]?> entry in dirty)
            {
                string url = entry.Key;
                using IDisposable fence = access.Enter(url);
                try
                {
                    // Only media rows of an unchanged watch were written (a finished download, a receipt, a retry
                    // state): read exactly those rows. Rereading the thread parsed all of its rows for one change
                    // and replaced them all with new long-lived copies.
                    if (entry.Value is { } rows && next.TryGetValue(url, out WorkCacheEntry? cached)
                        && TryRefreshMediaRows(access, cached.Snapshot.Media, cached.Generation, rows) is { } media)
                    {
                        next[url] = cached with { Snapshot = cached.Snapshot with { Media = Array.AsReadOnly(media) } };
                        rowRefreshes += rows.Length;
                        continue;
                    }
                    WorkResource? resource = access.FindResource(url);
                    if (resource == null || !resource.IsThread) next.Remove(url);
                    else next[url] = CreateWorkCacheEntry(resource, _workStore.LoadMedia(url, resource.Generation));
                }
                catch (Exception exception) when (exception is InvalidDataException or JsonException)
                {
                    // An unreadable row hides only its own watch. The row stays for the strict readers.
                    next.Remove(url);
                    warnings?.Add($"Could not read durable work for '{url}' ({exception.Message}); its journal entry was retained.");
                }
            }
            _workCacheEntries = next;
            PublishWorkCache();
            PerformanceDiagnostics.Record("registry.work-cache", full ? "full" : "targeted", value: dirty.Length);
            if (rowRefreshes > 0) PerformanceDiagnostics.Record("registry.work-cache", "rows", value: rowRefreshes);
        }
        catch
        {
            // Keep the last complete view. Recovery is explicit on the next external invalidation;
            // this does not schedule a self-triggering persistence retry loop.
            access.InvalidateAll();
            throw;
        }
    }

    /// <summary>
    /// The cached rows of one watch with the given changed rows read again, in their unchanged order. Null when the
    /// rows cannot be exchanged in place: a row that is new, was removed or belongs to another generation, or a store
    /// that has no point reads. The caller then rereads the watch and all its rows, which also establishes the
    /// journal's row order for a new row. Caller holds the resource fence.
    /// </summary>
    internal static MediaWork[]? TryRefreshMediaRows(WorkStateAccess access, IReadOnlyList<MediaWork> current,
        long generation, MediaWorkKey[] rows)
    {
        if (!access.SupportsPointReads) return null;
        MediaWork[]? next = null;
        foreach (MediaWorkKey key in rows)
        {
            if (key.Generation != generation) return null;
            int index = -1;
            for (int candidate = 0; candidate < current.Count; candidate++)
            {
                MediaWork item = current[candidate];
                if (string.Equals(item.MediaIdentifier, key.MediaId, StringComparison.Ordinal)
                    && string.Equals(item.Variant, key.Variant, StringComparison.Ordinal)
                    && string.Equals(item.DestinationPath, key.Target, StringComparison.Ordinal)
                    && string.Equals(item.ResourceUrl, key.Url, StringComparison.Ordinal))
                {
                    index = candidate;
                    break;
                }
            }
            if (index < 0) return null;
            MediaWork? row = access.FindMedia(key);
            if (row == null) return null;
            next ??= current.ToArray();
            next[index] = row;
        }
        return next ?? current.ToArray();
    }

    private void PublishWorkCache()
    {
        ThreadWorkSnapshot[] current = _workCacheEntries.Values.Select(entry => entry.Snapshot)
            .OrderBy(item => item.Url, StringComparer.Ordinal).ToArray();
        Volatile.Write(ref _workCacheByUrl, new ReadOnlyDictionary<string, ThreadWorkSnapshot>(
            current.ToDictionary(item => item.Url, StringComparer.Ordinal)));
        Volatile.Write(ref _workCache, current);
    }
}
