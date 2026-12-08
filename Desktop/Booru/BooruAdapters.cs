using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

// Thin adapters from APIs that already exist on the branch to the UI ports. They only CALL those APIs
// and translate their results; no queue, storage or watcher logic lives here.

/// <summary>Translates host/worker results into the UI's call results. Never forwards provider message text.</summary>
internal static class BooruSdkMapper
{
    internal const string ThrottledReason = "provider-throttled";

    internal static BooruCallResult<BooruResultPage> Map(BooruSearchResult result) => result switch
    {
        BooruSearchSnapshot snapshot => BooruCallResult<BooruResultPage>.Ok(new BooruResultPage(
            snapshot.Page.Query, snapshot.Page.Page,
            snapshot.Page.Posts.Select(MapPost).ToImmutableArray(), snapshot.Page.IsEnd)),
        BooruSearchDeferred deferred => Deferred<BooruResultPage>(deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode),
        BooruSearchFailure failure => Failure<BooruResultPage>(failure.Failure),
        _ => BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed, "unknown_result")
    };

    internal static BooruCallResult<BooruPostView> Map(BooruPostResult result) => result switch
    {
        BooruPostSnapshot snapshot => BooruCallResult<BooruPostView>.Ok(MapPost(snapshot.Post)),
        BooruPostNotFound notFound => BooruCallResult<BooruPostView>.Of(BooruCallStatus.NotFound, "not-found",
            httpStatus: notFound.HttpStatusCode) with { ConfirmedMissingPost = (notFound.Post, BooruObservationClock.Next()) },
        BooruPostDeferred deferred => Deferred<BooruPostView>(deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode),
        BooruPostFailure failure => Failure<BooruPostView>(failure.Failure),
        _ => BooruCallResult<BooruPostView>.Of(BooruCallStatus.Failed, "unknown_result")
    };

    private static BooruPostView MapPost(BooruPost post) => BooruPostView.From(post).WithOriginalIntegrityCheck();

    private static BooruCallResult<T> Deferred<T>(DateTimeOffset retryAt, string reason, int? http) =>
        BooruCallResult<T>.Of(http is 421 or 429 || reason == ThrottledReason ? BooruCallStatus.RateLimited : BooruCallStatus.Cooldown,
            reason, retryAt, http);

    private static BooruCallResult<T> Failure<T>(FailureDetail failure)
    {
        // A provider server failure cannot be resolved by changing a local account.
        // Previously installed Szurubooru templates also carry the number separately from the generic code.
        bool httpFailure = failure.Code == "http-status"
            || failure.Code == "account_required" && failure.HttpStatusCode is >= 500 and <= 599;
        string code = httpFailure && failure.HttpStatusCode is int http and >= 100 and <= 599
            ? "http-" + http.ToString(CultureInfo.InvariantCulture) : failure.Code;
        BooruCallStatus status = failure.HttpStatusCode is 401 or 403 || failure.Code == "access-denied" ? BooruCallStatus.Denied
            : code == "not-found" || (failure.HttpStatusCode == 404 && code != "http-404") ? BooruCallStatus.NotFound
            : failure.Code is "http-network" or "http-timeout" ? BooruCallStatus.Offline
            : failure.Code is "capability" ? BooruCallStatus.Unavailable
            : failure.Code is BooruSearchService.InvalidQueryCode or BooruSearchService.InvalidPostIdCode or "invalid_page"
                or "invalid-request" or "post-id" ? BooruCallStatus.InvalidInput
            : BooruCallStatus.Failed;
        return BooruCallResult<T>.Of(status, code, failure.RetryAt, failure.HttpStatusCode);
    }
}

/// <summary>
/// Search port over the host's validated <see cref="BooruSearchService"/>. The worker is resolved per call
/// so a disabled or restarted plugin shows as "unavailable" instead of a stale client.
/// </summary>
internal sealed class BooruHostSearchAdapter : IBooruSearchPort
{
    private readonly BooruSearchService _service;
    private readonly Func<CancellationToken, Task<IPluginWorkerClient?>> _worker;
    private readonly BooruPortAvailabilityGate _availability;

    internal BooruHostSearchAdapter(BooruSearchService service, Func<IPluginWorkerClient?> worker,
        string providerId = DanbooruPostReference.ProviderId, string providerName = "Danbooru",
        BooruPortAvailabilityGate? availability = null)
        : this(service, WrapWorker(worker), providerId, providerName, availability) { }

    /// <summary>
    /// The worker is resolved (and, if needed, started) per call; null means "not available". The optional gate is
    /// the session's shared ingress fence. It must be entered before resolving a worker so an escaped search/post
    /// handle cannot claim a worker after a synchronous shutdown or disable cut. The lease is held until worker
    /// resolution and the bounded host operation actually settle, so drain never races the host job's cleanup.
    /// </summary>
    internal BooruHostSearchAdapter(BooruSearchService service, Func<CancellationToken, Task<IPluginWorkerClient?>> worker,
        string providerId = DanbooruPostReference.ProviderId, string providerName = "Danbooru",
        BooruPortAvailabilityGate? availability = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _worker = worker ?? throw new ArgumentNullException(nameof(worker));
        _availability = availability ?? new BooruPortAvailabilityGate();
        ProviderId = providerId;
        ProviderName = providerName;
    }

    private static Func<CancellationToken, Task<IPluginWorkerClient?>> WrapWorker(Func<IPluginWorkerClient?> worker)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return _ => Task.FromResult(worker());
    }

    public string ProviderId { get; }
    public string ProviderName { get; }

    public async Task<BooruCallResult<BooruResultPage>> SearchAsync(string canonicalQuery, int page, int limit, CancellationToken cancellationToken)
    {
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (operation == null) return Unavailable<BooruResultPage>();
        try
        {
            if (!operation.TryStart(() => _worker(operation.Token), out Task<IPluginWorkerClient?> pendingWorker))
                return Unavailable<BooruResultPage>();
            IPluginWorkerClient? worker = await pendingWorker.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!operation.IsCurrent) return Unavailable<BooruResultPage>();
            if (worker is null) return BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Unavailable, "no-worker");
            bool? anonymous = null;
            if (!operation.TryStart(() => _service.SearchAsync(worker, ProviderId, canonicalQuery, page, limit, operation.Token,
                    accountAccess: bound => anonymous = !bound),
                out Task<BooruSearchResult> pending))
                return Unavailable<BooruResultPage>();
            BooruSearchResult result = await pending.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return operation.IsCurrent ? BooruSdkMapper.Map(result) with { AccountIndependent = anonymous } : Unavailable<BooruResultPage>();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (!operation.IsCurrent) { return Unavailable<BooruResultPage>(); }
    }

    public async Task<BooruCallResult<BooruPostView>> ReadPostAsync(string postId, CancellationToken cancellationToken)
    {
        using BooruPortAvailabilityGate.Lease? operation = _availability.TryEnter(cancellationToken);
        if (operation == null) return Unavailable<BooruPostView>();
        try
        {
            if (!operation.TryStart(() => _worker(operation.Token), out Task<IPluginWorkerClient?> pendingWorker))
                return Unavailable<BooruPostView>();
            IPluginWorkerClient? worker = await pendingWorker.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!operation.IsCurrent) return Unavailable<BooruPostView>();
            if (worker is null) return BooruCallResult<BooruPostView>.Of(BooruCallStatus.Unavailable, "no-worker");
            bool? anonymous = null;
            if (!operation.TryStart(() => _service.ReadPostAsync(worker, new BooruPostId(ProviderId, postId), operation.Token,
                    accountAccess: bound => anonymous = !bound),
                out Task<BooruPostResult> pending))
                return Unavailable<BooruPostView>();
            BooruPostResult result = await pending.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return operation.IsCurrent ? BooruSdkMapper.Map(result) with { AccountIndependent = anonymous } : Unavailable<BooruPostView>();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (!operation.IsCurrent) { return Unavailable<BooruPostView>(); }
    }

    private static BooruCallResult<T> Unavailable<T>() =>
        BooruCallResult<T>.Of(BooruCallStatus.Unavailable, BooruCodes.SourceUnavailable);
}

/// <summary>
/// Read-only projection of the additive booru catalog. It supplies the "already in your library" state and
/// the stored watchers; the counts are lower bounds from the stored findings, because the catalog does not
/// know the live queue. Commands (create, check, pause, resume, remove) belong to the scheduler, not here.
/// </summary>
internal static class BooruCatalogReadMapper
{
    internal static IReadOnlyDictionary<string, BooruLocalState> LocalStates(BooruCatalogSnapshot snapshot,
        string sourceId, IReadOnlyList<string> postIds)
    {
        HashSet<string> wanted = new(postIds, StringComparer.Ordinal);
        Dictionary<string, BooruLocalState> states = new(StringComparer.Ordinal);
        foreach (BooruPostRecord post in snapshot.Posts)
            if (post.SourceId == sourceId && post.Identity.InstanceId == BooruPostKey.DefaultInstance
                && wanted.Contains(post.PostId) && post.LocalAssetId is not null && snapshot.CheckContent(post.Post).IsAllowed)
                states[post.PostId] = BooruLocalState.Loaded;
        return states;
    }

    internal static ImmutableArray<BooruWatcherView> Watchers(BooruCatalogSnapshot snapshot, string sourceId,
        BooruContentFilter? filter = null)
    {
        var findings = BooruCatalogStore.WatcherFindings(snapshot, filter);
        return snapshot.Watchers
            .Where(record => record.SourceId == sourceId)
            .Select(record =>
            {
                // The watcher schema and cursor scheduler use the default instance of each source ID.
                var hits = findings.GetValueOrDefault((sourceId, BooruPostKey.DefaultInstance, record.WatcherId));
                return new BooruWatcherView(record.WatcherId, record.Query, Status(record.State), record.CreatedAtUtc,
                    record.LastCheckedAtUtc, null, record.CooldownUntilUtc, record.ErrorCode, hits.Hits, hits.LocalLinks,
                    record.BaselineEstablished, LatestPostId: hits.LatestPostId)
                {
                    LatestPostSaved = hits.LatestPostSaved,
                    FindingsFilter = filter,
                    PauseUntilUtc = record.PauseUntilUtc,
                    LastCheckReport = BooruWatcherCheckReportProjection.Read(snapshot, record, filter)
                };
            })
            .Where(view => view.Status != BooruWatcherStatus.Removed)
            .ToImmutableArray();
    }

    internal static BooruWatcherStatus Status(string? state) =>
        Enum.TryParse(state, ignoreCase: true, out DanbooruWatcherState parsed) ? FromDomain(parsed) : BooruWatcherStatus.Error;

    internal static BooruWatcherStatus FromDomain(DanbooruWatcherState state) => state switch
    {
        DanbooruWatcherState.Active => BooruWatcherStatus.Active,
        DanbooruWatcherState.Paused => BooruWatcherStatus.Paused,
        DanbooruWatcherState.Checking => BooruWatcherStatus.Checking,
        DanbooruWatcherState.Cooldown => BooruWatcherStatus.Cooldown,
        DanbooruWatcherState.Error => BooruWatcherStatus.Error,
        _ => BooruWatcherStatus.Removed
    };

    /// <summary>Projection of the domain aggregate for the scheduler adapter (next check and counts come from it).</summary>
    internal static BooruWatcherView View(DanbooruWatcher watcher, DateTimeOffset? nextCheckAt, int hitCount, int localLinkCount) =>
        new(watcher.WatcherId, watcher.CanonicalQuery,
            watcher.State == DanbooruWatcherState.Cooldown && watcher.PauseUntilUtc is not null
                ? BooruWatcherStatus.Paused : FromDomain(watcher.State), watcher.CreatedAtUtc,
            watcher.LastCheckedAtUtc, nextCheckAt, watcher.CooldownUntilUtc, watcher.ErrorCode, hitCount, localLinkCount,
            watcher.BaselineEstablished, watcher.Progress.BudgetLimited)
        {
            PauseUntilUtc = watcher.PauseUntilUtc
        };
}

/// <summary>Local-state lookups over a catalog read; the read itself is the store's blocking call.</summary>
internal sealed class BooruCatalogLocalStateReader
{
    private readonly Func<BooruCatalogSnapshot?> _read;
    private readonly string _sourceId;

    internal BooruCatalogLocalStateReader(Func<BooruCatalogSnapshot?> read, string sourceId = DanbooruPostReference.ProviderId)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _sourceId = sourceId;
    }

    internal Task<IReadOnlyDictionary<string, BooruLocalState>> GetAsync(IReadOnlyList<string> postIds, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyDictionary<string, BooruLocalState>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            BooruCatalogSnapshot? snapshot = _read();
            return snapshot is null ? new Dictionary<string, BooruLocalState>() : BooruCatalogReadMapper.LocalStates(snapshot, _sourceId, postIds);
        }, cancellationToken);
}
