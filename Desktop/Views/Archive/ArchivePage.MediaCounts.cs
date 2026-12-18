using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Diagnostics;
using MeowChan.Persistence;

namespace MeowChan;

public partial class ArchivePage
{
    private readonly SemaphoreSlim _archiveMediaCountGate = new(1, 1);
    private LatestUiWork<MediaCountRequest>? _archiveMediaCounts;
    private int _archiveMediaCountRevision;
    private string? _archiveMediaCountDatabasePath;
    private bool _archiveMediaCountWasVisible;
    private bool _archiveMediaCountsDirty = true;
    private bool _obscuredByGallery;
    private ArchiveThreadRow[] _archiveMediaCountRows = [];
    private ArchiveSearchRequest? _archiveMediaCountQuery;
    internal bool IsObscuredByGallery => _obscuredByGallery;
    internal long ArchiveMediaCountScansSkippedWhileObscured { get; private set; }
    internal long ArchiveMediaCountScanStarts => _archiveMediaCounts?.Starts ?? 0;
    internal long ArchiveMediaCountScanCancellations => _archiveMediaCounts?.Cancellations ?? 0;
    internal long ArchiveMediaCountApplications { get; private set; }
    internal long ArchiveMediaCountStaleResults { get; private set; }

    /// <summary>Cancel once on coverage; keep the active slot until lingering I/O actually returns.</summary>
    internal void SetObscuredByGallery(bool obscured)
    {
        if (_obscuredByGallery == obscured) return;
        _obscuredByGallery = obscured;
        _mediaSidebar?.SetSectionsObscured(obscured);
        ArchiveAttachmentView.SetLoadingSuspended(this, obscured);
        if (_largeReader) ArchiveAttachmentView.SetLoadingSuspended(ArchiveListPane, obscured || LargeReaderListBlocked);
        if (obscured)
        {
            _mediaSidebar?.InvalidateTagEditor();
            _mediaSidebar?.StageBar?.PresentRating(null, null);
            _mediaSidebar?.DescribeMediaHeader(null);
            _mediaSidebar?.SetStageHeaderCommands();
            PresentSidebarStagePosition();
            _ = PauseInlineVideos(); // R10: the gallery's video is the one that plays
        }
        ReaderCoverageChanged();
        if (obscured) CancelArchiveMediaCounts();
        else { NotifyArchiveMediaCountsChanged(); ResumeMediaSidebar(); }
    }

    private IReadOnlyDictionary<string, ArchiveMediaCountWorkStamp> _archiveMediaCountWork = new Dictionary<string, ArchiveMediaCountWorkStamp>();
    // P-084: counts per row for (revision, work stamp), scoped to one applied query and profile database.
    private readonly ArchiveMediaCountCache _archiveMediaCountCache = new();
    private ArchiveSearchRequest? _archiveMediaCountCacheQuery;
    private string? _archiveMediaCountCacheDatabase;
    private long _archiveMediaCountInventories, _archiveMediaCountDirectoryBatches;
    private bool _archiveMediaCountLayoutSubscribed;
    private Task? _archiveMediaCountObservedDrain;
    /// <summary>Thread inventories (manifest read and file stats) actually started.</summary>
    internal long ArchiveMediaCountInventories => Interlocked.Read(ref _archiveMediaCountInventories);
    /// <summary>Batched media-directory reads; one per scan with uncached rows, never one per row.</summary>
    internal long ArchiveMediaCountDirectoryBatches => Interlocked.Read(ref _archiveMediaCountDirectoryBatches);
    /// <summary>Rows served from the per-revision/work-stamp cache without inventory, stat or SQL.</summary>
    internal long ArchiveMediaCountCacheHits { get; private set; }
    /// <summary>Count requests fully answered from the cache: no reader, no scan.</summary>
    internal long ArchiveMediaCountCachedApplications { get; private set; }
    internal long ArchiveMediaCountStampMaps { get; private set; }
    internal ArchiveMediaCountCache ArchiveMediaCountCache => _archiveMediaCountCache;
    /// <summary>LayoutUpdated is observed only while a visibility request is open (pending hidden work or a running scan).</summary>
    internal bool ArchiveMediaCountLayoutSubscribed => _archiveMediaCountLayoutSubscribed;
    internal long ArchiveMediaCountLayoutSubscriptions { get; private set; }
    internal Task ArchiveMediaCountTask { get; private set; } = Task.CompletedTask;
    internal Func<IEnumerable<string>, CancellationToken, Task<ArchiveThreadMediaCount>> ReadArchiveMediaInventoryAsync { get; set; } =
        (directories, token) => ArchiveThreadMediaInventory.ReadAsync(directories, token);
    private sealed record MediaCountRequest(ArchiveThreadRow[] Rows, IReadOnlyDictionary<string, ThreadWorkSnapshot> Work,
        IReadOnlyDictionary<string, ArchiveMediaCountWorkStamp> Stamps,
        Func<IEnumerable<string>, CancellationToken, Task<ArchiveThreadMediaCount>> Inventory,
        Func<CancellationToken, Task<ArchiveReader>> OpenReader, ArchiveSearchRequest Query, string Database, int Revision, int Epoch, long Id);

    private void InitializeArchiveMediaCounts()
    {
        AttachedToVisualTree += (_, _) => ObserveArchiveMediaCountVisibility();
        DetachedFromVisualTree += (_, _) => ObserveArchiveMediaCountVisibility();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty) ObserveArchiveMediaCountVisibility();
        };
        // Layout catches effective ancestor visibility, but only while a visibility request is open.
        DetachedFromVisualTree += (_, _) => UnsubscribeArchiveMediaCountLayout();
    }

    private void OnArchiveMediaCountLayoutUpdated(object? sender, EventArgs e) => ObserveArchiveMediaCountVisibility();

    private bool ArchiveMediaCountsVisible => _largeReader
        ? IsThreadListVisible && ArchiveListPane.IsAttachedToVisualTree()
        : IsEffectivelyVisible && this.IsAttachedToVisualTree();

    // Open request: counts wait for this page to become visible, or a scan runs that hiding must cancel.
    private void UpdateArchiveMediaCountLayoutSubscription()
    {
        bool attached = this.IsAttachedToVisualTree();
        bool visible = ArchiveMediaCountsVisible;
        bool open = !_ended && attached && ((_archiveMediaCountsDirty && !visible) || _archiveMediaCounts?.IsRunning == true);
        if (open) SubscribeArchiveMediaCountLayout(visible);
        else UnsubscribeArchiveMediaCountLayout();
    }

    private void SubscribeArchiveMediaCountLayout(bool visible)
    {
        if (_archiveMediaCountLayoutSubscribed) return;
        // Unobserved ancestor changes may have left the edge stale; observe from the current state.
        _archiveMediaCountWasVisible = visible;
        LayoutUpdated += OnArchiveMediaCountLayoutUpdated;
        _archiveMediaCountLayoutSubscribed = true;
        ArchiveMediaCountLayoutSubscriptions++;
    }

    private void UnsubscribeArchiveMediaCountLayout()
    {
        if (!_archiveMediaCountLayoutSubscribed) return;
        LayoutUpdated -= OnArchiveMediaCountLayoutUpdated;
        _archiveMediaCountLayoutSubscribed = false;
    }

    private void ObserveArchiveMediaCountVisibility()
    {
        bool visible = ArchiveMediaCountsVisible;
        if (visible == _archiveMediaCountWasVisible) return;
        _archiveMediaCountWasVisible = visible;
        if (visible) NotifyArchiveMediaCountsChanged();
        else CancelArchiveMediaCounts();
        UpdateArchiveMediaCountLayoutSubscription();
    }

    private IReadOnlyDictionary<string, ThreadWorkSnapshot> CurrentMediaCountWork(ArchiveThreadRow[] rows)
    {
        HashSet<string> urls = rows.Select(row => row.Summary.Url).ToHashSet(StringComparer.Ordinal);
        return (GetWorkSnapshots?.Invoke() ?? Array.Empty<ThreadWorkSnapshot>()).Where(work => urls.Contains(work.Url))
            .GroupBy(work => work.Url, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    }
    // Unchanged work snapshot instances keep their stamp: a frame does not restamp every row's media.
    private IReadOnlyDictionary<string, ArchiveMediaCountWorkStamp> MediaCountWorkStamps(IReadOnlyDictionary<string, ThreadWorkSnapshot> work)
    {
        ArchiveMediaCountStampMaps++;
        return work.ToDictionary(pair => pair.Key, pair => _archiveMediaCountCache.Stamp(pair.Value)!, StringComparer.Ordinal);
    }

    /// <summary>Explicit refresh: the next count re-reads every shown row (catches files lost outside the work journal).</summary>
    internal void InvalidateArchiveMediaCountCache()
    {
        _archiveMediaCountCache.Clear();
        _archiveMediaCountsDirty = true;
    }

    private void ScopeArchiveMediaCountCache()
    {
        if (ReferenceEquals(_archiveMediaCountCacheQuery, _appliedSearch)
            && StringComparer.Ordinal.Equals(_archiveMediaCountCacheDatabase, _archiveMediaCountDatabasePath)) return;
        _archiveMediaCountCache.Clear();
        _archiveMediaCountCacheQuery = _appliedSearch;
        _archiveMediaCountCacheDatabase = _archiveMediaCountDatabasePath;
    }

    // Updates inventory only: no applied-query, work-filter, row, selection or focus replacement.
    internal void NotifyArchiveMediaCountsChanged()
    {
        if (_ended || LargeReaderListBlocked || !CanRead || _busy || _openReader == null || !_listLoaded) return;
        if (!ArchiveMediaCountsVisible)
        {
            // Hidden: remember the change and watch layout until the page is shown again.
            _archiveMediaCountsDirty = true;
            UpdateArchiveMediaCountLayoutSubscription();
            return;
        }
        if (_obscuredByGallery)
        {
            _archiveMediaCountsDirty = true;
            ArchiveMediaCountScansSkippedWhileObscured++;
            PerformanceDiagnostics.Record("archive.counts", "covered-skip", revision: _archiveMediaCountRevision);
            return;
        }
        ArchiveThreadRow[] rows = ArchiveVisibleRows;
        if (_archiveMediaCountsDirty)
        {
            BeginArchiveMediaCounts(rows);
            return;
        }
        var work = CurrentMediaCountWork(rows);
        var stamps = MediaCountWorkStamps(work);
        bool sameWork = stamps.Count == _archiveMediaCountWork.Count
            && stamps.All(pair => _archiveMediaCountWork.TryGetValue(pair.Key, out var prior) && pair.Value.SameAs(prior));
        if (sameWork && ReferenceEquals(_archiveMediaCountQuery, _appliedSearch)
            && rows.SequenceEqual(_archiveMediaCountRows, ReferenceEqualityComparer.Instance)) return;
        BeginArchiveMediaCounts(rows, work);
    }

    private void BeginArchiveMediaCounts(ArchiveThreadRow[] rows, IReadOnlyDictionary<string, ThreadWorkSnapshot>? work = null)
    {
        _archiveMediaCountsDirty = true;
        if (_ended || _obscuredByGallery || _openReader == null || _appliedSearch == null || _archiveMediaCountDatabasePath == null
            || rows.Length == 0) return;
        if (!ArchiveMediaCountsVisible) { UpdateArchiveMediaCountLayoutSubscription(); return; }
        ScopeArchiveMediaCountCache();
        _archiveMediaCountCache.Retain(rows);
        work ??= CurrentMediaCountWork(rows);
        var stamps = MediaCountWorkStamps(work);
        _archiveMediaCountWork = stamps;
        _archiveMediaCountRows = rows;
        _archiveMediaCountQuery = _appliedSearch;
        _archiveMediaCountsDirty = false;
        var request = new MediaCountRequest(rows, work, stamps, ReadArchiveMediaInventoryAsync, _openReader, _appliedSearch,
            _archiveMediaCountDatabasePath, ++_archiveMediaCountRevision, _archiveMediaCountCache.Epoch, PerformanceDiagnostics.NextId());
        // Stable rows are answered now, by reference/revision and work stamp: no inventory, stat or SQL.
        if (ApplyCachedMediaCounts(request, countHits: true).Length == 0)
        {
            ArchiveMediaCountCachedApplications++;
            PerformanceDiagnostics.Record("archive.counts", "cached", request.Id, revision: request.Revision, value: rows.Length);
            UpdateArchiveMediaCountLayoutSubscription();
            return;
        }
        _archiveMediaCounts ??= new LatestUiWork<MediaCountRequest>(LoadArchiveMediaCountsAsync, _lifetime.Token);
        // Visible invalidations replace one pending request; they never cancel/restart the active scan.
        Task drain = _archiveMediaCounts.Request(request);
        ArchiveMediaCountTask = drain;
        if (!ReferenceEquals(drain, _archiveMediaCountObservedDrain))
        {
            _archiveMediaCountObservedDrain = drain;
            // A finished drain closes the visibility request: stop observing layout again.
            _ = drain.ContinueWith(_ => UpdateArchiveMediaCountLayoutSubscription(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
        }
        UpdateArchiveMediaCountLayoutSubscription();
    }

    // Applies cached counts to the request's rows (unless the request is no longer current) and returns
    // the rows within one result page that still need inventory.
    private ArchiveThreadRow[] ApplyCachedMediaCounts(MediaCountRequest request, bool countHits, bool apply = true)
    {
        List<ArchiveThreadRow> stale = new();
        foreach (ArchiveThreadRow row in request.Rows.Take(_archivePageSize))
        {
            if (_archiveMediaCountCache.TryGet(row.Summary, request.Stamps.GetValueOrDefault(row.Summary.Url), out ArchiveThreadMediaCount? count))
            {
                if (countHits) ArchiveMediaCountCacheHits++;
                if (apply) row.SetMediaCount(count, request.Work.GetValueOrDefault(row.Summary.Url));
            }
            else stale.Add(row);
        }
        return stale.ToArray();
    }

    private bool CanApplyMediaCount(MediaCountRequest request, CancellationToken token) => !_ended && !_obscuredByGallery
        && !LargeReaderListBlocked
        && !token.IsCancellationRequested && request.Revision == _archiveMediaCountRevision
        && ReferenceEquals(request.Query, _appliedSearch)
        && StringComparer.Ordinal.Equals(request.Database, _archiveMediaCountDatabasePath)
        && request.Rows.SequenceEqual(ArchiveVisibleRows, ReferenceEqualityComparer.Instance);

    private async Task LoadArchiveMediaCountsAsync(MediaCountRequest request, CancellationToken token)
    {
        using var measurement = PerformanceDiagnostics.Measure("archive.counts.scan", request.Id, revision: request.Revision);
        // A superseded scan may have stored some rows meanwhile; only the rest is read.
        ArchiveThreadRow[] stale = ApplyCachedMediaCounts(request, countHits: false, apply: CanApplyMediaCount(request, token));
        if (stale.Length == 0)
        {
            if (CanApplyMediaCount(request, token)) ArchiveMediaCountApplications++; else ArchiveMediaCountStaleResults++;
            PerformanceDiagnostics.Record("archive.counts", "cached", request.Id, revision: request.Revision, value: 0);
            return;
        }
        try
        {
            var counts = await Task.Run(async () =>
            {
                // Keep the gate even for a cancelled, non-cooperative filesystem call.
                await _archiveMediaCountGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    await using ArchiveReader reader = await request.OpenReader(token).ConfigureAwait(false);
                    if (!StringComparer.Ordinal.Equals(reader.DatabasePath, request.Database)) return null;
                    // One batched directory read for every uncached row instead of one query per row.
                    Interlocked.Increment(ref _archiveMediaCountDirectoryBatches);
                    IReadOnlyDictionary<ResourceId, IReadOnlyList<string>> directories = await reader.GetMediaDirectoriesBatchAsync(
                        stale.Select(row => row.Summary.Id).ToArray(), token).ConfigureAwait(false);
                    Dictionary<ResourceId, ArchiveThreadMediaCount> values = new();
                    foreach (ArchiveThreadRow row in stale)
                    {
                        token.ThrowIfCancellationRequested();
                        Interlocked.Increment(ref _archiveMediaCountInventories);
                        IEnumerable<string> recorded = directories.GetValueOrDefault(row.Summary.Id) ?? Array.Empty<string>();
                        values[row.Summary.Id] = await request.Inventory(recorded.Append(row.Summary.MediaDirectory), token).ConfigureAwait(false);
                    }
                    return values;
                }
                finally { _archiveMediaCountGate.Release(); }
            }, token);
            // A complete answer is a fact for its revision and work stamp, even when a newer request superseded it.
            if (counts != null && !token.IsCancellationRequested)
                foreach (ArchiveThreadRow row in stale)
                    if (counts.TryGetValue(row.Summary.Id, out var stored))
                        _archiveMediaCountCache.Store(request.Epoch, row.Summary, request.Stamps.GetValueOrDefault(row.Summary.Url), stored);
            if (counts == null || !CanApplyMediaCount(request, token))
            {
                ArchiveMediaCountStaleResults++;
                PerformanceDiagnostics.Record("archive.counts", "stale", request.Id, revision: request.Revision);
                return;
            }
            foreach (ArchiveThreadRow row in stale)
                if (counts.TryGetValue(row.Summary.Id, out var count)) row.SetMediaCount(count, request.Work.GetValueOrDefault(row.Summary.Url));
            ArchiveMediaCountApplications++;
            PerformanceDiagnostics.Record("archive.counts", "applied", request.Id, revision: request.Revision, value: counts.Count);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { PerformanceDiagnostics.Record("archive.counts", "cancelled", request.Id, revision: request.Revision); }
        catch (Exception error)
        {
            if (CanApplyMediaCount(request, token))
                foreach (ArchiveThreadRow row in stale) row.SetMediaCount(new(null, Error: error.Message), request.Work.GetValueOrDefault(row.Summary.Url));
            PerformanceDiagnostics.Record("archive.counts", "failed", request.Id, revision: request.Revision);
        }
    }

    // EndLifetime closes request admission first. A cancelled filesystem call may still own the gate.
    private async Task DisposeArchiveMediaCountsAsync()
    {
        CancelArchiveMediaCounts();
        try { await ArchiveMediaCountTask; }
        catch { /* The scan reports its own errors. Cleanup must still run. */ }
        finally { _archiveMediaCountGate.Dispose(); }
    }

    private void CancelArchiveMediaCounts()
    {
        ++_archiveMediaCountRevision;
        _archiveMediaCountsDirty = true;
        _archiveMediaCounts?.Cancel();
    }
}
