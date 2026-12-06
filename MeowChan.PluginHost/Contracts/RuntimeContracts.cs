using System.Runtime.CompilerServices;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Contracts;

/// <summary>Caller-owned resource lifetime; cancellation invalidates outstanding responses.</summary>
public sealed record PluginOperationContext(string ResourceId, long Generation,
    string? RuleRevision = null, string? GrantRevision = null)
{
    // Host-only state keyed by identity. Equality still describes the caller's resource and revisions.
    private static readonly ConditionalWeakTable<PluginOperationContext, BooruCallBinding> BooruCalls = new();

    private static readonly ConditionalWeakTable<PluginOperationContext, IImageAssetReader> TaggerCalls = new();

    internal IImageAssetReader? TaggerImages => TaggerCalls.TryGetValue(this, out IImageAssetReader? reader) ? reader : null;

    internal static PluginOperationContext ForTaggerBatch(string batchId, IImageAssetReader reader)
    {
        PluginOperationContext operation = new(batchId, 0);
        TaggerCalls.Add(operation, reader);
        return operation;
    }

    internal BooruCallBinding? BooruCall => BooruCalls.TryGetValue(this, out BooruCallBinding? call) ? call : null;

    internal PluginOperationContext BindBooruCall(object request, CancellationToken lifetime,
        BooruHostHttp.SourceGeneration? sourceGeneration = null, bool isWatcher = false)
    {
        PluginOperationContext scoped = this with { };
        BooruCalls.Add(scoped, new BooruCallBinding(request, lifetime, sourceGeneration) { IsWatcher = isWatcher });
        return scoped;
    }
}

internal sealed record BooruCallBinding(object Request, CancellationToken Lifetime, BooruHostHttp.SourceGeneration? SourceGeneration)
{
    internal BooruAccountBinding.Operation? Account { get; set; }
    internal bool IsWatcher { get; init; }
}

public sealed record PluginWorkerIdentity(string InstanceId, string ExecutionRevision, string ConfigurationRevision);
public sealed record PluginWorkerLaunch(string ExecutablePath, IReadOnlyList<string> Arguments, string WorkingDirectory);
public sealed record PluginWorkerSnapshot(PluginWorkerIdentity Identity, string State, int? ProcessId,
    string? FailureCode, string? FailureMessage, IReadOnlyList<string> Logs)
{
    /// <summary>Multiplexed sharing group when this slot runs in a shared worker host; null for a dedicated process.</summary>
    public string? SharingGroup { get; init; }
    /// <summary>Maximum plugins that may share this worker process (1 for a dedicated process).</summary>
    public int SlotCapacity { get; init; } = 1;
    public bool IsCrashIsolated { get; init; }
    public long RecoveryCount { get; init; }
}

public sealed record PluginWorkerOptions
{
    public const int SharedPluginsPerWorkerDefault = 8;
    public const int SharedPluginsPerWorkerMinimum = 1;
    public const int SharedPluginsPerWorkerMaximum = 32;
    public const int SharedCrashIsolationThresholdDefault = 2;
    public const int SharedCrashIsolationThresholdMinimum = 2;
    public const int SharedCrashIsolationThresholdMaximum = 10;
    public const int ConsecutiveFailedStartsDefault = 3;
    public const int ConsecutiveFailedStartsMinimum = 1;
    public const int ConsecutiveFailedStartsMaximum = 10;
    public const int ExitDrainGraceSecondsDefault = 2;
    public const int ExitDrainGraceSecondsMinimum = 1;
    public const int ExitDrainGraceSecondsMaximum = 30;
    internal const int AutomaticRestartsDefault = 3;
    internal const int AutomaticRestartsMinimum = 0;
    internal const int AutomaticRestartsMaximum = 10;
    internal const int RestartWindowMinutesDefault = 10;
    internal const int RestartWindowMinutesMinimum = 1;
    internal const int RestartWindowMinutesMaximum = 60;
    internal const int Gen0BudgetMiBDefault = 4;
    internal const int Gen0BudgetMiBMinimum = 0;
    internal const int Gen0BudgetMiBMaximum = 64;

    /// <summary>Automatic process start attempts after failure. Zero requires explicit retry after each failure.</summary>
    public int MaximumAutomaticRestarts { get; init; } = AutomaticRestartsDefault;
    /// <summary>Length of the rolling window in which automatic start attempts count toward the limit.</summary>
    public int RestartWindowMinutes { get; init; } = RestartWindowMinutesDefault;
    /// <summary>Attributed crashes in the restart window before a shared plugin moves to a dedicated process.</summary>
    public int SharedCrashIsolationThreshold { get; init; } = SharedCrashIsolationThresholdDefault;
    /// <summary>Consecutive failed automatic starts before the worker requires manual intervention (independent of the sliding rate limit).</summary>
    public int MaximumConsecutiveFailedStarts { get; init; } = ConsecutiveFailedStartsDefault;
    /// <summary>Grace period for the output pipe to reach EOF after the worker process exited.</summary>
    public TimeSpan ExitDrainGrace { get; init; } = TimeSpan.FromSeconds(ExitDrainGraceSecondsDefault);
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan OperationTimeout { get; init; } = TimeSpan.FromSeconds(45);
    public TimeSpan CancellationGrace { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(5);
    public int MaximumProductionWorkers { get; init; } = 4;
    /// <summary>Maximum compatible plugins sharing one multiplexed worker host when a sharing group is supplied; 1 uses dedicated processes.</summary>
    public int MaximumSharedPluginsPerWorker { get; init; } = SharedPluginsPerWorkerDefault;
    public int MaximumTestWorkers { get; init; } = 1;
    public int MaximumConcurrentStarts { get; init; } = 2;
    public int MaximumConcurrentCalls { get; init; } = 4;
    public int MaximumQueuedCalls { get; init; } = 128;
    public int MaximumLogBytes { get; init; } = 1024 * 1024;
    public long HeapLimitBytes { get; init; } = 256L * 1024 * 1024;
    public long SourceHeapLimitBytes { get; init; } = 256L * 1024 * 1024;
    public long FilterHeapLimitBytes { get; init; } = 512L * 1024 * 1024;
    /// <summary>
    /// Upper bound, in bytes, of what a worker allocates between two collections of short-lived objects (the
    /// runtime's generation 0 budget); 0 leaves the runtime's own size. The runtime sizes that budget after the
    /// processor cache (often 8 to 48 MiB), and each worker keeps about that much memory committed for it.
    /// </summary>
    public long Gen0BudgetBytes { get; init; } = Gen0BudgetMiBDefault * 1024L * 1024;
    public long MaximumTemporaryBytes { get; init; } = 512L * 1024 * 1024;
    // Accepted before process creation and held until confirmed process/workspace cleanup.
    // Null partitions the shared limit across configured workers, capped at 64 MiB each.
    public long? WorkspaceByteQuota { get; init; }
    public Func<long>? ExternalTemporaryBytes { get; init; }
}

/// <summary>Services are invoked only for a live correlated call; implementations enforce grants.</summary>
public interface IPluginHostServices
{
    Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation,
        CancellationToken cancellationToken);
    Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count,
        PluginOperationContext operation, CancellationToken cancellationToken);
}

public interface IPluginWorkerClient : IAsyncDisposable
{
    PluginDescription Description { get; }
    PluginWorkerIdentity Identity { get; }
    PluginWorkerSnapshot Snapshot { get; }
    Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginOperationContext operation,
        CancellationToken cancellationToken = default);
    Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginOperationContext operation,
        CancellationToken cancellationToken = default);
    Task<ImageFilterResult> EvaluateAsync(ImageFilterRequest request, PluginOperationContext operation,
        CancellationToken cancellationToken = default);
    /// <summary>Requires the source's PostSearch capability; wrappers that do not forward it refuse the call.</summary>
    Task<BooruSearchResult> SearchBooruPostsAsync(BooruSearchRequest request, PluginOperationContext operation,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This worker client does not support booru post search.");
    Task<BooruPostResult> ReadBooruPostAsync(BooruPostRequest request, PluginOperationContext operation,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This worker client does not support booru post search.");
    Task RetryAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FieldValidationError>> ValidateSettingsAsync(SettingsValidationRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class PluginWorkerException : Exception, MeowChan.IFailureInfoProvider
{
    public string Code { get; }

    /// <summary>Transient reported evidence; never grants retry or scheduling authority.</summary>
    public MeowChan.FailureInfo FailureInfo { get; }

    public PluginWorkerException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        FailureInfo = ProjectFailure(code, Message, null, null);
    }

    private PluginWorkerException(FailureDetail failure, Exception? innerException)
        : base(failure.Message, innerException)
    {
        Code = failure.Code;
        FailureInfo = ProjectFailure(Code, Message, failure.HttpStatusCode, failure.RetryAt);
    }

    private PluginWorkerException(string code, string message, MeowChan.FailureInfo failureInfo,
        Exception? innerException)
        : base(message, innerException)
    {
        Code = code;
        FailureInfo = failureInfo;
    }

    /// <summary>
    /// Retains source failure evidence after the existing SDK result validation.
    /// The reported retry time is preserved, not replaced by the scheduler's minimum delay.
    /// </summary>
    /// <exception cref="ArgumentNullException">The failure detail is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The HTTP status is outside the SDK's 100–599 range.</exception>
    public static PluginWorkerException FromFailure(FailureDetail failure, Exception? innerException = null)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (failure.HttpStatusCode is < 100 or > 599)
            throw new ArgumentOutOfRangeException(nameof(failure), "HTTP status must be between 100 and 599.");
        return new PluginWorkerException(failure, innerException);
    }

    /// <summary>
    /// Keeps the public worker exception contract while retaining a separately
    /// correlated, sanitized host observation. The host facts are already bounded
    /// and must not be rebuilt from the final SDK message.
    /// </summary>
    internal static PluginWorkerException FromCorrelatedFailure(FailureDetail failure,
        MeowChan.FailureInfo correlatedFacts)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(correlatedFacts);
        if (failure.HttpStatusCode is < 100 or > 599)
            throw new ArgumentOutOfRangeException(nameof(failure), "HTTP status must be between 100 and 599.");
        return new PluginWorkerException(failure.Code, correlatedFacts.Message, correlatedFacts, null);
    }

    private static MeowChan.FailureInfo ProjectFailure(string code, string message,
        int? httpStatusCode, DateTimeOffset? retryAt)
    {
        // Only explicit status and exact known producer codes are evidence. Never parse
        // messages, HTTP-looking code suffixes, or inner exceptions into a network cause.
        MeowChan.FailureKind kind = httpStatusCode != null ? MeowChan.FailureKind.Http : code switch
        {
            "http-timeout" => MeowChan.FailureKind.Timeout,
            "http-network" => MeowChan.FailureKind.Network,
            "invalid_metadata" or "invalid_source_result" or "http-encoding" => MeowChan.FailureKind.InvalidData,
            _ => MeowChan.FailureKind.Unknown
        };
        // In particular, worker "timeout"/"unresponsive" may be CPU or IPC failures;
        // the SDK does not carry typed DNS/connect/TLS evidence for either constructor.
        return new MeowChan.FailureInfo(kind, message,
            httpStatusCode is int status ? (System.Net.HttpStatusCode)status : null)
        {
            DiagnosticCode = code,
            RetryAt = retryAt
        };
    }
}
