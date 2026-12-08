using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;

namespace MeowChan.Desktop.Booru;

internal enum BooruBulkPhase { Idle, Running, Finished }

/// <summary>Why the listing of "Download all of this search" stopped. Never "complete": the source only ever lists what its page limit allows.</summary>
internal enum BooruBulkEnd
{
    None,
    /// <summary>The configured page limit was reached; the search may have more results.</summary>
    PageLimit,
    /// <summary>The source reported that there is nothing after the last page it returned.</summary>
    SourceEnd,
    /// <summary>The source stopped answering (pause, rate limit, offline, denied, error); the rest was not listed.</summary>
    Blocked,
    Canceled
}

/// <summary>What "Download all of this search" found and queued so far, deduplicated by post identity.</summary>
internal sealed record BooruBulkView(BooruBulkPhase Phase, string? Query = null, int PagesRead = 0, int Found = 0, int Queued = 0,
    int AlreadyQueued = 0, int AlreadySaved = 0, int NoOriginal = 0, int Failed = 0, BooruBulkEnd End = BooruBulkEnd.None)
{
    internal int? TabId { get; init; }
    internal int HiddenCount { get; init; }
    internal long OperationId { get; init; }
    internal long ResultId { get; init; }
    internal (string Source, string Instance) Scope { get; init; }
    internal BooruPagerLimits PagerLimits { get; init; } = BooruPagerLimits.Default;
    internal bool PageOnly { get; init; }
    internal int? PageNumber { get; init; }
    internal bool IsRunning => Phase == BooruBulkPhase.Running;
}

// "Download all of this search": the existing results of the shown search, bounded by the source's real page limit, handed to the same
// queue port as the single "Load original" button (so provenance, de-duplication and the Downloads integration are the existing ones).
// The watcher only takes posts that are new after its creation; this is the explicit one-time backfill.
internal sealed partial class BooruSearchModel
{
    private int? _activeSearchTabId;
    private BooruBulkView _bulk = new(BooruBulkPhase.Idle);
    // The cancel action of the running collection (its token source is a local of DownloadAllAsync, so this class owns no extra disposable field).
    private Action? _cancelBulk;

    internal BooruBulkView Bulk { get { lock (_gate) return _bulk; } }

    /// <summary>True for a shown tag search (not a one-shot post) that is not busy, not paused and not already being collected.</summary>
    internal bool CanDownloadAll
    {
        get
        {
            lock (_gate) return CanDownloadAllLocked();
        }
    }

    private bool CanDownloadAllLocked() => !_disposed && _content?.HasChoice != false && !_bulk.IsRunning
        && _view.ExecutedQuery is not null && !_view.IsPostResult
        && _view.Status is BooruSearchStatus.Results or BooruSearchStatus.Empty && PauseEnd(_view) is null;

    /// <summary>True for a shown tag search page with loaded results that is not busy, not paused and not already being collected.</summary>
    internal bool CanDownloadPage
    {
        get
        {
            lock (_gate) return CanDownloadPageLocked();
        }
    }

    private bool CanDownloadPageLocked() => !_disposed && _content?.HasChoice != false && !_bulk.IsRunning
        && _view.ExecutedQuery is not null && !_view.IsPostResult
        && _view.Status == BooruSearchStatus.Results && !_view.Rows.IsEmpty && PauseEnd(_view) is null;

    /// <summary>Stops the running collection; what was queued before stays queued.</summary>
    internal bool CancelBulk(int? tabId = null, long? operationId = null)
    {
        lock (_gate)
        {
            if (_cancelBulk is not { } cancel || _bulk.TabId != (tabId ?? _activeSearchTabId)
                || operationId is { } expected && _bulk.OperationId != expected)
                return false;
            cancel();
            return true;
        }
    }

    internal async Task DownloadAllAsync()
    {
        using RequestLifetime? lifetime = AcquireModelLifetime();
        if (lifetime is null) return;
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        BooruBulkView state;
        Binding binding;
        lock (_gate)
        {
            if (!CanDownloadAllLocked() || BindingFor(_view) is not { } current) return;
            binding = current;
            _cancelBulk = source.Cancel;
            _bulk = state = new BooruBulkView(BooruBulkPhase.Running, _view.ExecutedQuery)
            {
                TabId = _activeSearchTabId,
                OperationId = _bulk.OperationId + 1,
                Scope = (_view.ProviderId, _view.InstanceId),
                ResultId = _view.ResultId,
                PagerLimits = _view.PagerLimits
            };
        }
        RaiseChanged();
        BooruBulkEnd end;
        try { (state, end) = await CollectAsync(state, binding, source.Token).ConfigureAwait(false); }
        finally
        {
            lock (_gate) _cancelBulk = null;
        }
        lock (_gate)
        {
            if (_disposed) return;
            _bulk = state with { Phase = BooruBulkPhase.Finished, End = end == BooruBulkEnd.None ? BooruBulkEnd.Blocked : end };
        }
        RaiseChanged();
    }

    /// <summary>Queues all allowed loaded posts on the currently displayed results page without issuing another search request.</summary>
    internal async Task DownloadPageAsync()
    {
        using RequestLifetime? lifetime = AcquireModelLifetime();
        if (lifetime is null) return;
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        BooruBulkView state;
        Binding binding;
        ImmutableArray<BooruResultRowView> rows;
        lock (_gate)
        {
            if (!CanDownloadPageLocked() || BindingFor(_view) is not { } current) return;
            binding = current;
            rows = _view.Rows;
            _cancelBulk = source.Cancel;
            _bulk = state = new BooruBulkView(BooruBulkPhase.Running, _view.ExecutedQuery, PagesRead: 1)
            {
                TabId = _activeSearchTabId,
                OperationId = _bulk.OperationId + 1,
                Scope = (_view.ProviderId, _view.InstanceId),
                ResultId = _view.ResultId,
                PagerLimits = _view.PagerLimits,
                PageOnly = true,
                PageNumber = _view.Page
            };
        }
        RaiseChanged();
        BooruBulkEnd end;
        try
        {
            HashSet<BooruPostKey> seen = new();
            (state, end) = await QueuePostsAsync(state, binding, rows.Select(row => row.Post), seen, source.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate) _cancelBulk = null;
        }
        lock (_gate)
        {
            if (_disposed) return;
            _bulk = state with
            {
                Phase = BooruBulkPhase.Finished,
                End = end == BooruBulkEnd.None ? BooruBulkEnd.SourceEnd : end
            };
        }
        RaiseChanged();
    }

    private async Task<(BooruBulkView State, BooruBulkEnd End)> CollectAsync(BooruBulkView state, Binding binding, CancellationToken token)
    {
        string query = state.Query!;
        BooruPagerLimits limits = state.PagerLimits;
        BooruBulkEnd end = BooruBulkEnd.None;
        HashSet<BooruPostKey> seen = new();
        for (int page = 1; page <= limits.Pages && end == BooruBulkEnd.None && !token.IsCancellationRequested; page++)
        {
            BooruCallResult<BooruResultPage> result;
            try { result = await binding.Search.SearchObservedAsync(query, page, limits.PostsPerPage, binding.Queue, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { end = BooruBulkEnd.Canceled; break; }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                result = BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed, "exception");
            }
            if (token.IsCancellationRequested) { end = BooruBulkEnd.Canceled; break; }
            if (result.Status != BooruCallStatus.Ok || result.Value is not { } value)
            {
                end = BooruBulkEnd.Blocked;
                break;
            }
            state = state with { PagesRead = page };
            (state, end) = await QueuePostsAsync(state, binding, value.Posts, seen, token).ConfigureAwait(false);
            if (end != BooruBulkEnd.None) break;
            if (value.IsEnd || value.Posts.IsEmpty) end = BooruBulkEnd.SourceEnd;
            else if (page >= limits.Pages) end = BooruBulkEnd.PageLimit;
        }
        return (state, token.IsCancellationRequested ? BooruBulkEnd.Canceled : end);
    }

    private async Task<(BooruBulkView State, BooruBulkEnd End)> QueuePostsAsync(
        BooruBulkView state, Binding binding, IEnumerable<BooruPostView> posts, HashSet<BooruPostKey> seen, CancellationToken token)
    {
        string query = state.Query!;
        BooruBulkEnd end = BooruBulkEnd.None;
        foreach (BooruPostView post in posts)
        {
            if (token.IsCancellationRequested) { end = BooruBulkEnd.Canceled; break; }
            if (!seen.Add(post.Identity)) continue;
            state = state with { Found = state.Found + 1 };
            if (!IsMediaAllowed(post))
            {
                state = state with { HiddenCount = state.HiddenCount + 1 };
                Publish(state);
                continue;
            }
            if (post.OriginalAccess != BooruOriginalAccess.Available)
            {
                state = state with { NoOriginal = state.NoOriginal + 1 };
                Publish(state);
                continue;
            }
            BooruLoadResult load;
            try { load = await binding.Queue.LoadOriginalAsync(post, BooruLoadOrigin.Search, query, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { end = BooruBulkEnd.Canceled; break; }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                load = new BooruLoadResult(BooruLoadStatus.Failed, "exception");
            }
            state = load.Status switch
            {
                BooruLoadStatus.Queued => state with { Queued = state.Queued + 1 },
                BooruLoadStatus.AlreadyQueued => state with { AlreadyQueued = state.AlreadyQueued + 1 },
                BooruLoadStatus.AlreadyLoaded => state with { AlreadySaved = state.AlreadySaved + 1 },
                BooruLoadStatus.NoOriginal or BooruLoadStatus.Restricted => state with { NoOriginal = state.NoOriginal + 1 },
                _ => state with { Failed = state.Failed + 1 }
            };
            Publish(state);
        }
        return (state, token.IsCancellationRequested ? BooruBulkEnd.Canceled : end);
    }

    private void Publish(BooruBulkView state)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _bulk = state;
        }
        RaiseChanged();
    }
}
