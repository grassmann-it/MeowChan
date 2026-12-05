namespace MeowChan;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Immutable;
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
    private sealed record WorkCacheEntry(long Generation, ThreadWorkSnapshot Snapshot, CompletionMediaCounts Counts);
    private Dictionary<string, WorkCacheEntry> _workCacheEntries = new(StringComparer.Ordinal);
    private (long Connection, long Version)? _workProjectionVersion;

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

    private static WorkCacheEntry CreateWorkCacheEntry(WorkResource resource, IReadOnlyList<MediaWork> media,
        CompletionMediaCounts counts)
        => CreateWorkCacheEntry(WorkResourceSummary.From(resource), media, counts);

    private static WorkCacheEntry CreateWorkCacheEntry(WorkResourceSummary resource, IReadOnlyList<MediaWork> media,
        CompletionMediaCounts counts)
        => new(resource.Generation, new ThreadWorkSnapshot(resource.Url, resource.Intent, resource.Source,
            resource.EndObservedAt, resource.CapturePending, media) { ArchiveOnce = resource.ArchiveOnce }, counts);

    private void RefreshWorkCache(List<string>? warnings = null, IReadOnlySet<string>? reportedUnreadable = null, bool publish = true)
    {
        if (_workStore == null) return;
        WorkStateAccess access = WorkStateAccess.For(_workStore);
        try
        {
            WorkStateStore? sqlite = _workStore as WorkStateStore;
            var version = sqlite?.ReadProjectionVersion();
            if (version != _workProjectionVersion) access.InvalidateAll();
            (bool full, WorkCacheChange[] changes) = access.TakeDirtyChanges();
            if (!full && changes.Length == 0) return;
            using var measurement = PerformanceDiagnostics.Measure("registry.work-cache");
            Dictionary<string, WorkCacheEntry> next = full ? new(StringComparer.Ordinal) : new(_workCacheEntries, StringComparer.Ordinal);
            // Full reconstruction is explicit: startup/recovery, external changes or bounded-set overflow.
            if (full) changes = (sqlite != null ? sqlite.LoadResourceUrls()
                : access.LoadReadableResources().Resources.Where(resource => resource.IsThread).Select(resource => resource.Url))
                .Select(url => new WorkCacheChange(url, null)).ToArray();
            int incremental = 0;
            foreach (WorkCacheChange change in changes)
            {
                string url = change.Url;
                using IDisposable fence = access.Enter(url);
                try
                {
                    MediaWorkKey[]? keys = access.MergeLatestMediaKeys(change);
                    if (keys != null && next.TryGetValue(url, out WorkCacheEntry? prior)
                        && prior.Snapshot.Media is ImmutableList<MediaWork> media
                        && TryRefreshMediaRows(access, media, prior.Generation, keys, prior.Counts) is { } updated)
                    {
                        next[url] = prior with { Snapshot = prior.Snapshot with { Media = updated.Media }, Counts = updated.Counts };
                        incremental++;
                        continue;
                    }
                    WorkResourceSummary? resource = access.FindOwnerSummary(url);
                    if (resource == null || !resource.Value.IsThread) next.Remove(url);
                    else
                    {
                        IReadOnlyList<MediaWork> rows = _workStore.LoadMedia(url, resource.Value.Generation);
                        IReadOnlyList<MediaWork> published = sqlite != null ? rows.ToImmutableList() : Array.AsReadOnly(rows.ToArray());
                        next[url] = CreateWorkCacheEntry(resource.Value, published, CompletionMediaCounts.From(rows));
                    }
                }
                catch (Exception exception) when (exception is InvalidDataException or JsonException)
                {
                    // An unreadable row hides only its own watch. The row stays for the strict readers.
                    next.Remove(url);
                    if (reportedUnreadable?.Contains(url) != true)
                        warnings?.Add($"Could not read durable work for '{url}' ({exception.Message}); its journal entry was retained.");
                }
            }
            // If another connection wrote during the batch, don't publish a mixed-generation view
            // or authorize completion from it. One coalesced wakeup can rebuild from the new version.
            if (sqlite?.ReadProjectionVersion() != version)
            {
                access.InvalidateAll();
                SignalChanged();
                return;
            }
            _workProjectionVersion = version;
            _workCacheEntries = next;
            if (publish) PublishWorkCache();
            PerformanceDiagnostics.Record("registry.work-cache", full ? "full" : "targeted", value: changes.Length);
            if (incremental != 0) PerformanceDiagnostics.Record("registry.work-cache", "incremental", value: incremental);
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
    internal static (ImmutableList<MediaWork> Media, CompletionMediaCounts Counts)? TryRefreshMediaRows(
        WorkStateAccess access, ImmutableList<MediaWork> current, long generation, MediaWorkKey[] rows,
        CompletionMediaCounts counts)
    {
        if (!access.SupportsPointReads) return null;
        try
        {
            foreach (MediaWorkKey key in rows)
            {
                if (key.Generation != generation || access.FindMedia(key) is not { } row) return null;
                current = CompletionMedia.Update(current, row, out MediaWork? previous);
                if (previous == null || MediaWorkKey.Of(previous) != key) return null;
                counts = counts.Replace(previous, row);
            }
            return (current, counts);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException)
        {
            return null; // Let the full read decide whether to hide the watch.
        }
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
