using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Booru;

namespace MeowChan.Desktop.Booru;

internal enum BooruSearchStatus
{
    Idle, Searching, Results, Empty, Offline, RateLimited, Cooldown, Denied, NotFound, Unavailable, Failed, InvalidInput
}

internal readonly record struct BooruPagerLimits(int Pages, int PostsPerPage)
{
    internal static BooruPagerLimits Default => new(Config.BooruSearchPagesDefault, Config.BooruSearchPostsPerPageDefault);

    internal BooruPagerLimits ForSource(SourceDescription? source)
    {
        int pages = Config.BooruSearchPagesMaximum;
        int posts = Config.BooruSearchPostsPerPageMaximum;
        if (source is not null && BooruEndpointPolicy.Resolve(source) is { } profile)
        {
            pages = Math.Min(pages, BooruEndpointPolicy.MaximumPage(profile));
            posts = Math.Min(posts, BooruEndpointPolicy.MaximumLimit(profile));
        }
        return new(Math.Clamp(Pages, Config.BooruSearchPagesMinimum, pages),
            Math.Clamp(PostsPerPage, Config.BooruSearchPostsPerPageMinimum, posts));
    }
}

internal readonly record struct BooruPreviewRetryLimits(int Retries, int BackoffSeconds)
{
    internal static BooruPreviewRetryLimits Default => new(Config.BooruPreviewRetriesDefault, Config.BooruPreviewBackoffSecondsDefault);

    internal BooruPreviewRetryLimits Clamped() => new(
        Math.Clamp(Retries, Config.BooruPreviewRetriesMinimum, Config.BooruPreviewRetriesMaximum),
        Math.Clamp(BackoffSeconds, Config.BooruPreviewBackoffSecondsMinimum, Config.BooruPreviewBackoffSecondsMaximum));

    internal TimeSpan Backoff(int earlierFailures) => TimeSpan.FromSeconds(Math.Min(Config.BooruPreviewBackoffSecondsMaximum,
        BackoffSeconds * (1 << Math.Min(earlierFailures, Config.BooruPreviewRetriesMaximum))));
}

/// <summary>Immutable snapshot of the search tab. Views render it; tests assert on it.</summary>
internal sealed record BooruSearchView(
    string ProviderId,
    string ProviderName,
    BooruInputMode Mode,
    string Input,
    BooruParsedInput Parsed,
    BooruSearchStatus Status,
    string? ExecutedQuery,
    string? ExecutedPostId,
    int Page,
    bool IsEnd,
    ImmutableArray<BooruResultRowView> Rows,
    DateTimeOffset? RetryAt,
    string? Code,
    BooruNotice? Notice,
    bool Restored = false,
    string InstanceId = BooruPostKey.DefaultInstance,
    bool NeedsLoad = false)
{
    internal BooruResultRevision ResultRevision { get; init; }
    internal BooruResultMediaEvidence? ResultMediaEvidence { get; init; }
    internal long ResultId { get; init; }
    internal BooruPagerLimits PagerLimits { get; init; } = BooruPagerLimits.Default;
    internal int? LastResultPage { get; init; }
    internal ImmutableArray<BooruPostId> HiddenPosts { get; init; } = [];
    internal int HiddenCount => HiddenPosts.Length;
    internal bool HasContentRules { get; init; }
    internal bool AIBooruGeneralOnly { get; init; }
    internal bool? AccountIndependent { get; init; }
    // Keep the stored input separate from the restriction captured with this search target.
    internal string? EffectiveExecutedQuery => ExecutedQuery is { Length: > 0 } query && ProviderId == AIBooruSource.Id && AIBooruGeneralOnly
        ? AIBooruSource.RestrictToGeneral(query) : ExecutedQuery;
    internal bool HasInputEdit { get; init; }
    internal BooruLoadFilter LoadFilter { get; init; }
    /// <summary>The portion of the current content-authorized page shown by the local filter.</summary>
    internal ImmutableArray<BooruResultRowView> VisibleRows => LoadFilter == BooruLoadFilter.All ? Rows
        : Rows.Where(row => row.MatchesLoadFilter(LoadFilter)).ToImmutableArray();
    internal BooruPostKey? ExecutedPostIdentity => ExecutedPostId is { } postId ? new(ProviderId, InstanceId, postId) : null;
    internal bool IsPostResult => ExecutedPostIdentity is not null;
    internal bool IsBusy => Status == BooruSearchStatus.Searching;
    internal bool RequiresAccount => Status == BooruSearchStatus.Failed && Code == "account_required";
    /// <summary>Whether the search has another page within its configured limit.</summary>
    internal bool HasNextPage => Status == BooruSearchStatus.Results && ExecutedQuery is not null && !IsPostResult
        && !IsEnd && Page < (LastResultPage ?? PagerLimits.Pages);
    /// <summary>Also offered after an offline, failed or cancelled page, so page N&gt;1 is never a dead end.</summary>
    internal bool HasPreviousPage => Status is BooruSearchStatus.Results or BooruSearchStatus.Empty
        or BooruSearchStatus.Offline or BooruSearchStatus.Failed or BooruSearchStatus.Idle
        && ExecutedQuery is not null && !IsPostResult && Page > 1;
    /// <summary>Explicit repeat of the shown request; an account requirement needs a separate user decision.</summary>
    internal bool CanRetry => Status is BooruSearchStatus.Offline or BooruSearchStatus.Failed or BooruSearchStatus.Idle
        && !RequiresAccount && (ExecutedQuery is not null || ExecutedPostId is not null);
    /// <summary>Whether paging stopped at the configured limit.</summary>
    internal bool PageLimitReached => Status == BooruSearchStatus.Results && ExecutedQuery is not null && !IsPostResult
        && !IsEnd && Page >= PagerLimits.Pages;
}

/// <summary>
/// Search and one-shot logic of the Booru workbench. Search requests are explicit actions.
/// Visible results may request their preview using the lifetime of the displayed page.
/// </summary>
internal sealed partial class BooruSearchModel : IDisposable
{
    internal BooruWorkspaceContent? PreviewContent => _content;

    internal const int MaximumPage = BooruHostHttp.MaximumSearchPage;
    internal const int PageSize = BooruHostHttp.MaximumSearchLimit;
    private static readonly TimeSpan DefaultPause = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    internal sealed record Binding(IBooruSearchPort Search, IBooruQueuePort Queue, IBooruPreviewPort Previews,
        SourceDescription? Source = null, BooruWorkspaceContent? Content = null, bool SupportsWatchers = true, bool IsAvailable = true,
        bool WatchersWithheld = false);

    private readonly IReadOnlyList<Binding> _bindings;
    private readonly Binding _defaultBinding;
    private readonly TimeProvider _clock;
    private readonly RequestLifetime _lifetime = new();
    private readonly BooruAsyncPermits _previewSlots = new(2);
    private RequestLifetime? _request;
    // Prevents a double click from issuing two lifecycle mutations while the row is rebuilt.
    private readonly HashSet<string> _originalActions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _originalActionVersions = new(StringComparer.Ordinal);
    private long _nextOriginalAction;
    private long _requestId;
    private long _localStateReadVersion;
    private BooruSearchView _view;
    private bool _disposed;

    internal BooruSearchModel(IBooruSearchPort search, IBooruQueuePort queue, IBooruPreviewPort previews, TimeProvider clock)
        : this([new Binding(search, queue, previews)], clock) { }

    internal BooruSearchModel(IReadOnlyList<Binding> bindings, TimeProvider clock)
    {
        _bindings = bindings;
        _defaultBinding = bindings[0];
        _clock = clock;
        _content = _defaultBinding.Content;
        _view = NewDefaultSourceView();
        if (_content is not null)
        {
            _content.Changed += OnContentChanged;
            _content.Changed += OnResultMediaRulesChanged;
        }
        foreach (Binding binding in _bindings)
        {
            binding.Queue.LocalStatesChanged += OnLocalStatesChanged;
            if (binding.Queue is BooruOriginalQueuePort port) port.ResultMediaEvidenceChanged += OnResultMediaEvidenceChanged;
        }
    }

    /// <summary>Raised after every state change, from whatever thread caused it.</summary>
    internal event Action? Changed;
    internal Func<BooruSearchMemoryScope, string, Task>? RememberSearch { get; set; }
    internal Func<bool>? SearchMemoryIsPrivate { get; set; }

    internal BooruSearchView View { get { lock (_gate) return _view; } }
    internal Func<BooruPagerLimits> ReadPagerLimits { get; set; } = () => BooruPagerLimits.Default;
    internal Func<BooruPreviewRetryLimits> ReadPreviewRetryLimits { get; set; } = () => BooruPreviewRetryLimits.Default;

    /// <summary>True while a provider pause is in force; the search is then refused locally, without a request.</summary>
    internal bool IsPaused => PauseEnd(View) is not null;

    internal DateTimeOffset? PauseEnd(BooruSearchView view) =>
        view.Status is BooruSearchStatus.RateLimited or BooruSearchStatus.Cooldown
        && view.RetryAt is { } until && _clock.GetUtcNow() < until ? until : null;

    internal bool CanSubmit
    {
        get
        {
            BooruSearchView view = View;
            return !_disposed && IsBound(view) && _content?.HasChoice != false && view.Parsed.IsValid && !view.IsBusy && PauseEnd(view) is null;
        }
    }

    internal bool CanCreateWatcher
    {
        get
        {
            BooruSearchView view = View;
            return !_disposed && SupportsWatchers(view) && !WatchersWithheld(view) && view.Mode == BooruInputMode.Tags && view.Parsed.Kind == BooruInputKind.Tags
                && !BooruMd5Lookup.IsMd5Query(view.Parsed.Canonical);
        }
    }

    internal bool SupportsWatchers(BooruSearchView view) => BindingFor(view)?.SupportsWatchers == true;

    /// <summary>The source's plugin withholds automatic watchers: the button stays, disabled with its reason.</summary>
    internal bool WatchersWithheld(BooruSearchView view) => BindingFor(view)?.WatchersWithheld == true;

    internal string? FollowTagQuery(string tag, BooruResultTarget target)
    {
        lock (_gate)
        {
            if (BindingFor(_view) is not { SupportsWatchers: true, WatchersWithheld: false } binding || _content?.HasChoice == false
                || VisibleResultRow(target) is not { } row || !row.Post.Tags.Any(candidate => candidate.Name == tag)) return null;
            return BooruSourceTagSearch.Plan([tag], _view.ProviderId, binding.Source?.BooruProfile).Query;
        }
    }

    // ---- input (never requests) ----------------------------------------------------------

    internal void SetMode(BooruInputMode mode)
    {
        lock (_gate)
        {
            if (_disposed || _view.Mode == mode) return;
            // The same text can name a different operation in the new mode.
            _view = _view with
            {
                Mode = mode, HasInputEdit = true, Parsed = ParseInput(mode, _view.Input, _view.ProviderId, BindingFor(_view)?.Source)
            };
        }
        RaiseChanged();
    }

    internal void SetInput(string? text)
    {
        lock (_gate)
        {
            string value = text ?? string.Empty;
            if (_disposed || _view.Input == value) return;
            _view = _view with
            {
                Input = value, HasInputEdit = true, Parsed = ParseInput(_view.Mode, value, _view.ProviderId, BindingFor(_view)?.Source)
            };
        }
        RaiseChanged();
    }

    internal void SetLoadFilter(BooruLoadFilter filter)
    {
        lock (_gate)
        {
            if (_disposed || _view.LoadFilter == filter) return;
            _view = _view with { LoadFilter = filter };
        }
        RaiseChanged();
    }

    /// <summary>A cooldown that has run out only re-enables the commands; it starts nothing.</summary>
    internal void Tick() => RaiseChanged();

    internal void DismissNotice()
    {
        lock (_gate)
        {
            if (_view.Notice is null) return;
            _view = _view with { Notice = null };
        }
        RaiseChanged();
    }

    internal void SetNotice(BooruNotice notice, BooruResultTarget? target = null)
    {
        lock (_gate)
        {
            if (_disposed || target is not null && VisibleResultRow(target) is null) return;
            _view = _view with { Notice = notice };
        }
        RaiseChanged();
    }

    // ---- search / one-shot ---------------------------------------------------------------

    /// <summary>The Search button and the Enter key: a tag search, or a one-shot post lookup.</summary>
    internal async Task SubmitAsync(bool remember = false)
    {
        BooruParsedInput parsed;
        BooruResultRevision revision;
        bool refused = false;
        lock (_gate)
        {
            if (_disposed || !IsBound(_view) || _content?.HasChoice == false || _view.IsBusy) return;
            parsed = _view.Parsed;
            revision = _view.ResultRevision;
            if (!parsed.IsValid)
            {
                // Invalid input is explained locally; empty input only stays idle. No request.
                if (parsed.Kind == BooruInputKind.Invalid)
                    _view = _view with { Status = BooruSearchStatus.InvalidInput, Rows = ImmutableArray<BooruResultRowView>.Empty };
                refused = true;
            }
            else if (PauseEnd(_view) is not null) refused = true;
        }
        if (refused) { RaiseChanged(); return; }
        EnsureSearchTab?.Invoke();
        if (parsed.Kind == BooruInputKind.Post) await RunPostAsync(parsed.PostId!, revision, submitted: true).ConfigureAwait(false);
        else await RunSearchAsync(parsed.Canonical!, 1, ReadPagerLimits(), revision, newSearch: true, remember: remember).ConfigureAwait(false);
    }

    /// <summary>Previous/next page of the search that is displayed (not of unsent edits in the field).</summary>
    internal Task GoToPageAsync(int page, BooruResultRevision? expected = null)
    {
        string query;
        BooruPagerLimits limits;
        BooruResultRevision revision;
        lock (_gate)
        {
            if (_disposed || expected is { } current && current != _view.ResultRevision || _content?.HasChoice == false
                || _view.ExecutedQuery is not { } executed || _view.IsPostResult || _view.IsBusy
                || page < 1 || page > (_view.LastResultPage ?? _view.PagerLimits.Pages) || page == _view.Page
                || PauseEnd(_view) is not null
                || (page > _view.Page && (_view.IsEnd || _view.Status != BooruSearchStatus.Results)))
                return Task.CompletedTask;
            query = executed;
            limits = _view.PagerLimits;
            revision = _view.ResultRevision;
        }
        return RunSearchAsync(query, page, limits, expected: revision);
    }

    /// <summary>Explicit "Search again" after an offline, failed or cancelled request: repeats exactly what was shown.</summary>
    internal Task RetryAsync(bool rememberSearch = true) => RepeatAsync(refresh: false, rememberSearch: rememberSearch);

    internal bool CanRefresh(BooruSearchView view) => !_disposed && IsBound(view) && _content?.HasChoice != false
        && !view.IsBusy && !view.RequiresAccount && PauseEnd(view) is null
        && (view.ExecutedQuery is not null || view.ExecutedPostId is not null);

    internal Task RefreshAsync(BooruResultRevision? expected = null) => RepeatAsync(refresh: true, rememberSearch: false, expected: expected);

    private Task RepeatAsync(bool refresh, bool rememberSearch, BooruResultRevision? expected = null)
    {
        string? query, postId;
        int page;
        BooruPagerLimits limits;
        BooruResultRevision revision;
        lock (_gate)
        {
            if (expected is { } current && current != _view.ResultRevision || !CanRefresh(_view) || !refresh && !_view.CanRetry)
                return Task.CompletedTask;
            (query, postId, page) = (_view.ExecutedQuery, _view.ExecutedPostId, _view.Page);
            limits = _view.PagerLimits;
            revision = _view.ResultRevision;
        }
        if (postId is not null) return RunPostAsync(postId, expected: revision, refreshPreviews: refresh);
        return query is null ? Task.CompletedTask : RunSearchAsync(query, page, limits,
            remember: rememberSearch && page == 1, expected: revision, refreshPreviews: refresh);
    }

    internal void Cancel()
    {
        lock (_gate)
        {
            if (!_view.IsBusy) return;
            ReplaceRequest(needsRequest: false);
            _view = _view with { Status = BooruSearchStatus.Idle };
        }
        RaiseChanged();
    }

    private async Task RunSearchAsync(string query, int page, BooruPagerLimits requestedLimits, BooruResultRevision expected,
        bool newSearch = false, bool remember = false, bool refreshPreviews = false)
    {
        (long id, RequestLifetime? lifetime, Binding? binding, BooruPagerLimits limits) =
            Begin(query, null, page, expected, requestedLimits, newSearch);
        using RequestLifetime? request = lifetime;
        if (request is null || binding is null) return;
        CancellationToken token = request.Token;
        remember = remember && SearchMemoryIsPrivate?.Invoke() != true;
        RaiseChanged();
        BooruCallResult<BooruResultPage> result;
        try
        {
            result = await binding.Search.SearchObservedAsync(query, page, limits.PostsPerPage, binding.Queue, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            result = BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed, "exception");
        }

        bool follow = false;
        bool completed = false;
        lock (_gate)
        {
            if (id != _requestId || _disposed) return;
            if (result.Status == BooruCallStatus.Ok && result.Value is { } value)
            {
                ImmutableArray<BooruResultRowView> rows = value.Posts
                    .Select(post => new BooruResultRowView(post,
                        Preview: post.PreviewUrl is null ? BooruPreviewState.None : BooruPreviewState.Loading))
                    .ToImmutableArray();
                _view = FilterView(_view with
                {
                    Status = value.Posts.IsEmpty ? BooruSearchStatus.Empty : BooruSearchStatus.Results,
                    Rows = rows, IsEnd = value.IsEnd || value.Posts.IsEmpty,
                    AccountIndependent = result.AccountIndependent,
                    // A jump to an empty page cannot establish how many preceding pages have results.
                    LastResultPage = value.Posts.IsEmpty ? null : value.IsEnd ? page
                        : _view.LastResultPage > page ? _view.LastResultPage : null,
                    Code = null, RetryAt = null
                });
                follow = !_view.Rows.IsEmpty;
                completed = true;
            }
            else _view = ApplyFailure(_view, result);
        }
        Task? saved = remember && completed && SearchMemoryIsPrivate?.Invoke() != true
            ? RememberSearch?.Invoke(new(binding.Search.ProviderId, binding.Search.InstanceId), query) : null;
        RaiseChanged();
        if (follow) StartFollowUps(id, request, refreshPreviews);
        if (saved is not null) await saved.ConfigureAwait(false);
    }

    private async Task RunPostAsync(string postId, BooruResultRevision expected, bool refreshPreviews = false, bool submitted = false)
    {
        (long id, RequestLifetime? lifetime, Binding? binding, BooruPagerLimits _) =
            Begin(null, postId, 1, expected, submittedPost: submitted);
        using RequestLifetime? request = lifetime;
        if (request is null || binding is null) return;
        CancellationToken token = request.Token;
        RaiseChanged();
        BooruCallResult<BooruPostView> result;
        try
        {
            result = await binding.Search.ReadObservedPostAsync(postId, binding.Queue, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            result = BooruCallResult<BooruPostView>.Of(BooruCallStatus.Failed, "exception");
        }

        bool follow = false;
        lock (_gate)
        {
            if (id != _requestId || _disposed) return;
            if (result.Status == BooruCallStatus.Ok && result.Value is { } post
                && post.Identity == _view.ExecutedPostIdentity)
            {
                BooruPostView? current = AllowedPost(post);
                follow = current is not null;
                _view = _view with
                {
                    Status = BooruSearchStatus.Results,
                    AccountIndependent = result.AccountIndependent,
                    IsEnd = true, Code = null, RetryAt = null, HiddenPosts = follow ? [] : [post.Post.Id],
                    Rows = current is not null ? ImmutableArray.Create(new BooruResultRowView(current,
                        Preview: post.PreviewUrl is null ? BooruPreviewState.None : BooruPreviewState.Loading)) : []
                };
            }
            else if (result.Status == BooruCallStatus.Ok)
                _view = _view with { Status = BooruSearchStatus.Failed, Code = "wrong_post" };
            else _view = ApplyFailure(_view, result);
        }
        RaiseChanged();
        if (follow) StartFollowUps(id, request, refreshPreviews);
    }

    private (long Id, RequestLifetime? Lifetime, Binding? Ports, BooruPagerLimits Limits) Begin(
        string? query, string? postId, int page, BooruResultRevision expected, BooruPagerLimits? limits = null,
        bool newSearch = false, bool submittedPost = false)
    {
        lock (_gate)
        {
            if (_disposed || _view.IsBusy || expected != _view.ResultRevision || _content?.HasChoice == false
                || BindingFor(_view) is not { } binding) return default;
            RequestLifetime request = ReplaceRequest(needsRequest: true)!;
            BooruPagerLimits pagerLimits = limits ?? BooruPagerLimits.Default;
            if (newSearch) pagerLimits = pagerLimits.ForSource(binding.Source);
            _view = _view with
            {
                // A submitted post link switches the field to the one-shot mode.
                Mode = submittedPost ? BooruInputMode.Post : _view.Mode,
                Status = BooruSearchStatus.Searching, ExecutedQuery = query, ExecutedPostId = postId, Page = page,
                Rows = ImmutableArray<BooruResultRowView>.Empty, Code = null, RetryAt = null, IsEnd = false, Notice = null,
                HiddenPosts = [],
                AIBooruGeneralOnly = query is not null && IsAIBooruGeneralOnly(_view),
                LastResultPage = newSearch || postId != null ? null : _view.LastResultPage,
                Restored = false, NeedsLoad = false, PagerLimits = pagerLimits, ResultId = _requestId
            };
            return (_requestId, request.Acquire(), binding, pagerLimits);
        }
    }

    private BooruSearchView ApplyFailure<T>(BooruSearchView view, BooruCallResult<T> result)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        BooruSearchStatus status = result.Status switch
        {
            BooruCallStatus.Offline => BooruSearchStatus.Offline,
            BooruCallStatus.RateLimited => BooruSearchStatus.RateLimited,
            BooruCallStatus.Cooldown => BooruSearchStatus.Cooldown,
            BooruCallStatus.Denied => BooruSearchStatus.Denied,
            BooruCallStatus.NotFound => BooruSearchStatus.NotFound,
            BooruCallStatus.InvalidInput => BooruSearchStatus.InvalidInput,
            BooruCallStatus.Unavailable => BooruSearchStatus.Unavailable,
            _ => BooruSearchStatus.Failed
        };
        DateTimeOffset? retryAt = status is BooruSearchStatus.RateLimited or BooruSearchStatus.Cooldown
            ? (result.RetryAt is { } at && at > now ? at : now + DefaultPause) : null;
        return view with { Status = status, Code = result.Code, RetryAt = retryAt, Rows = ImmutableArray<BooruResultRowView>.Empty };
    }

    // ---- previews and local state (follow-ups of a displayed page only) ------------------------

    internal bool RequestVisiblePreview(BooruResultRevision revision, BooruPostKey post)
    {
        RequestLifetime request;
        IBooruPreviewPort previews;
        BooruPostView current;
        lock (_gate)
        {
            if (_disposed || _request is null || _view.ResultRevision != revision || BindingFor(_view) is not { } binding) return false;
            int index = _view.Rows.IndexWhere(row => row.Post.Identity == post);
            if (index < 0) return false;
            BooruResultRowView row = _view.Rows[index];
            if (row.Preview is not (BooruPreviewState.Pending or BooruPreviewState.Unavailable)
                || row.Preview == BooruPreviewState.Unavailable && row.PreviewRetryAt is null
                || row.PreviewRetryAt > _clock.GetUtcNow()
                || row.PreviewFailures > ReadPreviewRetryLimits().Clamped().Retries
                || !row.MatchesLoadFilter(_view.LoadFilter) || row.Post.PreviewUrl is null
                || PreviewTreatment(row.Post) == BooruPreviewTreatment.Hide) return false;
            current = row.Post;
            previews = binding.Previews;
            request = _request.Acquire();
            SetRow(index, row with { Preview = BooruPreviewState.Loading });
        }
        RaiseChanged();
        OpenActions.Start(() => Task.Run(async () =>
        {
            using (request)
                await LoadPreviewAsync(revision.Generation, previews, current, request.Token).ConfigureAwait(false);
        }), "booru.preview.visible");
        return true;
    }

    internal void ReportPreviewDecodeFailure(BooruResultRevision revision, BooruPostKey post, byte[] bytes)
    {
        lock (_gate)
        {
            if (_disposed || _view.ResultRevision != revision) return;
            int index = _view.Rows.IndexWhere(row => row.Post.Identity == post);
            if (index < 0 || !ReferenceEquals(_view.Rows[index].PreviewBytes, bytes)) return;
            BooruResultRowView row = _view.Rows[index];
            if (BindingFor(_view)?.Previews is BooruHostPreviewPort host) host.ForgetPreview(row.Post, bytes);
            row.StoredPreview.Forget();
            SetRow(index, row with { Preview = BooruPreviewState.Unavailable, PreviewBytes = null,
                PreviewRetryAt = null, StoredPreview = default, FromSavedPreview = false });
        }
        RaiseChanged();
    }

    private void StartFollowUps(long id, RequestLifetime request, bool refreshPreviews)
    {
        ImmutableArray<BooruResultRowView> rows;
        Binding binding;
        lock (_gate)
        {
            if (id != _requestId || BindingFor(_view) is not { } current) return;
            binding = current;
            rows = _view.Rows;
            request.Acquire();
        }
        OpenActions.Start(() => RefreshLocalStatesAsync(id), "booru.search.local-states");
        _ = Task.Run(async () =>
        {
            using (request)
            {
                CancellationToken token = request.Token;
                BooruPreviewRefresh? refresh = refreshPreviews ? new() : null;
                await Task.WhenAll(rows.Where(row => row.Preview == BooruPreviewState.Loading)
                    .Select(row => LoadPreviewAsync(id, binding.Previews, row.Post, token, refresh))).ConfigureAwait(false);
            }
        });
    }

    private async Task LoadPreviewAsync(long id, IBooruPreviewPort previews, BooruPostView post, CancellationToken token,
        BooruPreviewRefresh? refresh = null)
    {
        bool entered = false;
        BooruPreviewResult result = default;
        try
        {
            await _previewSlots.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            token.ThrowIfCancellationRequested();
            if (IsMediaAllowed(post))
            {
                if (previews is BooruHostPreviewPort host)
                    result = await host.LoadPreviewResultAsync(post, refresh, token).ConfigureAwait(false);
                else
                {
                    byte[]? body = await previews.LoadPreviewAsync(post, token).ConfigureAwait(false);
                    result = new(body, body?.Length switch
                    {
                        > BooruPreviewHttp.MaximumPreviewBytes => BooruPreviewFailure.ByteLimit,
                        > 0 => BooruPreviewFailure.None,
                        _ => BooruPreviewFailure.Transient
                    });
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (OperationCanceledException) { result = default; }
        catch (Exception exception) when (exception is not OutOfMemoryException) { result = new(null, BooruPreviewFailure.Transient); }
        finally { if (entered) _previewSlots.Release(); }
        CompletePreview(id, post, result);
    }

    private void CompletePreview(long id, BooruPostView post, BooruPreviewResult result)
    {
        lock (_gate)
        {
            if (id != _requestId || _disposed) return;
            int index = _view.Rows.IndexWhere(row => row.Post.Identity == post.Identity);
            if (index < 0 || _view.Rows[index] is not { Preview: BooruPreviewState.Loading } row) return;
            if (row.Post.PreviewUrl != post.PreviewUrl || !IsMediaAllowed(row.Post)) result = default;
            byte[]? bytes = result.Bytes is { Length: > 0 and <= BooruPreviewHttp.MaximumPreviewBytes } ? result.Bytes : null;
            int failures = row.PreviewFailures;
            DateTimeOffset? retryAt = result.RetryAt;
            if (result.Failure == BooruPreviewFailure.Transient)
            {
                retryAt = _clock.GetUtcNow() + ReadPreviewRetryLimits().Clamped().Backoff(failures);
                failures++;
            }
            else if (bytes is not null) failures = 0;
            SetRow(index, row with
            {
                Preview = result.Failure switch
                {
                    BooruPreviewFailure.ByteLimit => BooruPreviewState.ByteLimit,
                    BooruPreviewFailure.Permanent or BooruPreviewFailure.Transient => BooruPreviewState.Unavailable,
                    _ => bytes != null ? BooruPreviewState.Ready : BooruPreviewState.Pending
                },
                PreviewBytes = bytes, StoredPreview = default, FromSavedPreview = false,
                PreviewFailures = failures, PreviewRetryAt = retryAt
            });
        }
        RaiseChanged();
    }

    private void OnLocalStatesChanged()
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            BooruSearchView filtered = RedactObservedRows(_view);
            changed = !ReferenceEquals(_view, filtered)
                || _view.ResultMediaEvidence is not null && !ResultMediaEvidenceCurrent(_view);
            _view = filtered;
        }
        if (changed) RaiseChanged();
        OpenActions.Start(() => RefreshLocalStatesAsync(), "booru.search.local-states");
    }

    private void OnResultMediaRulesChanged() => OnResultMediaEvidenceChanged(null);

    private void OnResultMediaEvidenceChanged(BooruOriginalQueuePort? changedPort)
    {
        long generation;
        lock (_gate)
        {
            if (_disposed || _view.Rows.IsEmpty || BindingFor(_view)?.Queue is not BooruOriginalQueuePort port
                || changedPort is not null && !ReferenceEquals(port, changedPort)) return;
            generation = _requestId;
        }
        RaiseChanged();
        OpenActions.Start(() => RefreshLocalStatesAsync(generation), "booru.search.result-media");
    }

    internal bool ResultMediaEvidenceCurrent(BooruSearchView view) =>
        view.ResultMediaEvidence is { } evidence && evidence.Result == view.ResultRevision
        && ReferenceEquals(evidence.Rules, _content?.Snapshot.Filter)
        && evidence.Port.IsResultMediaCurrent(evidence.Revision);

    // Null delegates presentation to a host without the production queue.
    internal BooruResultMediaStatus? PublishedResultMedia(BooruResultTarget target, BooruResultRowView row)
    {
        lock (_gate)
        {
            if (_disposed || _view.ResultRevision != target.Revision || !ReferenceEquals(row.Post, target.Post))
                return BooruResultMediaStatus.Unavailable;
            if (BindingFor(target.Post.SourceId, target.Post.Identity.InstanceId) is not { } binding)
                return BooruResultMediaStatus.Unavailable;
            if (binding.Queue is not BooruOriginalQueuePort port) return null;
            if (_view.ResultMediaEvidence is not { } evidence || !ReferenceEquals(evidence.Port, port)
                || !ResultMediaEvidenceCurrent(_view))
                return BooruResultMediaStatus.Unavailable;
            return evidence.Posts.GetValueOrDefault(row.Post, BooruResultMediaStatus.NotSaved);
        }
    }

    internal async Task RefreshLocalStatesAsync(long? generation = null)
    {
        long id, version;
        RequestLifetime request;
        BooruPostView[] posts;
        IBooruQueuePort queue;
        BooruResultMediaEvidence? evidence;
        Dictionary<BooruPostView, BooruResultMediaStatus>? media;
        lock (_gate)
        {
            if (_disposed || _request is null || _view.Rows.IsEmpty || (generation.HasValue && generation != _requestId)
                || BindingFor(_view) is not { } binding) return;
            id = _requestId;
            queue = binding.Queue;
            if (queue is BooruOriginalQueuePort port)
            {
                media = new(ReferenceEqualityComparer.Instance);
                evidence = new(_view.ResultRevision, port, _content?.Snapshot.Filter, port.ResultMediaRevision, media);
            }
            else
            {
                media = null;
                evidence = null;
            }
            posts = _view.Rows.Select(row => row.Post).ToArray();
            version = ++_localStateReadVersion;
            request = _request.Acquire();
        }
        using RequestLifetime read = request;
        CancellationToken token = read.Token;
        IReadOnlyDictionary<string, BooruResultLocalState>? states;
        try
        {
            states = evidence is null
                ? await queue.GetResultLocalStatesAsync(posts, token).ConfigureAwait(false)
                : await evidence.Port.ReadResultLocalStatesAsync(posts, token, media, evidence.Rules).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception exception) when (exception is not OutOfMemoryException) { states = null; }
        bool changed = false;
        lock (_gate)
        {
            if (id != _requestId || _disposed || version != _localStateReadVersion) return;
            if (states is null) evidence = null;
            changed = _view.ResultMediaEvidence?.Revision != evidence?.Revision
                || _view.ResultMediaEvidence?.Result != evidence?.Result
                || !ReferenceEquals(_view.ResultMediaEvidence?.Rules, evidence?.Rules);
            ImmutableArray<BooruResultRowView>.Builder rows = _view.Rows.ToBuilder();
            for (int index = 0; index < rows.Count; index++)
            {
                BooruResultRowView row = rows[index];
                if (row.Load == BooruRowLoad.Handing) continue;
                BooruResultLocalState local = states?.GetValueOrDefault(row.Post.PostId) ?? default;
                BooruLocalState state = local.State;
                (BooruRowLoad load, string? code) = state switch
                {
                    BooruLocalState.Loaded => (BooruRowLoad.AlreadyLoaded, null),
                    BooruLocalState.Queued => (row.Load == BooruRowLoad.Queued ? row.Load : BooruRowLoad.AlreadyQueued, null),
                    BooruLocalState.DownloadFailed => (BooruRowLoad.DownloadFailed, null),
                    BooruLocalState.ContentBlocked => (BooruRowLoad.Failed, BooruCodes.ContentBlocked),
                    BooruLocalState.LinkFailed => (BooruRowLoad.LinkFailed, null),
                    BooruLocalState.Interrupted => (BooruRowLoad.Interrupted, null),
                    BooruLocalState.RefusalPending => (BooruRowLoad.RefusalPending, null),
                    BooruLocalState.Cancelled => (BooruRowLoad.Failed, BooruCodes.Cancelled),
                    BooruLocalState.NotAdmitted => (BooruRowLoad.Failed, BooruCodes.NotAdmitted),
                    BooruLocalState.RetryableOriginal when row.Load is not (BooruRowLoad.Offline or BooruRowLoad.Failed)
                        => (BooruRowLoad.Idle, null),
                    BooruLocalState.Unavailable => (UnavailableLoad(row.Post), row.LoadCode),
                    // A missing projection invalidates a previous read. Explicit action feedback has its own lifetime.
                    BooruLocalState.Unknown when row.LocalState != BooruLocalState.Unknown => (BooruRowLoad.Idle, null),
                    BooruLocalState.NotLoaded when row.Load is BooruRowLoad.AlreadyLoaded or BooruRowLoad.AlreadyQueued
                        => (BooruRowLoad.Idle, null),
                    _ => (row.Load, row.LoadCode)
                };
                BooruResultMediaStatus saved = evidence?.Posts.GetValueOrDefault(row.Post) ?? default;
                if (load == row.Load && code == row.LoadCode && local == row.Local && saved == row.Media) continue;
                rows[index] = row with { Load = load, LoadCode = code, Local = local, Media = saved };
                changed = true;
            }
            if (changed)
                _view = _view with { Rows = rows.ToImmutable(), ResultMediaEvidence = evidence };
        }
        if (changed) RaiseChanged();
    }

    // ---- load original (the explicit action) ---------------------------------------------------

    internal BooruResultRowView? ResultRow(BooruResultTarget target)
    {
        lock (_gate) return VisibleResultRow(target);
    }

    // Called under _gate. Completion of original operations continues to use the unfiltered page.
    private BooruResultRowView? VisibleResultRow(BooruResultTarget target)
    {
        int index = OriginalRowIndex(target.Post.PostId, target);
        if (index < 0) return null;
        BooruResultRowView row = _view.Rows[index];
        return row.MatchesLoadFilter(_view.LoadFilter) && IsMediaAllowed(row.Post) ? row : null;
    }

    // Call under _gate so an action cannot be admitted against a different revision.
    private int OriginalRowIndex(string postId, BooruResultTarget? target)
    {
        if (_disposed || (target != null && target.Revision != _view.ResultRevision)) return -1;
        return _view.Rows.IndexWhere(row => row.Post.PostId == postId && (target == null || ReferenceEquals(row.Post, target.Post)));
    }

    // Gallery and viewer callers carry the source and instance even when they have no result target.
    internal Task LoadOriginalAsync(string postId, BooruPostKey expected) =>
        OriginalTarget(postId, expected) is { } target ? LoadOriginalAsync(postId, target) : Task.CompletedTask;

    internal Task CancelOriginalAsync(string postId, BooruPostKey expected) =>
        OriginalTarget(postId, expected) is { } target ? CancelOriginalAsync(postId, target) : Task.CompletedTask;

    internal Task RetryOriginalAsync(string postId, BooruPostKey expected) =>
        OriginalTarget(postId, expected) is { } target ? RetryOriginalAsync(postId, target) : Task.CompletedTask;

    private BooruResultTarget? OriginalTarget(string postId, BooruPostKey expected)
    {
        lock (_gate)
        {
            int index = OriginalRowIndex(postId, null);
            return index >= 0 && _view.Rows[index].Post.Identity == expected ? BooruResultTarget.From(_view, _view.Rows[index]) : null;
        }
    }

    /// <summary>
    /// Hands one post's original to the queue port. A post without a usable original never reaches
    /// the port; a row that is already handing over, queued or loaded is not queued a second time.
    /// </summary>
    internal async Task LoadOriginalAsync(string postId, BooruResultTarget? target = null)
    {
        BooruPostView post;
        BooruLoadOrigin origin;
        string? query = null;
        long actionVersion = 0;
        RequestLifetime? lifetime = null;
        bool blocked = false;
        IBooruQueuePort queue;
        lock (_gate)
        {
            if (_disposed || BindingFor(_view) is not { } binding) return;
            int index = OriginalRowIndex(postId, target);
            if (index < 0) return;
            queue = binding.Queue;
            BooruResultRowView row = _view.Rows[index];
            if (!row.MatchesLoadFilter(_view.LoadFilter) || !IsMediaAllowed(row.Post)
                || target != null && (!row.CanLoad || row.CanRetry)) return;
            target ??= BooruResultTarget.From(_view, row);
            post = row.Post;
            origin = target.Origin;
            query = target.Query;
            if (row.Post.OriginalAccess != BooruOriginalAccess.Available)
            {
                SetRow(index, row with { Load = UnavailableLoad(row.Post) });
                blocked = true;
            }
            else if (!row.CanLoad) return;
            else
            {
                actionVersion = BeginOriginalAction(postId);
                lifetime = _lifetime.Acquire();
                SetRow(index, row with { Load = BooruRowLoad.Handing, LoadCode = null });
            }
        }
        using RequestLifetime? operation = lifetime;
        RaiseChanged();
        if (blocked) return;
        BooruLoadResult result;
        try
        {
            result = IsMediaAllowed(post)
                ? await queue.LoadOriginalAsync(post, origin, query, operation!.Token).ConfigureAwait(false)
                : new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.ContentBlocked);
        }
        catch (OperationCanceledException) { result = new BooruLoadResult(BooruLoadStatus.Failed, "canceled"); }
        catch (Exception exception) when (exception is not OutOfMemoryException) { result = new BooruLoadResult(BooruLoadStatus.Failed, "exception"); }
        CompleteOriginalAction(target, actionVersion, MapLoad(result), result.Code);
    }

    /// <summary>Durably cancels one queued or in-flight original through the queue port.</summary>
    internal async Task CancelOriginalAsync(string postId, BooruResultTarget? target = null)
    {
        RequestLifetime lifetime;
        long actionVersion;
        IBooruQueuePort queue;
        lock (_gate)
        {
            if (_disposed || BindingFor(_view) is not { } binding) return;
            int index = OriginalRowIndex(postId, target);
            if (index < 0) return;
            queue = binding.Queue;
            BooruResultRowView row = _view.Rows[index];
            if (!row.MatchesLoadFilter(_view.LoadFilter) || !IsMediaAllowed(row.Post)
                || !row.CanCancel || !_originalActions.Add(postId)) return;
            target ??= BooruResultTarget.From(_view, row);
            actionVersion = BeginOriginalAction(postId);
            SetRow(index, row with { Load = BooruRowLoad.Handing, LoadCode = null });
            lifetime = _lifetime.Acquire();
        }
        using RequestLifetime operation = lifetime;
        RaiseChanged();
        bool cancelled;
        string code;
        try
        {
            cancelled = await queue.CancelOriginalAsync(postId, operation.Token).ConfigureAwait(false);
            code = cancelled ? BooruCodes.Cancelled : BooruCodes.CancelNotPending;
        }
        catch (OperationCanceledException) { cancelled = false; code = BooruCodes.Canceled; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            cancelled = false;
            code = BooruCodes.CancelFailed;
        }
        CompleteOriginalAction(target, actionVersion, BooruRowLoad.Failed, code);
    }

    /// <summary>Saves an outstanding refusal or retries an original after a failed or cancelled request.</summary>
    internal async Task RetryOriginalAsync(string postId, BooruResultTarget? target = null)
    {
        BooruPostView post;
        RequestLifetime lifetime;
        long actionVersion;
        bool saveRefusal;
        IBooruQueuePort queue;
        lock (_gate)
        {
            if (_disposed || BindingFor(_view) is not { } binding) return;
            int index = OriginalRowIndex(postId, target);
            if (index < 0) return;
            queue = binding.Queue;
            BooruResultRowView row = _view.Rows[index];
            if (!row.MatchesLoadFilter(_view.LoadFilter) || !IsMediaAllowed(row.Post)
                || !row.CanRetry || !_originalActions.Add(postId)) return;
            target ??= BooruResultTarget.From(_view, row);
            actionVersion = BeginOriginalAction(postId);
            post = row.Post;
            saveRefusal = row.Load == BooruRowLoad.RefusalPending;
            SetRow(index, row with { Load = BooruRowLoad.Handing, LoadCode = null });
            lifetime = _lifetime.Acquire();
        }
        using RequestLifetime operation = lifetime;
        RaiseChanged();
        BooruLoadResult result;
        try
        {
            result = IsMediaAllowed(post)
                ? await (saveRefusal ? queue.SaveOriginalRefusalAsync(post.PostId, operation.Token)
                    : queue.RetryOriginalAsync(post, target.Origin, target.Query, operation.Token)).ConfigureAwait(false)
                : new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.ContentBlocked);
        }
        catch (OperationCanceledException) { result = new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.Canceled); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        { result = new BooruLoadResult(BooruLoadStatus.Failed, "exception"); }
        CompleteOriginalAction(target, actionVersion, MapLoad(result), result.Code);
    }

    private void CompleteOriginalAction(BooruResultTarget target, long version, BooruRowLoad load, string? code)
    {
        string postId = target.Post.PostId;
        lock (_gate)
        {
            int index = OriginalRowIndex(postId, target);
            // A newer revision or a concurrent cancel/retry owns the row now.
            if (index < 0 || !IsCurrentOriginalAction(postId, version)) return;
            _originalActions.Remove(postId);
            // Reads started during the action may predate its result.
            _localStateReadVersion++;
            SetRow(index, _view.Rows[index] with { Load = load, LoadCode = code, Local = default });
        }
        RaiseChanged();
        OpenActions.Start(() => RefreshLocalStatesAsync(target.Revision.Generation), "booru.search.local-states");
    }

    private long BeginOriginalAction(string postId)
    {
        long version = ++_nextOriginalAction;
        _originalActionVersions[postId] = version;
        return version;
    }

    private bool IsCurrentOriginalAction(string postId, long version) =>
        _originalActionVersions.TryGetValue(postId, out long current) && current == version;

    private static BooruRowLoad UnavailableLoad(BooruPostView post) =>
        post.OriginalAccess == BooruOriginalAccess.NotOffered ? BooruRowLoad.NoOriginal : BooruRowLoad.Restricted;

    private static BooruRowLoad MapLoad(BooruLoadResult result) => result.Status switch
    {
        BooruLoadStatus.Queued => BooruRowLoad.Queued,
        BooruLoadStatus.AlreadyQueued => BooruRowLoad.AlreadyQueued,
        BooruLoadStatus.AlreadyLoaded => BooruRowLoad.AlreadyLoaded,
        BooruLoadStatus.NoOriginal => BooruRowLoad.NoOriginal,
        BooruLoadStatus.Restricted => BooruRowLoad.Restricted,
        BooruLoadStatus.Offline => BooruRowLoad.Offline,
        BooruLoadStatus.RefusalPending => BooruRowLoad.RefusalPending,
        _ => BooruRowLoad.Failed
    };

    private void SetRow(int index, BooruResultRowView row) =>
        _view = _view with { Rows = _view.Rows.SetItem(index, row) };

    private void RaiseChanged() => Changed?.Invoke();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReplaceRequest(needsRequest: false);
        }
        if (_content is not null)
        {
            _content.Changed -= OnContentChanged;
            _content.Changed -= OnResultMediaRulesChanged;
        }
        foreach (Binding binding in _bindings)
        {
            binding.Queue.LocalStatesChanged -= OnLocalStatesChanged;
            if (binding.Queue is BooruOriginalQueuePort port) port.ResultMediaEvidenceChanged -= OnResultMediaEvidenceChanged;
        }
        Task retirement = _lifetime.RetireAsync();
        OpenActions.Start(() => retirement, "booru.search.retire");
        Changed = null;
    }

}

internal static class ImmutableArrayExtensions
{
    internal static int IndexWhere<T>(this ImmutableArray<T> array, Func<T, bool> predicate)
    {
        for (int index = 0; index < array.Length; index++)
            if (predicate(array[index])) return index;
        return -1;
    }
}
