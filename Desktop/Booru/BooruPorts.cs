using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

// Ports of the Danbooru UI. The view models depend only on these small interfaces; production
// adapters call the host/queue/scheduler, tests and the smoke supply fakes. A port is the ONLY
// way the UI can cause a provider request, a queue entry or a watcher change: none of the
// models owns a timer that polls, and none retries on its own.

internal enum BooruCallStatus
{
    Ok,
    /// <summary>The provider could not be reached (no network).</summary>
    Offline,
    /// <summary>HTTP 429 / provider throttling; <see cref="BooruCallResult{T}.RetryAt"/> is the earliest retry.</summary>
    RateLimited,
    /// <summary>Another provider pause (host cooldown, 502/503 deferral).</summary>
    Cooldown,
    /// <summary>401/403: the public request was denied.</summary>
    Denied,
    NotFound,
    /// <summary>The host refused the query or id before any request.</summary>
    InvalidInput,
    /// <summary>The provider is not available in this profile (plugin not enabled, no worker).</summary>
    Unavailable,
    Failed
}

/// <summary>Outcome of one provider call. Never carries raw provider or exception text.</summary>
internal sealed record BooruCallResult<T>(BooruCallStatus Status, T? Value = default,
    DateTimeOffset? RetryAt = null, string? Code = null, int? HttpStatus = null)
{
    /// <summary>The identity from a validated provider absence, distinct from a failed lookup.</summary>
    internal (BooruPostId Post, long ObservationStamp)? ConfirmedMissingPost { get; init; }
    internal bool? AccountIndependent { get; init; }

    internal static BooruCallResult<T> Ok(T value) => new(BooruCallStatus.Ok, value);
    internal static BooruCallResult<T> Of(BooruCallStatus status, string? code = null,
        DateTimeOffset? retryAt = null, int? httpStatus = null) => new(status, default, retryAt, code, httpStatus);
}

/// <summary>One bounded provider result page: at most 20 posts, newest first as the provider orders them.</summary>
internal sealed record BooruResultPage(string Query, int Page, ImmutableArray<BooruPostView> Posts, bool IsEnd);

internal interface IBooruSearchPort
{
    string ProviderId { get; }
    string ProviderName { get; }
    string InstanceId => BooruPostKey.DefaultInstance;

    /// <summary>One bounded search page for an already canonical query. Page is 1-based and bounded by the configured search limit.</summary>
    Task<BooruCallResult<BooruResultPage>> SearchAsync(string canonicalQuery, int page, int limit, CancellationToken cancellationToken);

    async Task<BooruCallResult<BooruResultPage>> SearchObservedAsync(string canonicalQuery, int page, int limit,
        IBooruQueuePort queue, CancellationToken cancellationToken)
    {
        using var receipt = queue.BeginContentRequest();
        var result = await SearchAsync(canonicalQuery, page, limit, cancellationToken).ConfigureAwait(false);
        if (result.Status != BooruCallStatus.Ok || result.Value is not { } value) return result;
        if (value.Page != page || !string.Equals(value.Query, canonicalQuery, StringComparison.Ordinal)
            || value.Posts.Length > limit || value.Posts.Any(post => post.SourceId != ProviderId
                || post.Identity.InstanceId != InstanceId || !post.Identity.IsValid))
            return BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed, "page_binding");

        using var pageEvidence = queue.HoldObservedPage(value.Posts);
        BooruCallResult<BooruResultPage>? failure = null;
        foreach (var post in value.Posts)
        {
            // Evidence from a validated response survives closing the tab. The queue port still checks source availability.
            string? error = await queue.ObservePostAsync(post, CancellationToken.None).ConfigureAwait(false);
            if (error is not null) failure ??= ObservationFailure<BooruResultPage>(error);
        }
        return failure ?? result;
    }

    /// <summary>One post read for the one-shot flow.</summary>
    Task<BooruCallResult<BooruPostView>> ReadPostAsync(string postId, CancellationToken cancellationToken);

    async Task<BooruCallResult<BooruPostView>> ReadObservedPostAsync(string postId, IBooruQueuePort queue,
        CancellationToken cancellationToken)
    {
        BooruPostKey identity = new(ProviderId, InstanceId, postId);
        if (!identity.IsValid) return await ReadPostAsync(postId, cancellationToken).ConfigureAwait(false);
        using var receipt = queue.BeginContentRequest(postId);
        var result = await ReadPostAsync(postId, cancellationToken).ConfigureAwait(false);
        string? error = null;
        if (result.Status == BooruCallStatus.Ok && result.Value is { } post
            && post.Identity == identity)
        {
            // Like a search page, an accepted single-post response can revoke the old claim
            // while its catalog write is still waiting for admission or publication.
            using var evidence = queue.HoldObservedPage([post]);
            error = await queue.ObservePostAsync(post, CancellationToken.None).ConfigureAwait(false);
        }
        else if (result.Status == BooruCallStatus.NotFound && result.ConfirmedMissingPost is { } missing
            && missing.Post == new BooruPostId(ProviderId, postId))
            error = await queue.ObserveOriginalWithdrawalAsync(identity, missing.ObservationStamp,
                CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return error is null ? result : ObservationFailure<BooruPostView>(error);
    }

    private static BooruCallResult<T> ObservationFailure<T>(string error) =>
        BooruCallResult<T>.Of(error == BooruCodes.SourceUnavailable
            ? BooruCallStatus.Unavailable : BooruCallStatus.Failed, error);
}

internal enum BooruLoadStatus { Queued, AlreadyQueued, AlreadyLoaded, NoOriginal, Restricted, Offline, Failed, RefusalPending }

internal sealed record BooruLoadResult(BooruLoadStatus Status, string? Code = null)
{
    internal static BooruLoadResult ForUnavailableOriginal(BooruPostView post) =>
        new(post.OriginalAccess == BooruOriginalAccess.NotOffered ? BooruLoadStatus.NoOriginal : BooruLoadStatus.Restricted);
}

/// <summary>
/// Hand-over to the existing download queue (never a second queue). The port must keep the
/// original variant strict, deduplicate by provider post identity and persist provenance.
/// </summary>
internal interface IBooruQueuePort
{
    IDisposable? BeginContentRequest(string? postId = null) => null;
    IDisposable? HoldObservedPage(IReadOnlyList<BooruPostView> posts) => null;

    Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, CancellationToken cancellationToken);

    /// <summary>
    /// The same hand-over for a search result, with the canonical query that found the post kept as the finding's
    /// provenance. Ports that store no query ignore it; a one-shot post link passes none.
    /// </summary>
    Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, string? query,
        CancellationToken cancellationToken) => LoadOriginalAsync(post, origin, cancellationToken);

    /// <summary>Records original withdrawal and content evidence. Returns an error code if persistence fails.</summary>
    Task<string?> ObservePostAsync(BooruPostView post, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    /// <summary>Checks an open result against content metadata already observed in this session.</summary>
    BooruPostView? ResolveContent(BooruPostView post) => post;

    /// <summary>Checks rows from one saved tab against the current local catalog before display.</summary>
    Func<BooruPostView, BooruPostView?> ResolveSavedContent() => ResolveContent;

    /// <summary>Persists an original withdrawal for a bound post. Returns an error code if persistence fails.</summary>
    Task<string?> ObserveOriginalWithdrawalAsync(BooruPostKey identity, long observationStamp, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    /// <summary>Durably cancels a queued or in-flight original request without cancelling unrelated queue work.</summary>
    Task<bool> CancelOriginalAsync(string postId, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>Explicitly re-admits the stored original claim after a cancellation or failed admission.</summary>
    Task<BooruLoadResult> RetryOriginalAsync(string postId, CancellationToken cancellationToken) =>
        Task.FromResult(new BooruLoadResult(BooruLoadStatus.Failed, "retry_unavailable"));

    /// <summary>
    /// Explicitly retries one search/one-shot row. Ports backed by a local catalog fall back to initial admission
    /// when the first attempt failed before creating a stored catalog record.
    /// </summary>
    Task<BooruLoadResult> RetryOriginalAsync(BooruPostView post, BooruLoadOrigin origin, string? query,
        CancellationToken cancellationToken) => RetryOriginalAsync(post.PostId, cancellationToken);

    /// <summary>Persists an outstanding refusal without admitting a download.</summary>
    Task<BooruLoadResult> SaveOriginalRefusalAsync(string postId, CancellationToken cancellationToken) =>
        Task.FromResult(new BooruLoadResult(BooruLoadStatus.RefusalPending));

    /// <summary>Runtime original outcomes for watcher findings already authorized by the catalog.</summary>
    IReadOnlyDictionary<string, BooruOriginalDownloadOutcome> GetFindingOutcomes(IEnumerable<string> postIds) =>
        new Dictionary<string, BooruOriginalDownloadOutcome>();

    /// <summary>Local queue/library state by provider post id; unknown ids may be omitted.</summary>
    Task<IReadOnlyDictionary<string, BooruLocalState>> GetLocalStatesAsync(
        IReadOnlyList<string> postIds, CancellationToken cancellationToken);

    /// <summary>Local states and any verified saved lengths for a displayed result page.</summary>
    async Task<IReadOnlyDictionary<string, BooruResultLocalState>> GetResultLocalStatesAsync(
        IReadOnlyList<BooruPostView> posts, CancellationToken cancellationToken)
    {
        var states = await GetLocalStatesAsync(posts.Select(post => post.PostId).ToArray(), cancellationToken).ConfigureAwait(false);
        return states.ToDictionary(pair => pair.Key, pair => new BooruResultLocalState(pair.Value), StringComparer.Ordinal);
    }

    /// <summary>Raised when queued work finishes or local states change; may come from any thread.</summary>
    event Action? LocalStatesChanged;
}

/// <summary>
/// Preview bytes through the safe media path. The search model owns requests and the view reports visibility.
/// </summary>
internal interface IBooruPreviewPort
{
    Task<byte[]?> LoadPreviewAsync(BooruPostView post, CancellationToken cancellationToken);
}

internal enum BooruWatcherCommandStatus
{
    Done,
    /// <summary>The domain refused the transition; <see cref="BooruWatcherCommandResult.Code"/> is its rejection code.</summary>
    Rejected,
    RateLimited,
    Cooldown,
    Offline,
    Failed
}

internal sealed record BooruWatcherCommandResult(BooruWatcherCommandStatus Status, string? Code = null,
    int NewPosts = 0, int Queued = 0, DateTimeOffset? RetryAt = null)
{
    /// <summary>When a cooldown reset leaves a shared sibling source cooldown in force, names that source.</summary>
    internal string? RemainingCooldownSource { get; init; }

    internal static BooruWatcherCommandResult Success(int newPosts = 0, int queued = 0) =>
        new(BooruWatcherCommandStatus.Done, null, newPosts, queued);
}

/// <summary>One finished watcher check that put new originals into the download queue; shown once as a notification.</summary>
internal sealed record BooruWatcherCheckNotice(string WatcherId, string Query, int Queued);

/// <summary>
/// Explicit watcher commands. "Check now" is one bounded check requested by the user; pause and
/// removal must stop all scheduler requests for that watcher. Removal never deletes local media.
/// </summary>
internal interface IBooruWatcherPort
{
    event Action? Changed;

    /// <summary>A durable catalog change can invalidate findings while the watcher scheduler is idle.</summary>
    event Action? FindingsChanged { add { } remove { } }
    event Action<WatcherFindingInvalidation>? FindingInvalidated { add { } remove { } }
    long FindingsRevision => 0;

    /// <summary>
    /// The source's plugin withholds automatic watchers. Stored watchers are listed read-only; creating, checking,
    /// pausing, resuming, restarting and removing them is refused with a stated reason.
    /// </summary>
    bool IsWithheld => false;

    /// <summary>
    /// Raised once per finished automatic check that queued at least one new original. Checks the user started with
    /// "Check now" report in the window itself and are not raised. May come from any thread; ports without it never raise.
    /// </summary>
    event Action<BooruWatcherCheckNotice>? CheckQueued { add { } remove { } }

    Task<IReadOnlyList<BooruWatcherView>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Revalidates the exact stored finding against the live source and content rules before opening it.</summary>
    Task<bool> CanOpenFindingAsync(string watcherId, BooruPostKey post, CancellationToken cancellationToken) =>
        Task.FromResult(false);
    /// <summary>Stores a watcher for the canonical query, starting "from now" (no backfill).</summary>
    Task<BooruWatcherCommandResult> CreateAsync(string canonicalQuery, CancellationToken cancellationToken);
    Task<BooruWatcherCommandResult> CheckNowAsync(string watcherId, CancellationToken cancellationToken);
    Task<BooruWatcherCommandResult> PauseAsync(string watcherId, CancellationToken cancellationToken);
    Task<BooruWatcherCommandResult> PauseForOneHourAsync(string watcherId, CancellationToken cancellationToken) =>
        Task.FromResult(new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, "rejected"));
    Task<BooruWatcherCommandResult> PauseUntilTomorrowAsync(string watcherId, CancellationToken cancellationToken) =>
        Task.FromResult(new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, "rejected"));
    Task<BooruWatcherCommandResult> ResumeAsync(string watcherId, CancellationToken cancellationToken);
    Task<BooruWatcherCommandResult> RemoveAsync(string watcherId, CancellationToken cancellationToken);

    /// <summary>Clears the Danbooru provider cooldown for this host only; it never starts a check or queues an original.</summary>
    Task<BooruWatcherCommandResult> ResetProviderCooldownAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, "rejected"));

    /// <summary>
    /// Accepts a gap for a watcher whose remaining new posts cannot be reached: the watcher is removed (local media
    /// stay) and a new one for the same query starts from now. Ports without the operation reject it.
    /// </summary>
    Task<BooruWatcherCommandResult> RestartFromNowAsync(string watcherId, CancellationToken cancellationToken) =>
        Task.FromResult(new BooruWatcherCommandResult(BooruWatcherCommandStatus.Rejected, "rejected"));

    /// <summary>Size of the local catalog against its configured limit; null when the port keeps no local catalog.</summary>
    Task<BooruCatalogUsageView?> GetCatalogUsageAsync(CancellationToken cancellationToken) =>
        Task.FromResult<BooruCatalogUsageView?>(null);
}

/// <summary>A port read that failed with a stable code (for example a scheduler fault); the view shows the code's text.</summary>
internal sealed class BooruPortException(string code) : Exception("Booru port failure: " + code)
{
    internal string Code { get; } = code;
}

/// <summary>The port bundle one Danbooru window works with.</summary>
internal sealed class BooruWorkbenchServices
{
    internal BooruWorkbenchServices(IBooruSearchPort search, IBooruQueuePort queue, IBooruWatcherPort watchers,
        IBooruPreviewPort previews, TimeProvider? clock = null, BooruLinkActions? links = null)
    {
        Search = search ?? throw new ArgumentNullException(nameof(search));
        Queue = queue ?? throw new ArgumentNullException(nameof(queue));
        Watchers = watchers ?? throw new ArgumentNullException(nameof(watchers));
        Previews = previews ?? throw new ArgumentNullException(nameof(previews));
        Clock = clock ?? TimeProvider.System;
        Links = links ?? BooruLinkActions.System;
    }

    internal IBooruSearchPort Search { get; }
    internal IBooruQueuePort Queue { get; }
    internal IBooruWatcherPort Watchers { get; }
    internal IBooruPreviewPort Previews { get; }
    internal TimeProvider Clock { get; }
    internal BooruLinkActions Links { get; }
    internal SourceDescription? Source { get; init; }
    internal string? PluginId { get; init; }
    internal bool SupportsWatchers { get; init; } = true;

    /// <summary>Watchers are structurally possible but withheld by the source's plugin (see <see cref="BooruProviderBinding.WatchersWithheld"/>).</summary>
    internal bool WatchersWithheld { get; init; }

    /// <summary>A new watcher can be created for this source.</summary>
    internal bool CanCreateWatchers => SupportsWatchers && !WatchersWithheld;
    internal BooruWorkspaceContent? Content { get; init; }
}

internal readonly record struct WatcherFindingInvalidation(BooruPostKey Post, bool ContentChanged, long Revision);
