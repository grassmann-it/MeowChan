using System.Diagnostics;
using MeowChan.PluginProtocol;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Runtime;

internal sealed record PluginWorkerRecoveryOutcome(long RegistrationId, long RecoveryCount = 0, bool RequiresIntervention = false);

internal sealed class PluginWorkerClient : IPluginWorkerClient
{
    private static long _nextRegistration;
    private readonly PluginWorkerManager _manager;
    private readonly PluginWorkerLaunch _launch;
    private readonly PluginArtifact _artifact;
    private readonly PluginConfiguration _configuration;
    private readonly IPluginHostServices _services;
    private readonly PluginWorkerOptions _options;
    private readonly string? _sharingGroup;
    private readonly AsyncAdmission _serial;
    // Calls are already bounded by the manager and _serial. Cleanup may still enter after cancellation.
    private readonly AsyncAdmission _slotActivity = new(1, int.MaxValue);
    private readonly AsyncAdmission _connectionGate = new(1, int.MaxValue);
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _lifetimeToken;
    private readonly Queue<DateTimeOffset> _restarts = new();
    // Kept under _connectionGate across waiters until the next failure.
    private long _restartBackoffStartedAt;
    private TimeSpan? _restartBackoffDelay;
    private volatile WorkerSlotLease? _slot;
    // Kept until a dead slot's observer takes over, even if a failed caller already released it.
    private WorkerSlotLease? _watchedSlot;
    private PluginWorkerSnapshot? _lastSnapshot;
    private bool _hadFailure;
    private volatile bool _crashIsolated;
    private long _automaticAttempts;
    private int _consecutiveFailedStarts;
    private volatile PluginWorkerRecoveryOutcome _recoveryOutcome = new(Interlocked.Increment(ref _nextRegistration));
    private volatile bool _disposed;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    private int _busy;
    private long _lastUsedUtcTicks = DateTimeOffset.UtcNow.UtcTicks;
    private volatile string _state = "starting";
    private PluginWorkerIdentity _identity;
    public bool IsTestWorker { get; }
    internal WorkerConnection? CurrentConnection => _slot?.Connection;
    internal long GetTemporaryBytes() => _slot?.GetTemporaryBytes() ?? 0;
    public bool HasConnection => _slot != null;
    public DateTimeOffset LastUsed => new(Interlocked.Read(ref _lastUsedUtcTicks), TimeSpan.Zero);
    public PluginDescription Description { get; private set; } = null!;
    public PluginWorkerIdentity Identity => _identity;
    internal PluginWorkerRecoveryOutcome RecoveryOutcome => _recoveryOutcome;
    internal (long RssBytes, long CpuMs) SampleResources() => _slot?.Connection.SampleResources() ?? default;

    public PluginWorkerSnapshot Snapshot
    {
        get
        {
            // Pair with publication after slot/state assignment: don't attach a newer count to an older slot read.
            long recoveryCount = RecoveryOutcome.RecoveryCount;
            return (_slot is WorkerSlotLease slot
                ? slot.Snapshot with { State = slot.IsAlive ? _state : "unavailable" }
                : new PluginWorkerSnapshot(_identity, _state, null, _lastSnapshot?.FailureCode, _lastSnapshot?.FailureMessage, _lastSnapshot?.Logs ?? []))
                with { IsCrashIsolated = _crashIsolated, RecoveryCount = recoveryCount };
        }
    }

    public PluginWorkerClient(PluginWorkerManager manager, PluginWorkerLaunch launch, PluginArtifact artifact,
        PluginConfiguration configuration, IPluginHostServices services, PluginWorkerOptions options,
        bool testWorker, CancellationToken shutdown, string? sharingGroup = null)
    {
        _manager = manager; _launch = launch; _artifact = artifact; _configuration = configuration;
        _services = services; _options = options; IsTestWorker = testWorker; _sharingGroup = sharingGroup;
        _serial = new(1, Math.Min(8, options.MaximumQueuedCalls));
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        _lifetimeToken = _lifetime.Token;
        _identity = new("pending", artifact.ExecutionRevision, configuration.Revision);
    }
    internal async Task InitializeAsync(CancellationToken token)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetimeToken);
        Interlocked.Increment(ref _busy);
        try
        {
            using (await _slotActivity.EnterAsync(linked.Token).ConfigureAwait(false))
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                await EnsureConnectionAsync(linked.Token).ConfigureAwait(false);
            }
        }
        finally { Interlocked.Decrement(ref _busy); await _manager.NotifyIdleAsync(this).ConfigureAwait(false); }
    }
    private async Task<WorkerSlotLease> EnsureConnectionAsync(CancellationToken token, bool background = false, bool manualRetry = false)
    {
        using IDisposable connectionLease = await _connectionGate.EnterAsync(token).ConfigureAwait(false);
        long attemptsBefore = _automaticAttempts;
        try
        {
            if (_slot is { IsAlive: true } live) return live;
            if (_slot is { } dead) await ReleaseDeadSlotAsync(dead).ConfigureAwait(false);
            using CancellationTokenSource? recovery = _hadFailure
                ? CancellationTokenSource.CreateLinkedTokenSource(token, _manager.RecoveryToken) : null;
            if (_hadFailure)
            {
                token = recovery!.Token;
                token.ThrowIfCancellationRequested();
                if (_state == "intervention-required" || IsRestartWindowExhausted())
                {
                    RequireIntervention();
                    throw new PluginWorkerException("restart-limit", "Automatic worker restart limit reached. Explicit retry is required.");
                }
                _state = "restart-delay";
                TimeSpan delay = RestartDelay(_restarts.Count);
                if (OperatingSystem.IsWindows())
                    await WaitForRestartDeadlineAsync(delay, token).ConfigureAwait(false);
                else
                    await Task.Delay(delay, token).ConfigureAwait(false);
            }
            _state = "waiting-for-worker";
            bool isolate = _sharingGroup != null && _manager.IsCrashIsolated(_sharingGroup, _artifact.ExecutionRevision);
            _crashIsolated = isolate;
            WorkerSlotLease slot = await _manager.StartSlotAsync(this, _launch, _artifact, _configuration, _services, _options, IsTestWorker,
                isolate ? null : _sharingGroup, _hadFailure ? CountAutomaticAttempt : manualRetry ? CheckRecoveryStartAllowed : null, token,
                onlyIfCapacityAvailable: background && isolate).ConfigureAwait(false);
            Description = slot.Description; _identity = slot.Identity;
            bool recovered = _hadFailure;
            _slot = _watchedSlot = slot;
            _consecutiveFailedStarts = 0;
            MarkUsed();
            _state = "ready"; _hadFailure = false;
            if (recovered) PublishRecoveryOutcome(RecoveryOutcome with { RecoveryCount = RecoveryOutcome.RecoveryCount + 1 });
            _ = RecoverOnExitAsync(slot);
            return slot;
        }
        catch (Exception exception)
        {
            if (OperatingSystem.IsWindows() && _automaticAttempts != attemptsBefore) BeginRestartBackoff();
            if (_state == "waiting-for-worker" && _hadFailure && _lastSnapshot != null && exception is PluginWorkerException failure)
                _lastSnapshot = _lastSnapshot with { FailureCode = failure.Code, FailureMessage = failure.Message };
            // The failed-start series and the rolling restart budget are independent limits:
            // the series also stops a broken startup once slow attempts age out of the window,
            // and an exhausted window stops the series without either limit raising the other.
            if (_automaticAttempts != attemptsBefore && !token.IsCancellationRequested && exception is not OperationCanceledException
                && (++_consecutiveFailedStarts >= _options.MaximumConsecutiveFailedStarts || IsRestartWindowExhausted()))
                RequireIntervention();
            if (!_disposed && _state != "intervention-required") _state = "unavailable";
            throw;
        }
    }

    private static TimeSpan RestartDelay(int attempt) => TimeSpan.FromSeconds(attempt == 0 ? 1 : attempt == 1 ? 5 : 30);

    private void BeginRestartBackoff()
    {
        _restartBackoffStartedAt = Stopwatch.GetTimestamp();
        _restartBackoffDelay = null;
    }

    private async Task WaitForRestartDeadlineAsync(TimeSpan delay, CancellationToken token)
    {
        TimeSpan duration = _restartBackoffDelay ?? delay;
        _restartBackoffDelay = duration;
        // A Windows timer can wake early. Recheck the monotone deadline before admitting any start.
        TimeSpan remaining = duration - Stopwatch.GetElapsedTime(_restartBackoffStartedAt);
        while (remaining > TimeSpan.Zero)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), token).ConfigureAwait(false);
            remaining = duration - Stopwatch.GetElapsedTime(_restartBackoffStartedAt);
        }
        token.ThrowIfCancellationRequested();
        CheckRecoveryStartAllowed();
    }

    private void RequireIntervention()
    {
        _state = "intervention-required";
        if (!RecoveryOutcome.RequiresIntervention)
            PublishRecoveryOutcome(RecoveryOutcome with { RequiresIntervention = true });
    }

    // Callers hold _connectionGate, which serializes every access to _restarts.
    private bool IsRestartWindowExhausted()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TimeSpan window = TimeSpan.FromMinutes(_options.RestartWindowMinutes);
        while (_restarts.TryPeek(out DateTimeOffset first) && now - first > window) _restarts.Dequeue();
        return _restarts.Count >= _options.MaximumAutomaticRestarts;
    }

    private void PublishRecoveryOutcome(PluginWorkerRecoveryOutcome outcome)
    {
        // A later process exit or idle eviction must not erase a successful transition.
        _recoveryOutcome = outcome;
        _manager.NotifyRecoveryChanged(this);
    }

    private void CountAutomaticAttempt()
    {
        CheckRecoveryStartAllowed();
        _automaticAttempts++;
        _restarts.Enqueue(DateTimeOffset.UtcNow);
    }

    private void CheckRecoveryStartAllowed()
    {
        // BeginShutdown marks the source cancelled synchronously, but CancelAsync
        // may not have propagated to a linked waiter when capacity becomes free.
        _manager.RecoveryToken.ThrowIfCancellationRequested();
        _lifetimeToken.ThrowIfCancellationRequested();
    }

    private async Task ReleaseDeadSlotAsync(WorkerSlotLease slot)
    {
        // HasExited can become visible ahead of the protocol reader/exit monitor.
        string? suspect = await slot.Connection.Terminated.WaitAsync(_lifetimeToken).ConfigureAwait(false);
        _lastSnapshot = slot.Snapshot;
        if (!_disposed && !_lifetimeToken.IsCancellationRequested && suspect == slot.Identity.InstanceId
            && _lastSnapshot.SharingGroup is { } group)
            _manager.RecordSharedCrash(group, _artifact.ExecutionRevision);
        _hadFailure = true;
        _slot = null;
        if (_sharingGroup != null && _manager.IsCrashIsolated(_sharingGroup, _artifact.ExecutionRevision))
            _crashIsolated = true;
        try { await slot.DisposeAsync().ConfigureAwait(false); }
        finally { if (OperatingSystem.IsWindows()) BeginRestartBackoff(); }
    }

    private async Task RecoverOnExitAsync(WorkerSlotLease slot)
    {
        await Task.WhenAny(slot.Connection.Terminated, slot.Released).ConfigureAwait(false);
        if (!slot.Connection.Terminated.IsCompleted || _disposed || _lifetimeToken.IsCancellationRequested) return;

        Interlocked.Increment(ref _busy);
        try
        {
            while (true)
            {
                using IDisposable activity = await _slotActivity.EnterAsync(_lifetimeToken).ConfigureAwait(false);
                // A foreground call may have recovered the slot, or a manual
                // retry/eviction may have taken ownership since the last attempt.
                if (_disposed || _lifetimeToken.IsCancellationRequested || !ReferenceEquals(_watchedSlot, slot)) return;
                long attemptsBefore = _automaticAttempts;
                bool tryAgain = false;
                try
                {
                    using var reads = _manager.MeasureRecoveryReads?.Invoke();
                    await EnsureConnectionAsync(_lifetimeToken, background: true).ConfigureAwait(false);
                }
                catch (Exception exception) when (_automaticAttempts != attemptsBefore && exception is not OperationCanceledException
                    && !_lifetimeToken.IsCancellationRequested && !_manager.RecoveryToken.IsCancellationRequested
                    && _state != "intervention-required")
                {
                    // A failed spawn/handshake consumes an attempt. Admission and other
                    // pre-start failures don't: leave them retryable without spinning.
                    tryAgain = true;
                }
                finally
                {
                    if (!tryAgain && ReferenceEquals(_watchedSlot, slot)) _watchedSlot = null;
                }
                if (!tryAgain) return;
            }
        }
        catch (Exception) { /* EnsureConnectionAsync publishes the worker state. */ }
        finally
        {
            Interlocked.Decrement(ref _busy);
            try { await _manager.NotifyIdleAsync(this).ConfigureAwait(false); }
            catch (Exception) { /* Idle cleanup cannot fail the detached recovery task. */ }
        }
    }

    public async Task RetryAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeToken, _manager.RecoveryToken);
        using IDisposable serial = await _serial.EnterAsync(linked.Token).ConfigureAwait(false);
        Interlocked.Increment(ref _busy);
        try
        {
            using IDisposable activity = await _slotActivity.EnterAsync(linked.Token).ConfigureAwait(false);
            ObjectDisposedException.ThrowIf(_disposed, this);
            CheckRecoveryStartAllowed();
            bool wasBlocked = _state == "intervention-required";
            bool retryingFailure = false;
            using (await _connectionGate.EnterAsync(linked.Token).ConfigureAwait(false))
            {
                if (_slot is { IsAlive: false } dead) await ReleaseDeadSlotAsync(dead).ConfigureAwait(false);
                if (OperatingSystem.IsWindows() && _hadFailure)
                {
                    // An explicit retry resets the budget after honoring any pending backoff.
                    bool exhausted = IsRestartWindowExhausted();
                    await WaitForRestartDeadlineAsync(RestartDelay(wasBlocked || exhausted ? 0 : _restarts.Count), linked.Token).ConfigureAwait(false);
                    retryingFailure = true;
                }
                _watchedSlot = null;
                if (_slot != null) { await _slot.DisposeAsync().ConfigureAwait(false); _slot = null; }
                _restarts.Clear(); _consecutiveFailedStarts = 0; _hadFailure = false;
                _state = "starting";
            }
            try
            {
                await EnsureConnectionAsync(linked.Token, manualRetry: true).ConfigureAwait(false);
                if (wasBlocked) PublishRecoveryOutcome(RecoveryOutcome with { RequiresIntervention = false });
            }
            catch (Exception exception) when ((wasBlocked || retryingFailure) && !_disposed)
            {
                _hadFailure = true;
                if (OperatingSystem.IsWindows()) BeginRestartBackoff();
                if (wasBlocked)
                {
                    if (_lastSnapshot != null && exception is PluginWorkerException failure)
                        _lastSnapshot = _lastSnapshot with { FailureCode = failure.Code, FailureMessage = failure.Message };
                    RequireIntervention();
                }
                throw;
            }
        }
        finally { Interlocked.Decrement(ref _busy); await _manager.NotifyIdleAsync(this).ConfigureAwait(false); }
    }

    public async Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginOperationContext operation, CancellationToken cancellationToken = default)
    {
        SourceDescription source = Source(request.Board.SourceId, SourceCapabilities.BoardCatalog);
        CatalogReadResult result = await CallAsync<CatalogReadRequest, CatalogReadResult>("catalog", request, operation, cancellationToken).ConfigureAwait(false);
        Validate(SdkValidation.ValidateCatalogResult(request, result, source)); return result;
    }
    public async Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginOperationContext operation, CancellationToken cancellationToken = default)
    {
        SourceDescription source = Source(request.Thread.SourceId, SourceCapabilities.ThreadRead);
        ThreadReadResult result = await CallAsync<ThreadReadRequest, ThreadReadResult>("thread", request, operation, cancellationToken).ConfigureAwait(false);
        Validate(SdkValidation.ValidateThreadResult(request, result, source)); return result;
    }
    public async Task<BooruSearchResult> SearchBooruPostsAsync(BooruSearchRequest request, PluginOperationContext operation, CancellationToken cancellationToken = default)
    {
        SourceDescription source = Source(request.SourceId, SourceCapabilities.PostSearch);
        Validate(SdkValidation.ValidateBooruSearchRequest(request, source));
        BooruSearchResult result = await CallAsync<BooruSearchRequest, BooruSearchResult>("booru.search", request, operation, cancellationToken).ConfigureAwait(false);
        Validate(SdkValidation.ValidateBooruSearchResult(request, result, source)); return result;
    }
    public async Task<BooruPostResult> ReadBooruPostAsync(BooruPostRequest request, PluginOperationContext operation, CancellationToken cancellationToken = default)
    {
        SourceDescription source = Source(request.Post.SourceId, SourceCapabilities.PostSearch);
        Validate(SdkValidation.ValidateBooruPostRequest(request, source));
        BooruPostResult result = await CallAsync<BooruPostRequest, BooruPostResult>("booru.post", request, operation, cancellationToken).ConfigureAwait(false);
        Validate(SdkValidation.ValidateBooruPostResult(request, result, source)); return result;
    }
    public async Task<ImageFilterResult> EvaluateAsync(ImageFilterRequest request, PluginOperationContext operation, CancellationToken cancellationToken = default)
    {
        FilterDescription filter = Description.Filters.SingleOrDefault(value => value.Key == request.FilterKey)
            ?? throw new PluginWorkerException("capability", "Unknown filter capability.");
        if (request.PluginBuildRevision != Identity.ExecutionRevision || request.ConfigurationRevision != Identity.ConfigurationRevision
            || operation.GrantRevision != request.GrantRevision || operation.RuleRevision != request.EffectiveRuleRevision)
            throw new PluginWorkerException("revision", "Filter input does not match the active execution, rule or grant revision.");
        Validate(SdkValidation.ValidateImageFilterRequest(request, filter));
        ImageFilterResult result = await CallAsync<ImageFilterRequest, ImageFilterResult>("filter", request, operation, cancellationToken).ConfigureAwait(false);
        Validate(SdkValidation.ValidateImageFilterResult(result)); return result;
    }
    internal Task<TaggerBatchResult> TagLocalBatchAsync(TaggerBatchRequest request, PluginCallContext context, CancellationToken token)
    {
        TaggerDescription tagger = Description.TaggersOrEmpty().SingleOrDefault(value => value.Key == request.TaggerKey)
            ?? throw new PluginWorkerException("capability", "Unknown tagger capability.");
        if (tagger.NetworkHosts.Count != 0 || request.ConfigurationRevision != Identity.ConfigurationRevision)
            throw new PluginWorkerException("revision", "A local tagger needs an offline declaration and the active configuration.");
        Validate(SdkValidation.ValidateTaggerRequest(request, tagger));
        return CallAsync<TaggerBatchRequest, TaggerBatchResult>(ProtocolVersion.TaggerBatch, request,
            PluginOperationContext.ForTaggerBatch(request.BatchId, context.Images), token);
    }

    public async Task<IReadOnlyList<FieldValidationError>> ValidateSettingsAsync(SettingsValidationRequest request, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<FieldValidationError> errors = await CallAsync<SettingsValidationRequest, IReadOnlyList<FieldValidationError>>("settings", request, null, cancellationToken).ConfigureAwait(false);
        if (errors.Count > 1024 || errors.Any(error => error == null || string.IsNullOrWhiteSpace(error.FieldKey) || error.FieldKey.Length > 256
            || string.IsNullOrWhiteSpace(error.Code) || error.Code.Length > 256 || string.IsNullOrWhiteSpace(error.Message) || error.Message.Length > 2048))
            throw new PluginWorkerException("validation", "Unbounded or invalid settings diagnostics.");
        return errors;
    }
    private SourceDescription Source(string id, SourceCapabilities capability)
    {
        SourceDescription source = Description.Sources.SingleOrDefault(value => value.SourceId == id)
            ?? throw new PluginWorkerException("capability", "Unknown source capability.");
        if (!source.Capabilities.HasFlag(capability)) throw new PluginWorkerException("capability", "Operation not declared by the source.");
        return source;
    }
    private static void Validate(IReadOnlyList<ValidationIssue> errors)
    {
        if (errors.Count > 0) throw new PluginWorkerException("validation", string.Join("; ", errors.Take(8).Select(error => error.Path + ": " + error.Message)));
    }
    private async Task<TResponse> CallAsync<TRequest, TResponse>(string operation, TRequest request, PluginOperationContext? context, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (context != null && (string.IsNullOrWhiteSpace(context.ResourceId) || context.ResourceId.Length > 1024 || context.Generation < 0))
            throw new ArgumentException("A valid resource identity and generation are required.", nameof(context));
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetimeToken);
        using IDisposable outstanding = await _manager.OutstandingCalls.EnterAsync(linked.Token).ConfigureAwait(false);
        using IDisposable serial = await _serial.EnterAsync(linked.Token).ConfigureAwait(false);
        Interlocked.Increment(ref _busy);
        try
        {
            using IDisposable activityLease = await _slotActivity.EnterAsync(linked.Token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                WorkerSlotLease slot = await EnsureConnectionAsync(linked.Token).ConfigureAwait(false);
                _state = "waiting-for-call";
                using IDisposable admitted = await _manager.Calls.EnterAsync(linked.Token).ConfigureAwait(false);
                _state = "running";
                TResponse result = await slot.InvokeAsync<TRequest, TResponse>(operation, request, context, _options.OperationTimeout, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                return result;
            }
            catch
            {
                // A failed evaluation must not leave its process/copies occupying the shared
                // staging budget after the caller observes failure and starts another candidate.
                using (await _connectionGate.EnterAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    if (!_lifetimeToken.IsCancellationRequested && _slot is { IsAlive: false } dead)
                        await ReleaseDeadSlotAsync(dead).ConfigureAwait(false);
                }
                throw;
            }
            finally
            {
                MarkUsed();
                if (!_disposed && _state != "intervention-required") _state = _slot is { IsAlive: true } ? "ready" : "unavailable";
            }
        }
        finally
        {
            Interlocked.Decrement(ref _busy);
            await _manager.NotifyIdleAsync(this).ConfigureAwait(false);
        }
    }
    private void MarkUsed() => Interlocked.Exchange(ref _lastUsedUtcTicks, DateTimeOffset.UtcNow.UtcTicks);

    internal async Task<bool> EvictIfIdleAsync(TimeSpan idle)
    {
        if (_disposed || Volatile.Read(ref _busy) != 0 || DateTimeOffset.UtcNow - LastUsed < idle) return false;
        using IDisposable? activityLease = _slotActivity.TryEnter();
        if (activityLease == null || _disposed || Volatile.Read(ref _busy) != 0) return false;
        using IDisposable? connectionLease = _connectionGate.TryEnter();
        // An operation could have refreshed LastUsed between the fast check and admission.
        if (connectionLease == null || _disposed || Volatile.Read(ref _busy) != 0
            || DateTimeOffset.UtcNow - LastUsed < idle || _slot is not { IsAlive: true } slot) return false;
        _watchedSlot = null;
        _lastSnapshot = slot.Snapshot;
        await slot.DisposeAsync().ConfigureAwait(false);
        _slot = null;
        _state = "idle";
        return true;
    }
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate) return new(_disposeTask ??= DisposeCoreAsync());
    }
    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        try
        {
            // Wait for any in-flight call's bounded cancellation handshake before detaching
            // the slot on a shared worker, so unload never races an active request or reply.
            using IDisposable activityLease = await _slotActivity.EnterAsync(CancellationToken.None).ConfigureAwait(false);
            using IDisposable connectionLease = await _connectionGate.EnterAsync(CancellationToken.None).ConfigureAwait(false);
            _watchedSlot = null;
            if (_slot != null)
            {
                _lastSnapshot = _slot.Snapshot;
                await _slot.DisposeAsync().ConfigureAwait(false);
                _slot = null;
            }
            _state = "stopped";
        }
        finally { _manager.Remove(this); _lifetime.Dispose(); }
    }
}
