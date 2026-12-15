using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using MeowChan.Booru;
using MeowChan.Diagnostics;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

// Search-tab support of the search model: a tab keeps the immutable BooruSearchView it showed last, and switching puts that view back
// without repeating the search. Only the visible surfaces request missing or failed previews.
internal sealed partial class BooruSearchModel
{
    private readonly BooruPreviewBodies _localPreviewBodies = new(() => BooruPreviewHttp.DefaultPreviewCacheBytes);

    private BooruPreviewBodies PreviewBodiesFor(Binding? binding) =>
        (binding?.Previews as BooruHostPreviewPort)?.PreviewBodies
        ?? _bindings.Select(candidate => candidate.Previews).OfType<BooruHostPreviewPort>().FirstOrDefault()?.PreviewBodies
        ?? _localPreviewBodies;

    internal BooruSearchView ParkPreviewBodies(BooruSearchView view)
    {
        if (!view.Rows.Any(row => row.PreviewBytes != null)) return view;
        Binding? binding = BindingFor(view);
        return view with
        {
            Rows = view.Rows.Select(row => row.PreviewBytes is not { } body ? row : row with
            {
                PreviewBytes = null,
                StoredPreview = row.StoredPreview.Owner != null || binding?.Previews is BooruHostPreviewPort && !row.FromSavedPreview
                    ? row.StoredPreview : PreviewBodiesFor(binding).Keep(body)
            }).ToImmutableArray()
        };
    }

    internal BooruSearchView ReadParkedPreviews(BooruSearchView view)
    {
        if (!view.Rows.Any(row => row.Preview == BooruPreviewState.Ready && row.PreviewBytes == null)) return view;
        BooruHostPreviewPort? port = BindingFor(view)?.Previews as BooruHostPreviewPort;
        return view with
        {
            Rows = view.Rows.Select(row =>
            {
                if (row.Preview != BooruPreviewState.Ready || row.PreviewBytes != null) return row;
                byte[]? parked = row.StoredPreview.Read();
                byte[]? body = parked ?? port?.ReadCachedPreview(row.Post);
                return row with
                {
                    PreviewBytes = body,
                    FromSavedPreview = parked is not null && row.FromSavedPreview,
                    Preview = body != null ? BooruPreviewState.Ready
                        : row.Post.PreviewUrl is null ? BooruPreviewState.None : BooruPreviewState.Pending
                };
            }).ToImmutableArray()
        };
    }

    internal BooruSearchTabTarget ParkSavedPreviewBodies(BooruSearchTabTarget target)
    {
        if (target.Rows is not { Length: > 0 } rows) return target;
        BooruPreviewBodies bodies = PreviewBodiesFor(BindingFor(target.Source, target.Instance));
        return target with
        {
            Rows = Array.ConvertAll(rows, row => row.Preview is not { } body ? row
                : row with { Preview = null, StoredPreview = bodies.Keep(body) })
        };
    }

    internal (long Cached, long ActiveOutsideCache) PreviewBodyUsage()
    {
        BooruSearchView view = View;
        BooruPreviewBodies bodies = PreviewBodiesFor(BindingFor(view));
        HashSet<byte[]> seen = new(ReferenceEqualityComparer.Instance);
        long activeOutside = 0;
        foreach (BooruResultRowView row in view.Rows)
            if (row.PreviewBytes is { } body && seen.Add(body) && !bodies.Contains(body)) activeOutside += body.Length;
        return (bodies.Bytes, activeOutside);
    }

    internal void ReleaseParkedPreviews()
    {
        _localPreviewBodies.Clear();
        foreach (Binding binding in _bindings)
            if (binding.Previews is BooruHostPreviewPort port) port.PreviewBodies.Clear();
    }

    internal Action? EnsureSearchTab { get; set; }

    internal void SetSearchTabOwner(int id)
    {
        lock (_gate) _activeSearchTabId = id;
    }

    internal BooruSourceProfile? ProfileFor(BooruSearchView view) => BindingFor(view)?.Source?.BooruProfile;

    internal bool IsBound(BooruSearchView view) => BindingFor(view) is not null;

    internal bool CanDisplaySavedTarget(BooruSearchTabTarget target) => BindingFor(target.Source, target.Instance) is not null;

    private Binding? BindingFor(BooruSearchView view) => BindingFor(view.ProviderId, view.InstanceId);

    private Binding? BindingFor(string sourceId, string instanceId) =>
        _bindings.FirstOrDefault(binding => binding.IsAvailable && binding.Search.ProviderId == sourceId && binding.Search.InstanceId == instanceId);

    private static BooruSearchView BlankView(Binding binding) =>
        new(binding.Search.ProviderId, binding.Search.ProviderName, BooruInputMode.Tags, string.Empty,
            new BooruParsedInput(BooruInputKind.Empty), BooruSearchStatus.Idle, null, null, 1, true,
            ImmutableArray<BooruResultRowView>.Empty, null, null, null, InstanceId: binding.Search.InstanceId)
        { HasContentRules = binding.Content is not null };

    internal BooruSearchView NewDefaultSourceView() => !_defaultBinding.IsAvailable && _defaultBinding.Source is { } disabled
        ? NewDisabledSourceView(disabled) : BlankView(_defaultBinding);

    internal BooruSearchView? NewSourceView(string sourceId, string instanceId, BooruSearchView? draft = null)
    {
        if (BindingFor(sourceId, instanceId) is not { } binding) return null;
        BooruSearchView view = BlankView(binding);
        return draft is null ? view : view with
        {
            Mode = draft.Mode, Input = draft.Input, HasInputEdit = draft.HasInputEdit || draft.Input.Length != 0,
            Parsed = ParseInput(draft.Mode, draft.Input, sourceId, binding.Source)
        };
    }

    internal BooruSearchView NewDisabledSourceView(SourceDescription source, BooruSearchView? draft = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        BooruInputMode mode = draft?.Mode ?? BooruInputMode.Tags;
        string input = draft?.Input ?? string.Empty;
        return new BooruSearchView(source.SourceId, source.Name, mode, input,
            ParseInput(mode, input, source.SourceId, source), BooruSearchStatus.Unavailable,
            null, null, 1, true, ImmutableArray<BooruResultRowView>.Empty,
            null, BooruCodes.SourceUnavailable, null, InstanceId: BooruPostKey.DefaultInstance)
        { HasContentRules = _content is not null, HasInputEdit = draft?.HasInputEdit == true || input.Length != 0 };
    }

    private static BooruParsedInput ParseInput(BooruInputMode mode, string input, string sourceId, SourceDescription? source) =>
        BooruInput.Parse(mode, input, sourceId, source?.BooruProfile);

    private static bool MatchesView(BooruPostView post, BooruSearchView view) =>
        post.SourceId == view.ProviderId && post.Identity.InstanceId == view.InstanceId;

    internal BooruSearchView ViewFromTarget(BooruSearchTabTarget target, int resultLimit, SourceDescription? source)
    {
        if (target.Source == DerpibooruRules.SourceId)
            target = target with { Rows = null, Empty = false, LastResultPage = null };
        Binding? binding = BindingFor(target.Source, target.Instance);
        bool bound = binding is not null;
        source = binding?.Source ?? (source?.SourceId == target.Source ? source : null);
        BooruPagerLimits limits = new(target.MaximumPage, target.PostsPerPage);
        if (target.Query is not null)
        {
            limits = limits.ForSource(binding?.Source);
            if (target.Page > limits.Pages || target.Rows?.Length > limits.PostsPerPage)
                target = target with { Page = 1, Rows = null, IsEnd = true, Empty = false, LastResultPage = null };
        }
        BooruInputMode mode = target.Mode ?? target.DefaultMode;
        string? executedPost = target.PostId;
        if (executedPost is not null && mode == BooruInputMode.Tags)
            executedPost = BooruPostInput.CanonicalUrl(target.Source, executedPost) ?? executedPost;
        string input = target.Draft?.ToInput(target.Source, mode == BooruInputMode.Post) ?? executedPost ?? target.Query ?? string.Empty;
        var hidden = ImmutableArray.CreateBuilder<BooruPostId>();
        BooruContentFilter? filter = _content?.Snapshot.Filter;
        Func<BooruPostView, BooruPostView?>? resolve = null;
        if (target.Rows is { Length: > 0 } savedRows)
        {
            if (binding is null)
                PerformanceDiagnostics.Record("booru.tabs.rows.unbound", value: savedRows.Length);
            else
                using (PerformanceDiagnostics.Measure("booru.tabs.catalog.view"))
                    resolve = binding.Queue.ResolveSavedContent();
        }
        ImmutableArray<BooruResultRowView> rows = bound && target.Rows is { } cached
            ? cached.Take(resultLimit).Where(row => IsValidCachedPost(row.Post, target, source)).SelectMany(row =>
            {
                BooruPostView? post = row.IsKeyOnly || !BooruWorkspaceContent.Allows(filter, row.Post, target.Instance)
                    ? null : resolve!(BooruPostView.From(row.Post, target.Instance, cached: true));
                if (post is null || !BooruWorkspaceContent.Allows(filter, post))
                {
                    hidden.Add(row.Post.Id);
                    return Array.Empty<BooruResultRowView>();
                }
                BooruPreviewState preview = row.Preview is not null || row.StoredPreview.Owner != null ? BooruPreviewState.Ready
                    : post.PreviewUrl is not null ? BooruPreviewState.Pending : BooruPreviewState.None;
                return new[] { new BooruResultRowView(post, Preview: preview, PreviewBytes: row.Preview)
                    { StoredPreview = row.StoredPreview, FromSavedPreview = preview == BooruPreviewState.Ready } };
            }).ToImmutableArray()
            : ImmutableArray<BooruResultRowView>.Empty;
        BooruSearchStatus status = !bound ? BooruSearchStatus.Unavailable
            : !rows.IsEmpty || hidden.Count > 0 ? BooruSearchStatus.Results : target.Empty ? BooruSearchStatus.Empty : BooruSearchStatus.Idle;
        return new BooruSearchView(target.Source, binding?.Search.ProviderName ?? target.Source, mode, input,
            ParseInput(mode, input, target.Source, source), status, target.Query, target.PostId, target.Page, target.IsEnd, rows,
            null, bound ? null : BooruCodes.SourceUnavailable, null, InstanceId: target.Instance,
            NeedsLoad: status == BooruSearchStatus.Idle
                && (!string.IsNullOrWhiteSpace(input) || target.Query is not null || target.PostId is not null))
        {
            PagerLimits = limits, LastResultPage = target.KnownLastResultPage(limits.Pages), HiddenPosts = hidden.ToImmutable(),
            HasContentRules = _content is not null, HasInputEdit = target.Draft is not null,
            AIBooruGeneralOnly = target.AIBooruGeneralOnly, AccountIndependent = target.AccountIndependent ? true : null
        };
    }

    internal BooruSearchTabTarget RemoveInvalidCachedRows(BooruSearchTabTarget target, SourceDescription? source)
    {
        if (target.Rows is not { Length: > 0 } rows) return target;
        source = BindingFor(target.Source, target.Instance)?.Source ?? (source?.SourceId == target.Source ? source : null);
        // Tabs outside the restore limit skip ViewFromTarget. Keep the draft while removing damaged cached rows.
        BooruSearchTabRow[] valid = rows.Where(row => IsValidCachedPost(row.Post, target, source)).ToArray();
        return valid.Length == rows.Length ? target : target with { Rows = valid };
    }

    internal BooruSearchTabTarget RevalidateSavedTarget(BooruSearchTabTarget target)
    {
        if (target.Rows is not { Length: > 0 } rows || BindingFor(target.Source, target.Instance) is not { } binding)
            return target;
        var resolve = binding.Queue.ResolveSavedContent();
        return target with { Rows = rows.Select(row =>
        {
            if (row.IsKeyOnly) return row;
            BooruPostView? current = resolve(BooruPostView.From(row.Post, target.Instance, cached: true));
            return current is null ? BooruSearchTabRow.ForKey(row.Post.Id)
                : target.AccountIndependent ? row : row with { Post = current.Post };
        }).ToArray() };
    }

    private static bool IsValidCachedPost(BooruPost post, BooruSearchTabTarget target, SourceDescription? source)
    {
        if (post.Id.SourceId != target.Source) return false;
        if (source is not null)
            return SdkValidation.ValidateBooruPostResult(new BooruPostRequest(post.Id), new BooruPostSnapshot(post), source).Count == 0;
        try
        {
            // The SDK allows signed scores, while the archive claim mapper requires nonnegative counters.
            _ = BooruClaimMapper.Map(post with { Score = null }, target.Source, target.Instance);
            return true;
        }
        catch (InvalidDataException) { return false; }
    }

    internal ClosedBooruSearchTab.Entry CaptureClosedTab(BooruSearchView view, string? title, bool safebooru, BooruTabPosition? position)
    {
        Binding? binding = BindingFor(view);
        bool hasResults = view.Status is BooruSearchStatus.Results or BooruSearchStatus.Empty;
        // Account-backed searches need a fresh provider response. Philomena also applies HTTP freshness rules.
        if (binding is null || binding.Source?.Account is { Access: BooruAccountAccess.Optional or BooruAccountAccess.Required }
            || view.ProviderId == DerpibooruRules.SourceId)
            view = WithoutClosedResults(view);
        return new(ParkPreviewBodies(view), binding?.Search, _content?.Snapshot, title, safebooru, position, hasResults);
    }

    internal (BooruSearchView View, bool Refresh) RevalidateClosedTab(ClosedBooruSearchTab.Entry closed)
    {
        BooruSearchView view = closed.View;
        Binding? binding = BindingFor(view);
        bool sameSource = binding is not null && ReferenceEquals(binding.Search, closed.Source);
        if (sameSource && ReferenceEquals(closed.Content, _content?.Snapshot)) return (view,
            closed.HadResults && view.Status == BooruSearchStatus.Idle);

        view = WithoutClosedResults(view);
        if (binding is null) return (view, false);
        return (view with
        {
            ProviderName = binding.Search.ProviderName,
            Parsed = ParseInput(view.Mode, view.Input, view.ProviderId, binding.Source)
        }, sameSource && closed.HadResults);
    }

    private static BooruSearchView WithoutClosedResults(BooruSearchView view) => view with
    {
        Rows = [], HiddenPosts = [], LoadFilter = BooruLoadFilter.All, Status = BooruSearchStatus.Idle,
        Code = null, Notice = null, RetryAt = null, LastResultPage = null, IsEnd = true,
        NeedsLoad = view.ExecutedQuery is not null || view.ExecutedPostId is not null
    };

    /// <summary>
    /// Shows <paramref name="snapshot"/> (null: a blank search) as the current state. A request that is still running is cancelled
    /// (the tab left behind shows "search again"). Restored rows start with unknown local state until the queue is read again.
    /// </summary>
    internal void Restore(BooruSearchView? snapshot, int? tabId)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _activeSearchTabId = tabId;
            BooruSearchView next = ReadParkedPreviews(FilterView(snapshot ?? NewDefaultSourceView()));
            bool bound = IsBound(next);
            ImmutableArray<BooruResultRowView> rows = (bound ? next.Rows : ImmutableArray<BooruResultRowView>.Empty)
                .Where(row => MatchesView(row.Post, next))
                .Select(row => row with
                {
                    Load = BooruRowLoad.Idle, LoadCode = null, Local = default,
                    Preview = row.Preview == BooruPreviewState.Loading ? BooruPreviewState.Pending : row.Preview
                })
                .ToImmutableArray();
            // A search that was still running when the tab was left has no rows; it is offered again, never resumed.
            BooruSearchStatus status = bound ? (next.IsBusy ? BooruSearchStatus.Idle : next.Status) : BooruSearchStatus.Unavailable;
            _view = next with { Rows = rows, Status = status, Code = bound ? next.Code : BooruCodes.SourceUnavailable,
                Notice = null, Restored = true };
            ReplaceRequest(needsRequest: !rows.IsEmpty);
        }
        RaiseChanged();
        OnLocalStatesChanged();
    }
}
