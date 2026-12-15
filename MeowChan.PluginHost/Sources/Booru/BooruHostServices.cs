using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Sources.Booru;

/// <summary>
/// Routes only declared post-search metadata through the bounded booru transport.
/// Ordinary chan HTTP and image access remain owned by the existing host services.
/// </summary>
public sealed class BooruHostServices : IPluginHostServices
{
    private readonly IPluginHostServices _inner;
    private readonly BooruHostHttp _booruHttp;
    private readonly IReadOnlyDictionary<string, SourceDescription> _sources;
    private readonly BooruJobRegistry _jobs;
    private readonly BooruAccountBinding? _accounts;
    private readonly Func<SourceDescription, BooruAccountScope?>? _accountScope;

    public BooruHostServices(IPluginHostServices inner, BooruHostHttp booruHttp)
        : this(inner, booruHttp, null, null)
    {
    }

    internal BooruHostServices(IPluginHostServices inner, BooruHostHttp booruHttp,
        BooruAccountBinding? accounts, Func<SourceDescription, BooruAccountScope?>? accountScope)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _booruHttp = booruHttp ?? throw new ArgumentNullException(nameof(booruHttp));
        _sources = booruHttp.Sources;
        _jobs = new BooruJobRegistry(GetClock(booruHttp));
        _accounts = accounts;
        _accountScope = accountScope;
    }

    internal IPluginHostServices Inner => _inner;
    internal BooruHostHttp Http => _booruHttp;
    internal IReadOnlyDictionary<string, SourceDescription> Sources => _sources;

    internal PluginOperationContext BindOperation(PluginOperationContext operation, object request,
        SourceDescription source, CancellationToken lifetime, bool isWatcher = false)
    {
        PluginOperationContext context = operation.BindBooruCall(request, lifetime, _booruHttp.CaptureSourceGeneration(source.SourceId), isWatcher);
        if (_accounts is not null && _accountScope?.Invoke(source) is { } scope)
        {
            context.BooruCall!.Account = _accounts.CaptureOperation(scope, source, context)
                ?? throw new BooruAccountChangedException();
        }
        if (source.Account?.Access == BooruAccountAccess.Required && context.BooruCall!.Account?.CanAttempt != true)
            throw new BooruAccountRequiredException();
        return context;
    }

    internal async Task<BooruAccountTestResult> TestAccountAsync(SourceDescription source, CancellationToken token)
    {
        if (_accounts is null || _accountScope?.Invoke(source) is not { } scope
            || BooruAccountProbe.Create(source, scope) is not { } probe)
            return new(BooruAccountTestState.Unavailable);

        BooruJob job = OpenJob();
        try
        {
            var context = job.Operation.BindBooruCall(probe, token, _booruHttp.CaptureSourceGeneration(source.SourceId));
            BooruCallBinding call = context.BooruCall!;
            call.Account = _accounts.CaptureOperation(scope, source, context);
            if (call.Account?.CanAttempt != true) return new(BooruAccountTestState.Unavailable);
            HostHttpResult result = await _booruHttp.SendAsync(probe.Request, source, job, token, call).ConfigureAwait(false);
            return result switch
            {
                HostHttpResponse => new(probe.State),
                HostHttpDeferred deferred => new(BooruAccountTestState.Throttled, deferred.RetryAt),
                HostHttpFailure { Failure.Code: "account_required" or "source_unavailable" } =>
                    new(BooruAccountTestState.Unavailable),
                _ => new(BooruAccountTestState.Failed)
            };
        }
        finally { CloseJob(job); }
    }

    public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count,
        PluginOperationContext operation, CancellationToken cancellationToken)
        => _inner.ReadImageAsync(assetToken, offset, count, operation, cancellationToken);

    public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation,
        CancellationToken cancellationToken)
    {
        if (!_sources.TryGetValue(request.SourceId, out SourceDescription? source))
            return Task.FromResult<HostHttpResult>(Failure("booru-source", "The booru source is not declared by this host."));

        if (!source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
            return operation.ResourceId.StartsWith(BooruJob.ResourcePrefix, StringComparison.Ordinal)
                ? Task.FromResult<HostHttpResult>(BooruEndpointPolicy.OperationDenied())
                : _inner.SendHttpAsync(request, operation, cancellationToken);

        if (!_jobs.TryGet(operation.ResourceId, out BooruJob? job) || job is null)
            return Task.FromResult<HostHttpResult>(Failure("booru-job", "The booru job is not live."));
        if (operation.BooruCall is not BooruCallBinding active)
            return _booruHttp.SendAsync(request, source, job, cancellationToken);
        if (active.Lifetime.IsCancellationRequested || BooruEndpointPolicy.Bind(request, source, active.Request) is not HostHttpRequest bound)
            return Task.FromResult<HostHttpResult>(BooruEndpointPolicy.OperationDenied());
        return SendBoundAsync(bound, source, job, active, cancellationToken);
    }

    private async Task<HostHttpResult> SendBoundAsync(HostHttpRequest request, SourceDescription source, BooruJob job,
        BooruCallBinding active, CancellationToken cancellationToken)
    {
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(active.Lifetime, cancellationToken);
        return await _booruHttp.SendAsync(request, source, job, lifetime.Token, active).ConfigureAwait(false);
    }

    /// <summary>The enforced post-search profile of a declared source; null when it has none.</summary>
    internal BooruSourceProfile? ProfileOf(string sourceId) => _booruHttp.ProfileOf(sourceId);

    internal BooruJob OpenJob() => _jobs.Open();

    internal void CloseJob(BooruJob job) => _jobs.Close(job);

    internal bool TryGetCooldown(string sourceId, out DateTimeOffset retryAt) =>
        _booruHttp.TryGetCooldown(sourceId, out retryAt);

    /// <summary>Begins a host-owned cooldown reset transaction; it never starts a request.</summary>
    internal BooruHostHttp.CooldownReset? BeginCooldownReset(string sourceId) => _booruHttp.BeginCooldownReset(sourceId);

    /// <summary>Clears only the host-owned cooldown fence for one declared source; it never starts a request.</summary>
    internal bool ResetCooldown(string sourceId) => _booruHttp.ResetCooldown(sourceId);

    internal TimeSpan GetMaximumCooldown() => _booruHttp.GetMaximumCooldown();

    private static TimeProvider GetClock(BooruHostHttp http)
    {
        // The transport's policy is intentionally private; jobs use the same clock
        // through the host's public construction contract by this stable helper.
        return http.TimeProvider;
    }

    private static HostHttpFailure Failure(string code, string message) =>
        new(new FailureDetail(code, message));
}
