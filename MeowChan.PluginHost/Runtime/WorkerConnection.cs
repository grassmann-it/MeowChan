using MeowChan.PluginHost.Sources.Booru;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginProtocol;
using MeowChan.PluginSdk;
using MeowChan.PluginHost.Filters;
using MeowChan.PluginHost.Secrets;
using MeowChan.Diagnostics;

namespace MeowChan.PluginHost.Runtime;

internal sealed class WorkerConnection : IAsyncDisposable
{
    private static readonly TimeSpan TemporaryMonitorInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TemporaryWatcherCoalesceDelay = TimeSpan.FromMilliseconds(100);
    private readonly Process _process;
    private readonly int _processId;
    private readonly OwnedProcessTree _processTree;
    private readonly Func<long>? _temporaryBytes;
    private readonly FilterTemporaryBudget? _sharedBudget;
    private readonly long _workspaceQuota;
    private readonly FrameCodec _codec;
    private readonly PluginWorkerOptions _options;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly ConcurrentDictionary<string, SlotBinding> _slots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Pending> _pending = new();
    private readonly ConcurrentDictionary<string, Task> _serviceTasks = new();
    private readonly Task _reader;
    private readonly Task _exitMonitor;
    private readonly Task<bool> _logs;
    private readonly Task _temporaryMonitor;
    private readonly Channel<byte> _temporaryActivity = Channel.CreateBounded<byte>(1);
    private readonly object _temporaryScanGate = new();
    private readonly List<(long Target, TaskCompletionSource Waiter)> _temporaryScanWaiters = new();
    private long _temporaryScanRequested;
    private long _temporaryScanCompleted;
    private bool _temporaryWatcherDirty;
    private bool _temporaryMonitorCompleted;
    private int _watcherFallbackPolling;
    private readonly FileSystemWatcher? _workspaceWatcher;
    private int _workspaceWatcherDisposed;
    private readonly string _workingDirectory;
    private long _observedTemporaryBytes;
    private readonly BoundedLog _log;
    private readonly IDisposable _processLease;
    private bool _supportsTagger;
    private bool _supportsVerifiedAssemblyLoad;
    private volatile bool _readFailed;
    private Exception? _failure;
    private readonly TaskCompletionSource<string?> _terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _failureCancellation = Task.CompletedTask;
    private int _disposed;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    public PluginWorkerIdentity Identity { get; }
    public PluginDescription Description { get; private set; } = null!;
    internal bool SupportsMultiplexing { get; private set; }
    public bool IsAlive
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0 || _readFailed || Volatile.Read(ref _failure) != null) return false;
            try { return !_process.HasExited; } catch (InvalidOperationException) { return false; }
        }
    }
    internal bool IsSlotAlive(string instanceId) => IsAlive && _slots.ContainsKey(instanceId);
    internal int ActiveSlotCount => _slots.Count;
    // Completes before failed calls are released. The result is a suspect slot, not proof of cause.
    internal Task<string?> Terminated => _terminated.Task;
    public PluginWorkerSnapshot Snapshot => GetSlotSnapshot(Identity);
    internal PluginWorkerSnapshot GetSlotSnapshot(PluginWorkerIdentity slotIdentity) =>
        new(slotIdentity, IsSlotAlive(slotIdentity.InstanceId) ? "ready" : "unavailable", _processId,
            (_failure as PluginWorkerException)?.Code ?? (_failure != null ? "worker-exit" : null), _failure?.Message, _log.Snapshot());

    internal (long RssBytes, long CpuMs) SampleResources()
    {
        try
        {
            _process.Refresh();
            if (IsAlive) return (_process.WorkingSet64, (long)_process.TotalProcessorTime.TotalMilliseconds);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception
            or NotSupportedException) { }
        return default;
    }

    internal static void ConfigureProcessEnvironment(IDictionary<string, string?> environment, PluginWorkerOptions options,
        long workspaceQuota, string workingDirectory, bool describeOnly)
    {
        environment.Clear();
        // Framework-dependent apphosts may need the installed runtime location.
        string dotnetRoot = "DOTNET_ROOT_" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant();
        foreach (string name in OperatingSystem.IsWindows() ? new[] { "SystemRoot", "DOTNET_ROOT", dotnetRoot } : ["DOTNET_ROOT", dotnetRoot])
            if (Environment.GetEnvironmentVariable(name) is { } value) environment[name] = value;
        if (OperatingSystem.IsWindows())
        {
            environment["TEMP"] = workingDirectory;
            environment["TMP"] = workingDirectory;
        }
        else environment["TMPDIR"] = workingDirectory;
        ApplyHeapEnvironment(environment, options);
        environment["DOTNET_GCConserveMemory"] = "7";
        environment["DOTNET_GCRetainVM"] = "0";
        environment["DOTNET_EnableDiagnostics"] = "0";
        // One-shot describe workers exit right after returning PluginDescription, so Dynamic PGO
        // instrumentation and Tier1 recompilation only burn cold-start CPU without amortizing.
        if (describeOnly) environment["DOTNET_TieredPGO"] = "0";
        environment["MEOWCHAN_WORKSPACE_BYTE_QUOTA"] = workspaceQuota.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private WorkerConnection(Process process, PluginWorkerIdentity identity, PluginWorkerOptions options,
        IPluginHostServices services, IDisposable processLease, string workingDirectory, Func<long>? temporaryBytes, FilterTemporaryBudget? sharedBudget, long workspaceQuota)
    {
        _workingDirectory = workingDirectory; _temporaryBytes = temporaryBytes; _sharedBudget = sharedBudget; _workspaceQuota = workspaceQuota;
        _processTree = new OwnedProcessTree(process);
        _process = process; _processId = process.Id; Identity = identity; _options = options; _processLease = processLease;
        _slots[identity.InstanceId] = new SlotBinding(identity, services);
        _codec = new(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
        _log = new(options.MaximumLogBytes);
        _lifetimeToken = _lifetime.Token;
        _logs = ReadLogsAsync(process.StandardError, _log, _lifetimeToken);
        _reader = ReadLoopAsync();
        _exitMonitor = MonitorExitAsync();
        _workspaceWatcher = TryStartWorkspaceWatcher(_workingDirectory);
        _temporaryMonitor = MonitorTemporaryAsync();
    }

    /// <summary>
    /// The managed heap settings a worker process starts with; runtime values are hexadecimal. The hard limit ends a
    /// runaway plugin. The generation 0 budget bounds what a worker allocates between two collections of short-lived
    /// objects: left to the runtime it follows the processor cache size, and every worker keeps that much committed.
    /// </summary>
    internal static void ApplyHeapEnvironment(IDictionary<string, string?> environment, PluginWorkerOptions options)
    {
        environment["DOTNET_GCHeapHardLimit"] = options.HeapLimitBytes.ToString("X");
        if (options.Gen0BudgetBytes > 0) environment["DOTNET_GCGen0MaxBudget"] = options.Gen0BudgetBytes.ToString("X");
    }

    public static async Task<WorkerConnection> StartAsync(PluginWorkerLaunch launch, PluginArtifact artifact,
        PluginConfiguration configuration, IPluginHostServices services, PluginWorkerOptions options,
        IDisposable processLease, CancellationToken token, bool describeOnly = false, Func<long>? temporaryBytes = null,
        FilterTemporaryBudget? sharedBudget = null, long workspaceQuota = 0,
        Func<PluginArtifact, CancellationToken, Task<PluginArtifact>>? prepareArtifact = null, Action? onRecoveryStartAttempt = null,
        Action<ProcessStartInfo>? beforeSpawn = null, Func<ProcessStartInfo, Process?>? spawnRecoveryProcess = null,
        CancellationToken recoveryStop = default)
    {
        Process? process = null;
        WorkerConnection? connection = null;
        string workingDirectory = Path.Combine(Path.GetFullPath(launch.WorkingDirectory), "worker-" + Guid.NewGuid().ToString("N"));
        bool quotaAccepted = false;
        workspaceQuota = workspaceQuota > 0 ? workspaceQuota : options.MaximumTemporaryBytes;
        try
        {
            if (prepareArtifact is not null) artifact = await prepareArtifact(artifact, token).ConfigureAwait(false);
            // Opt-in startup evidence (inert without an active diagnostic run): verify, spawn, hello, describe.
            PerformanceDiagnostics.Measurement span = PerformanceDiagnostics.Measure("plugin.worker.verify", asset: artifact.ExecutionRevision);
            Dictionary<string, string> resources = await ArtifactVerifier.VerifyAsync(artifact, token).ConfigureAwait(false);
            span.Dispose();
            token.ThrowIfCancellationRequested();
            if (sharedBudget != null && !sharedBudget.AcceptWorker(workingDirectory, workspaceQuota))
                throw new PluginWorkerException("temporary-limit", "The worker workspace quota does not fit the shared budget.");
            quotaAccepted = sharedBudget != null;
            Directory.CreateDirectory(workingDirectory);
            ProcessStartInfo start = new(Path.GetFullPath(launch.ExecutablePath))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = workingDirectory
            };
            foreach (string argument in launch.Arguments) start.ArgumentList.Add(argument);
            ConfigureProcessEnvironment(start.Environment, options, workspaceQuota, workingDirectory, describeOnly);
            token.ThrowIfCancellationRequested();
            using (PerformanceDiagnostics.Measure("plugin.worker.spawn", asset: artifact.ExecutionRevision))
            {
                onRecoveryStartAttempt?.Invoke();
                beforeSpawn?.Invoke(start);
                process = (spawnRecoveryProcess is null ? Process.Start(start) : spawnRecoveryProcess(start))
                    ?? throw new PluginWorkerException("start", "Worker process could not be started.");
            }
            if (PerformanceWorkCounters.IsSharedActive) PerformanceWorkCounters.Shared.AddPluginWorkerStart();
            // If shutdown sealed recovery just after the spawn won the lock,
            // kill and reap the owned process in the failure path, before hello.
            recoveryStop.ThrowIfCancellationRequested();
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) { }
            connection = new WorkerConnection(process, new(Guid.NewGuid().ToString("N"), artifact.ExecutionRevision, configuration.Revision), options, services, processLease, workingDirectory, temporaryBytes, sharedBudget, workspaceQuota);
            span = PerformanceDiagnostics.Measure("plugin.worker.hello", asset: artifact.ExecutionRevision);
            HelloResponse hello = await connection.InvokeAsync<HelloRequest, HelloResponse>("hello", new(ProtocolVersion.Operations), null, options.HandshakeTimeout, token).ConfigureAwait(false);
            span.Dispose();
            connection._processTree.ConfirmGroup();
            if (hello.Operations == null || hello.Operations.Length > 32 || ProtocolVersion.Operations.Any(operation => !hello.Operations.Contains(operation)))
                throw new PluginWorkerException("protocol", "Worker does not implement the required operations.");
            if (artifact.VerifyAssemblyOnLoad && !hello.Operations.Contains(ProtocolVersion.VerifiedAssemblyLoad))
                throw new PluginWorkerException("protocol", "Worker cannot load a hash-pinned adapter.");
            connection._supportsVerifiedAssemblyLoad = hello.Operations.Contains(ProtocolVersion.VerifiedAssemblyLoad);
            connection._supportsTagger = hello.Operations.Contains(ProtocolVersion.TaggerBatch);
            connection.SupportsMultiplexing = !describeOnly
                && hello.Operations.Contains(ProtocolVersion.MultiplexedSlots)
                && hello.Operations.Contains(ProtocolVersion.UnloadOperation);
            span = PerformanceDiagnostics.Measure("plugin.worker.describe", asset: artifact.ExecutionRevision);
            PluginDescription description = await connection.InvokeAsync<InitializeRequest, PluginDescription>("describe",
                new(Path.GetFullPath(artifact.AssemblyPath), resources, configuration, !describeOnly,
                    artifact.VerifyAssemblyOnLoad ? artifact.AssemblySha256 : null), null, options.HandshakeTimeout, token).ConfigureAwait(false);
            span.Dispose();
            SdkValidation.ThrowIfInvalid(SdkValidation.ValidateDescription(description));
            if (!describeOnly) SdkValidation.ThrowIfInvalid(SdkValidation.ValidateConfiguration(description, configuration));
            connection.Description = description;
            connection._slots[connection.Identity.InstanceId].Description = description;
            return connection;
        }
        catch
        {
            if (connection != null) await connection.DisposeAsync().ConfigureAwait(false);
            else
            {
                bool stopped = process == null;
                if (process != null)
                {
                    Kill(process);
                    using CancellationTokenSource exitDeadline = new(TimeSpan.FromSeconds(5));
                    try
                    {
                        await process.WaitForExitAsync(exitDeadline.Token).ConfigureAwait(false);
                        await WorkerWorkspaceQuota.WaitForGroupExitAsync(process.Id, exitDeadline.Token).ConfigureAwait(false);
                        stopped = true;
                    }
                    catch (OperationCanceledException) when (exitDeadline.IsCancellationRequested) { }
                    process.Dispose();
                }
                processLease.Dispose(); await TryDeleteWorkspaceAsync(workingDirectory).ConfigureAwait(false);
                if (quotaAccepted) sharedBudget!.CompleteWorker(workingDirectory,
                    ScanWorkspaceBytes(workingDirectory, options.MaximumTemporaryBytes), stopped && WorkspaceIsAbsent(workingDirectory));
            }
            throw;
        }
    }

    internal async Task<PluginDescription> AttachSlotAsync(PluginWorkerIdentity slotIdentity, PluginArtifact artifact,
        Dictionary<string, string> resources, PluginConfiguration configuration, IPluginHostServices services, CancellationToken token,
        Action? onPublishing = null)
    {
        if (!IsAlive || !SupportsMultiplexing)
            throw new PluginWorkerException("worker-exit", "Plugin worker is unavailable.", _failure);
        if (artifact.VerifyAssemblyOnLoad && !_supportsVerifiedAssemblyLoad)
            throw new PluginWorkerException("protocol", "Worker cannot load a hash-pinned adapter.");
        SlotBinding slot = new(slotIdentity, services);
        if (!_slots.TryAdd(slotIdentity.InstanceId, slot))
            throw new InvalidOperationException("Duplicate worker slot identity.");
        bool workerSlotAttached = false;
        try
        {
            PluginDescription description;
            using (PerformanceDiagnostics.Measure("plugin.worker.describe", asset: artifact.ExecutionRevision))
                description = await InvokeSlotAsync<InitializeRequest, PluginDescription>(slotIdentity, "describe",
                    new(Path.GetFullPath(artifact.AssemblyPath), resources, configuration, true,
                        artifact.VerifyAssemblyOnLoad ? artifact.AssemblySha256 : null), null, _options.HandshakeTimeout, token,
                    onResponse: () => workerSlotAttached = true, beforePublication: () =>
                    {
                        if (!IsAlive)
                            throw new PluginWorkerException("worker-exit", "Plugin worker is unavailable.", _failure);
                        onPublishing?.Invoke();
                    }).ConfigureAwait(false);
            SdkValidation.ThrowIfInvalid(SdkValidation.ValidateDescription(description));
            SdkValidation.ThrowIfInvalid(SdkValidation.ValidateConfiguration(description, configuration));
            slot.Description = description;
            return description;
        }
        catch
        {
            if (workerSlotAttached) await DetachSlotAsync(slotIdentity).ConfigureAwait(false);
            else _slots.TryRemove(slotIdentity.InstanceId, out _);
            throw;
        }
    }

    internal async Task DetachSlotAsync(PluginWorkerIdentity slotIdentity)
    {
        if (!SupportsMultiplexing || !_slots.ContainsKey(slotIdentity.InstanceId)) return;
        if (IsAlive)
        {
            try
            {
                UnloadSlotResponse response = await InvokeSlotAsync<UnloadSlotRequest, UnloadSlotResponse>(slotIdentity,
                    ProtocolVersion.UnloadOperation, new(), null, _options.CancellationGrace, CancellationToken.None).ConfigureAwait(false);
                if (!response.Unloaded)
                    throw new PluginWorkerException("protocol", "Invalid or closed worker protocol.");
            }
            catch (Exception exception)
            {
                // An unload may not be safe to repeat once published. If it cannot be
                // confirmed, retire the connection rather than reusing uncertain capacity.
                if (IsAlive)
                {
                    Fail(exception);
                    _processTree.Kill();
                }
            }
        }
        _slots.TryRemove(slotIdentity.InstanceId, out _);
    }

    public Task<TResponse> InvokeAsync<TRequest, TResponse>(string operation, TRequest request,
        PluginOperationContext? context, TimeSpan timeout, CancellationToken cancellationToken) =>
        InvokeSlotAsync<TRequest, TResponse>(Identity, operation, request, context, timeout, cancellationToken);

    internal async Task<TResponse> InvokeSlotAsync<TRequest, TResponse>(PluginWorkerIdentity slotIdentity, string operation,
        TRequest request, PluginOperationContext? context, TimeSpan timeout, CancellationToken cancellationToken,
        Action? onResponse = null, Action? beforePublication = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_failure != null || !_slots.TryGetValue(slotIdentity.InstanceId, out SlotBinding? slot))
            throw new PluginWorkerException("worker-exit", "Plugin worker is unavailable.", _failure);
        if (operation == ProtocolVersion.TaggerBatch && !_supportsTagger)
            throw new PluginWorkerException("capability", "The worker does not support local tagging.");
        string id = Guid.NewGuid().ToString("N");
        WireEnvelope correlation = new(ProtocolVersion.Major, "request", operation, id, slot.Identity.InstanceId,
            slot.Identity.ExecutionRevision, slot.Identity.ConfigurationRevision, context?.ResourceId, context?.Generation,
            context?.RuleRevision, context?.GrantRevision, null, WireJson.NullElement);
        WireEnvelope<TRequest> outbound = correlation.WithPayload("request", request);
        bool unloading = operation == ProtocolVersion.UnloadOperation;
        // Cleanup is required even if the writer is busy for longer than the reply
        // grace. Bound that wait separately in case the transport is genuinely stuck.
        using CancellationTokenSource deadline = new(unloading ? _options.OperationTimeout : timeout);
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token, _lifetime.Token);
        Pending pending = new(slot, correlation, context, lifetime.Token, request);
        // A typed booru operation owns exactly one booru job for all of its host HTTP
        // service calls. It lives no longer than this call and is linked to its lifetime
        // (caller cancellation, operation deadline, worker failure).
        Http.PluginHostHttp.MetadataHistory? booruOperation = context != null && IsBooruOperation(operation)
            ? Http.PluginHostHttp.MetadataHistory.BindOperation(context, lifetime.Token, TimeProvider.System) : null;
        if (!_pending.TryAdd(id, pending)) { booruOperation?.Dispose(); throw new InvalidOperationException(); }
        _temporaryActivity.Writer.TryWrite(0);
        TResponse result;
        bool callSucceeded = false;
        bool publicationStarted = false;
        bool decodingResponse = false;
        try
        {
            await _codec.TryWritePayloadAsync(outbound, publish =>
            {
                beforePublication?.Invoke();
                if (unloading) deadline.CancelAfter(timeout);
                publicationStarted = true;
                pending.Published = true;
                publish();
                return true;
            }, lifetime.Token, WireJson.PayloadSizeHint(request)).ConfigureAwait(false);
            WireEnvelope response = await pending.Completion.Task.WaitAsync(lifetime.Token).ConfigureAwait(false);
            if (response.Direction == "response") onResponse?.Invoke();
            lifetime.Token.ThrowIfCancellationRequested();
            decodingResponse = true;
            if (response.Direction == "error")
            {
                WireFailure error = WireJson.Read<WireFailure>(response.Payload);
                if (string.IsNullOrWhiteSpace(error.Code) || error.Code.Length > 256 || error.Message == null || error.Message.Length > 2048)
                    throw new InvalidDataException("Malformed worker failure payload.");
                throw new PluginWorkerException(error.Code, error.Message);
            }
            result = WireJson.Read<TResponse>(response.Payload);
            callSucceeded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || deadline.IsCancellationRequested)
        {
            // Before publication there is nothing for the worker to acknowledge. Once a
            // call starts publishing, the codec keeps cancel ordered behind its frame.
            // Unload is a control request; its owner retires the connection on timeout.
            if (publicationStarted && !unloading)
            {
                try
                {
                    using CancellationTokenSource grace = new(_options.CancellationGrace);
                    await _codec.WriteAsync(correlation with { Direction = "cancel" }, grace.Token).ConfigureAwait(false);
                    WireEnvelope ack = await pending.Completion.Task.WaitAsync(grace.Token).ConfigureAwait(false);
                    if (ack.Direction == "response") onResponse?.Invoke();
                }
                catch (Exception)
                {
                    // A missing acknowledgement identifies the interrupted call,
                    // not the slot that made the shared process unresponsive.
                    Fail(new PluginWorkerException("unresponsive", "Worker did not cooperate with cancellation."));
                    _processTree.Kill();
                }
            }
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            throw new PluginWorkerException("timeout", "Plugin operation exceeded its deadline.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            throw _failure as PluginWorkerException ?? new PluginWorkerException("stopped", "Worker call was invalidated.", _failure);
        }
        catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException or InvalidDataException)
        {
            Fail(new PluginWorkerException("protocol", exception.Message, exception), decodingResponse ? pending : null);
            _processTree.Kill();
            throw new PluginWorkerException("protocol", "Invalid or closed worker protocol.", exception);
        }
        finally
        {
            if (PerformanceWorkCounters.IsSharedActive)
                PerformanceWorkCounters.Shared.AddPluginCall(failed: !callSucceeded || Volatile.Read(ref _failure) != null);
            _pending.TryRemove(id, out _);
            // Close the job first: in-flight booru waits and transport calls of this
            // operation abort, and no later service call can reserve another send.
            booruOperation?.Dispose();
            await lifetime.CancelAsync().ConfigureAwait(false);
            if (_pending.IsEmpty && !_lifetimeToken.IsCancellationRequested)
                await FlushTemporaryCheckAsync().ConfigureAwait(false);
        }
        if (Volatile.Read(ref _failure) is Exception failure)
            throw failure as PluginWorkerException ?? new PluginWorkerException("stopped", "Worker call was invalidated.", failure);
        return result;
    }

    internal static bool IsBooruOperation(string operation) => operation is "booru.search" or "booru.post";

    private Task MonitorExitAsync() => MonitorExitCoreAsync(
        _process.WaitForExitAsync(_lifetimeToken),
        _reader,
        _options,
        TimeProvider.System,
        () =>
        {
            Fail(new PluginWorkerException("worker-exit", "Plugin worker process exited."));
            _processTree.Kill();
        },
        _lifetimeToken);

    internal static async Task MonitorExitCoreAsync(Task processExit, Task reader, PluginWorkerOptions options,
        TimeProvider time, Action onTimeout, CancellationToken token)
    {
        try
        {
            await processExit.ConfigureAwait(false);
            // Normally EOF classifies the failure (including managed heap exhaustion).
            // A descendant can keep the pipe open after the actual worker has exited.
            await reader.WaitAsync(TimeSpan.FromSeconds(options.ExitDrainGraceSeconds), time, token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            onTimeout();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _codec.ReadAsync(_lifetime.Token).ConfigureAwait(false) is WireEnvelope envelope)
            {
                if (!_slots.TryGetValue(envelope.WorkerInstance, out SlotBinding? slot)
                    || envelope.BuildRevision != slot.Identity.ExecutionRevision
                    || envelope.ConfigurationRevision != slot.Identity.ConfigurationRevision)
                    throw new InvalidDataException("Stale worker or configuration revision.");
                if (envelope.Direction == "service")
                {
                    if (envelope.ParentRequestId == null || !_pending.TryGetValue(envelope.ParentRequestId, out Pending? parent)
                        || parent.Token.IsCancellationRequested) continue;
                    if (parent.Slot.Identity.InstanceId != envelope.WorkerInstance)
                        throw new InvalidDataException("Cross-slot host service request violation.");
                    CheckCorrelation(envelope, parent.Envelope, true);
                    int activeServices = Interlocked.Increment(ref slot.ActiveServices);
                    if (activeServices > 8 || _serviceTasks.ContainsKey(envelope.RequestId))
                    {
                        Interlocked.Decrement(ref slot.ActiveServices);
                        throw new InvalidDataException("Host service request capacity or identity violation.");
                    }
                    SlotBinding serviceSlot = slot;
                    Task task = HandleServiceAsync(envelope, parent);
                    _serviceTasks[envelope.RequestId] = task;
                    _ = task.ContinueWith(_ =>
                    {
                        _serviceTasks.TryRemove(envelope.RequestId, out Task? ignored);
                        Interlocked.Decrement(ref serviceSlot.ActiveServices);
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    continue;
                }
                if (envelope.Direction is not ("response" or "error")) throw new InvalidDataException("Invalid worker response direction.");
                if (!_pending.TryGetValue(envelope.RequestId, out Pending? pending)) continue;
                if (pending.Slot.Identity.InstanceId != envelope.WorkerInstance)
                    throw new InvalidDataException("Cross-slot worker response violation.");
                CheckCorrelation(envelope, pending.Envelope, false);
                pending.Completion.TrySetResult(envelope);
            }
            if (!_lifetime.IsCancellationRequested) throw new EndOfStreamException("Worker closed its private protocol channel.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            // Stop admitting new slots while the exit code and stderr are being drained.
            _readFailed = true;
            string code = exception is FrameLimitException ? "frame-too-large" : exception is EndOfStreamException ? "worker-exit" : "protocol";
            string message = exception.Message;
            if (exception is EndOfStreamException)
            {
                try
                {
                    await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    int exitCode = _process.ExitCode;
                    message = FormattableString.Invariant($"{message} (exitCode={exitCode})");
                    bool memoryLimitReported = await _logs.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    code = ExitFailureCode(exitCode, memoryLimitReported);
                }
                catch (Exception exitFailure) when (exitFailure is TimeoutException or InvalidOperationException) { }
            }
            Fail(new PluginWorkerException(code, code == "memory-limit" ? "Worker reached its configured managed heap limit." : message, exception));
            _processTree.Kill();
        }
    }

    private static void CheckCorrelation(WireEnvelope response, WireEnvelope request, bool service)
    {
        if ((!service && (response.Operation != request.Operation || response.ParentRequestId != null))
            || response.ResourceId != request.ResourceId || response.Generation != request.Generation
            || response.RuleRevision != request.RuleRevision || response.GrantRevision != request.GrantRevision)
            throw new InvalidDataException("Worker response does not match the live request context.");
    }

    private async Task HandleServiceAsync(WireEnvelope request, Pending parent)
    {
        try
        {
            parent.Token.ThrowIfCancellationRequested();
            if (parent.Context == null) throw new InvalidDataException("Host services are unavailable during Describe and settings validation.");
            switch (request.Operation)
            {
                case "http":
                    if (parent.Envelope.Operation == ProtocolVersion.TaggerBatch)
                        throw new InvalidDataException("Local tagger batches do not have host HTTP access.");
                    PluginDescription slotDescription = parent.Slot.Description
                        ?? throw new InvalidDataException("Host services are unavailable during Describe and settings validation.");
                    HostHttpRequest http = WireJson.Read<HostHttpRequest>(request.Payload);
                    SourceDescription source = slotDescription.Sources.SingleOrDefault(item => item.SourceId == http.SourceId)
                        ?? throw new InvalidDataException("The worker requested HTTP for an undeclared source.");
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateHttpRequest(http, source));
                    if (IsBooruOperation(parent.Envelope.Operation))
                    {
                        if (!source.Capabilities.HasFlag(SourceCapabilities.PostSearch)
                            || BooruEndpointPolicy.Bind(http, source, parent.Request!) is not HostHttpRequest bound)
                        {
                            await ServiceReplyAsync<HostHttpResult>(request, BooruEndpointPolicy.OperationDenied(), parent.Token).ConfigureAwait(false);
                            break;
                        }
                        http = bound;
                    }
                    else if (source.Capabilities.HasFlag(SourceCapabilities.PostSearch))
                    {
                        await ServiceReplyAsync<HostHttpResult>(request, BooruEndpointPolicy.OperationDenied(), parent.Token).ConfigureAwait(false);
                        break;
                    }

                    // Restore only the host-owned correlated operation, never worker-supplied identity.
                    HostHttpResult result;
                    using (Http.PluginHostHttp.MetadataHistory.Resume(parent.Context))
                        result = await parent.Slot.Services.SendHttpAsync(http, parent.Context, parent.Token).ConfigureAwait(false);
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateHttpResult(http, result, source));
                    await WriteHttpServiceReplyAsync(_codec, request, result, parent.Context.BooruCall?.Account, parent.Token)
                        .ConfigureAwait(false);
                    break;
                case "image":
                    ImageReadRequest image = WireJson.Read<ImageReadRequest>(request.Payload);
                    long length = parent.Request switch
                    {
                        ImageFilterRequest filter when image.AssetToken == filter.AssetToken => filter.OriginalSize,
                        TaggerBatchRequest batch when parent.Envelope.Operation == ProtocolVersion.TaggerBatch =>
                            batch.Items.FirstOrDefault(item => item.AssetToken == image.AssetToken)?.Length
                            ?? throw new InvalidDataException("Image token does not belong to this tagger batch."),
                        _ => throw new InvalidDataException("Image access requires a matching token in the current request.")
                    };
                    SdkValidation.ThrowIfInvalid(SdkValidation.ValidateImageRead(image.AssetToken, image.Offset, image.Count, length));
                    ImageAssetChunk chunk = parent.Context.TaggerImages is { } reader
                        ? await reader.ReadImageAsync(image.AssetToken, image.Offset, image.Count, parent.Token).ConfigureAwait(false)
                        : await parent.Slot.Services.ReadImageAsync(image.AssetToken, image.Offset, image.Count, parent.Context, parent.Token).ConfigureAwait(false);
                    if (chunk.Offset != image.Offset || chunk.Bytes.Length > image.Count || chunk.Offset + chunk.Bytes.Length > length
                        || chunk.IsEnd != (chunk.Offset + chunk.Bytes.Length == length))
                        throw new InvalidDataException("Invalid image service chunk.");
                    await ServiceReplyAsync(request, chunk, parent.Token).ConfigureAwait(false);
                    break;
                default: throw new InvalidDataException("Unknown mandatory host service.");
            }
        }
        catch (OperationCanceledException) when (parent.Token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (parent.Token.IsCancellationRequested) return;
            _log.Add(parent.Context?.BooruCall?.Account is null
                ? exception.ToString()
                : "Account-bound Booru host service failed.");
            try { await _codec.WritePayloadAsync(request.WithPayload("error", new WireFailure("host-service", "The host rejected the service request.")), parent.Token).ConfigureAwait(false); }
            catch (Exception) when (_lifetime.IsCancellationRequested || parent.Token.IsCancellationRequested) { }
        }
    }

    internal static async Task WriteHttpServiceReplyAsync(FrameCodec codec, WireEnvelope request, HostHttpResult response,
        BooruAccountBinding.Operation? account, CancellationToken token)
    {
        WireEnvelope<HostHttpResult> reply = request.WithPayload("serviceResult", response);
        if (await codec.TryWritePayloadAsync(reply, account is null ? null : account.TryPublish, token, WireJson.PayloadSizeHint(response)).ConfigureAwait(false)) return;

        reply = reply with { Payload = Http.BooruHostHttp.StaleSource() };
        await codec.WritePayloadAsync(reply, token).ConfigureAwait(false);
    }

    private Task ServiceReplyAsync<T>(WireEnvelope request, T response, CancellationToken token) =>
        _codec.WritePayloadAsync(request.WithPayload("serviceResult", response), token, WireJson.PayloadSizeHint(response));

    internal static string ExitFailureCode(int exitCode, bool memoryLimitReported) =>
        exitCode == 72 && memoryLimitReported ? "memory-limit" : "worker-exit";

    internal static async Task<bool> ReadLogsAsync(TextReader stderr, BoundedLog log, CancellationToken token)
    {
        const string marker = "MEOWCHAN_WORKER_MEMORY_LIMIT";
        const int chunkSize = 2048;
        char[] buffer = new char[chunkSize + marker.Length - 1];
        int retained = 0;
        bool found = false;
        try
        {
            int count;
            while ((count = await stderr.ReadAsync(buffer.AsMemory(retained, chunkSize), token).ConfigureAwait(false)) > 0)
            {
                log.Add(new string(buffer, retained, count));
                if (found) continue;
                // Keep only a possible split marker for the next read, without logging any text twice.
                int length = retained + count;
                found = buffer.AsSpan(0, length).Contains(marker, StringComparison.Ordinal);
                retained = Math.Min(length, marker.Length - 1);
                buffer.AsSpan(length - retained, retained).CopyTo(buffer);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException) { }
        return found;
    }
    public long GetTemporaryBytes() => Interlocked.Read(ref _observedTemporaryBytes);
    private long ScanTemporaryBytes() => ScanWorkspaceBytes(_workingDirectory, _options.MaximumTemporaryBytes, _lifetimeToken);
    internal static long ScanWorkspaceBytes(string path, long maximum, CancellationToken token = default)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return maximum + 1;
        }
        catch (DirectoryNotFoundException) { return 0; }
        catch (FileNotFoundException) { return 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return maximum + 1; }
        try
        {
            long total = 0; int entries = 0;
            Stack<DirectoryInfo> directories = new();
            directories.Push(new DirectoryInfo(path));
            EnumerationOptions enumeration = new() { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false };
            while (directories.TryPop(out DirectoryInfo? directory))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    foreach (FileSystemInfo child in directory.EnumerateFileSystemInfos("*", enumeration))
                    {
                        if (++entries > 10000) return maximum + 1;
                        try
                        {
                            if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (child is DirectoryInfo folder) directories.Push(folder);
                            else if (child is FileInfo file)
                            {
                                total = checked(total + file.Length);
                                if (total > maximum) return maximum + 1;
                            }
                        }
                        catch (FileNotFoundException) { }
                        catch (DirectoryNotFoundException) { }
                    }
                }
                catch (DirectoryNotFoundException) { } // Keep bytes already observed in other directories.
            }
            return total;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OverflowException) { return maximum + 1; }
    }
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "WorkerConnection owns the returned watcher and disposes it in MonitorTemporaryAsync and DisposeCoreAsync.")]
    private FileSystemWatcher? TryStartWorkspaceWatcher(string workingDirectory)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(workingDirectory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite
            };
            watcher.Created += OnWorkspaceChanged;
            watcher.Changed += OnWorkspaceChanged;
            watcher.Deleted += OnWorkspaceChanged;
            watcher.Renamed += OnWorkspaceRenamed;
            watcher.Error += OnWorkspaceWatcherError;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or PlatformNotSupportedException or NotSupportedException or ArgumentException
            or System.ComponentModel.Win32Exception)
        {
            watcher?.Dispose();
            Volatile.Write(ref _watcherFallbackPolling, 1);
            return null;
        }
    }

    private void DisposeWorkspaceWatcher()
    {
        if (_workspaceWatcher == null || Interlocked.Exchange(ref _workspaceWatcherDisposed, 1) != 0) return;
        try { _workspaceWatcher.EnableRaisingEvents = false; } catch (Exception) { }
        _workspaceWatcher.Created -= OnWorkspaceChanged;
        _workspaceWatcher.Changed -= OnWorkspaceChanged;
        _workspaceWatcher.Deleted -= OnWorkspaceChanged;
        _workspaceWatcher.Renamed -= OnWorkspaceRenamed;
        _workspaceWatcher.Error -= OnWorkspaceWatcherError;
        _workspaceWatcher.Dispose();
    }

    private void OnWorkspaceChanged(object sender, FileSystemEventArgs e) => RequestWatcherTemporaryScan();
    private void OnWorkspaceRenamed(object sender, RenamedEventArgs e) => RequestWatcherTemporaryScan();
    private void OnWorkspaceWatcherError(object sender, ErrorEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0 || _lifetimeToken.IsCancellationRequested) return;
        bool fatal = e.GetException() is not InternalBufferOverflowException;
        if (!fatal && sender is FileSystemWatcher watcher)
        {
            try { fatal = !watcher.EnableRaisingEvents; }
            catch (ObjectDisposedException) { return; }
        }
        if (fatal) Volatile.Write(ref _watcherFallbackPolling, 1);
        RequestWatcherTemporaryScan();
    }

    private void RequestWatcherTemporaryScan()
    {
        if (Volatile.Read(ref _disposed) != 0 || _lifetimeToken.IsCancellationRequested) return;
        bool signal;
        lock (_temporaryScanGate)
        {
            if (_temporaryMonitorCompleted) return;
            signal = !_temporaryWatcherDirty;
            _temporaryWatcherDirty = true;
        }
        if (signal) _temporaryActivity.Writer.TryWrite(0);
    }

    private Task FlushTemporaryCheckAsync()
    {
        TaskCompletionSource waiter;
        lock (_temporaryScanGate)
        {
            if (_temporaryMonitorCompleted || _lifetimeToken.IsCancellationRequested) return Task.CompletedTask;
            long target = ++_temporaryScanRequested;
            waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _temporaryScanWaiters.Add((target, waiter));
        }
        _temporaryActivity.Writer.TryWrite(0);
        return waiter.Task;
    }

    private bool HasPendingTemporaryFlush()
    {
        lock (_temporaryScanGate) return _temporaryScanRequested > _temporaryScanCompleted;
    }

    private void CompleteTemporaryScanWaiters(long completedGeneration)
    {
        List<TaskCompletionSource>? completed = null;
        lock (_temporaryScanGate)
        {
            if (completedGeneration > _temporaryScanCompleted) _temporaryScanCompleted = completedGeneration;
            for (int index = _temporaryScanWaiters.Count - 1; index >= 0; index--)
            {
                if (_temporaryScanWaiters[index].Target <= _temporaryScanCompleted)
                {
                    (completed ??= new()).Add(_temporaryScanWaiters[index].Waiter);
                    _temporaryScanWaiters.RemoveAt(index);
                }
            }
        }
        if (completed != null)
            foreach (TaskCompletionSource waiter in completed)
                waiter.TrySetResult();
    }

    private void CompleteAllTemporaryScanWaiters()
    {
        List<TaskCompletionSource>? remaining = null;
        lock (_temporaryScanGate)
        {
            _temporaryMonitorCompleted = true;
            if (_temporaryScanWaiters.Count > 0)
            {
                remaining = new(_temporaryScanWaiters.Count);
                foreach ((_, TaskCompletionSource waiter) in _temporaryScanWaiters) remaining.Add(waiter);
                _temporaryScanWaiters.Clear();
            }
        }
        if (remaining != null)
            foreach (TaskCompletionSource waiter in remaining)
                waiter.TrySetResult();
    }

    private async Task<bool> WaitForActivityOrTimeoutAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await _temporaryActivity.Reader.WaitToReadAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private bool ObserveTemporaryBudget()
    {
        long ownBytes = ScanTemporaryBytes();
        Interlocked.Exchange(ref _observedTemporaryBytes, ownBytes);
        bool fits = _sharedBudget?.ObserveWorker(_workingDirectory, ownBytes) ?? true;
        long totalBytes = Math.Max(_sharedBudget?.Total ?? ownBytes, _temporaryBytes?.Invoke() ?? ownBytes);
        PerformanceDiagnostics.Record("filter.worker.temporary", fits ? "observed" : "limit", asset: Identity.InstanceId, value: ownBytes);
        if (!fits || ownBytes > _workspaceQuota || ownBytes > _options.MaximumTemporaryBytes || totalBytes > _options.MaximumTemporaryBytes)
        {
            Fail(new PluginWorkerException("temporary-limit", "The shared plugin temporary workspace budget was exceeded."));
            _processTree.Kill();
            return false;
        }
        return true;
    }

    private async Task MonitorTemporaryAsync()
    {
        try
        {
            long nextActiveTick = 0;
            while (!_lifetimeToken.IsCancellationRequested)
            {
                while (_temporaryActivity.Reader.TryRead(out _)) { }
                bool flushRequested, watcherDirty;
                lock (_temporaryScanGate)
                {
                    flushRequested = _temporaryScanRequested > _temporaryScanCompleted;
                    watcherDirty = _temporaryWatcherDirty;
                }
                if (!flushRequested && !watcherDirty)
                {
                    bool activeOrPolling = !_pending.IsEmpty || Volatile.Read(ref _watcherFallbackPolling) != 0;
                    if (!activeOrPolling)
                    {
                        nextActiveTick = 0;
                        await _temporaryActivity.Reader.WaitToReadAsync(_lifetimeToken).ConfigureAwait(false);
                        continue;
                    }
                    long now = Environment.TickCount64;
                    if (nextActiveTick == 0) nextActiveTick = now + (long)TemporaryMonitorInterval.TotalMilliseconds;
                    long remainingMs = nextActiveTick - now;
                    if (remainingMs > 0)
                    {
                        bool signaled = await WaitForActivityOrTimeoutAsync(TimeSpan.FromMilliseconds(remainingMs), _lifetimeToken).ConfigureAwait(false);
                        if (signaled) continue;
                    }
                    nextActiveTick = 0;
                    if (_pending.IsEmpty && Volatile.Read(ref _watcherFallbackPolling) == 0) continue;
                }
                else if (!flushRequested && watcherDirty)
                {
                    // Coalesce bursts of filesystem events without delaying an explicit post-call flush.
                    long deadline = Environment.TickCount64 + (long)TemporaryWatcherCoalesceDelay.TotalMilliseconds;
                    while (true)
                    {
                        while (_temporaryActivity.Reader.TryRead(out _)) { }
                        if (HasPendingTemporaryFlush()) break;
                        long remainingMs = deadline - Environment.TickCount64;
                        if (remainingMs <= 0) break;
                        await WaitForActivityOrTimeoutAsync(TimeSpan.FromMilliseconds(remainingMs), _lifetimeToken).ConfigureAwait(false);
                    }
                }

                long snapshot;
                lock (_temporaryScanGate)
                {
                    snapshot = _temporaryScanRequested;
                    _temporaryWatcherDirty = false;
                }
                nextActiveTick = 0;

                bool ok = ObserveTemporaryBudget();
                CompleteTemporaryScanWaiters(snapshot);
                if (!ok) return;
            }
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Fail(new PluginWorkerException("temporary-budget", "The worker temporary workspace budget could not be monitored.", exception));
            _processTree.Kill();
        }
        finally
        {
            DisposeWorkspaceWatcher();
            CompleteAllTemporaryScanWaiters();
        }
    }
    private static bool WorkspaceIsAbsent(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
    private static async Task TryDeleteWorkspaceAsync(string path)
    {
        // Windows can signal process/job exit just before the kernel releases
        // the child's current-directory/file handles. Retry only this owned
        // worker directory, after tree termination, within a fixed bound.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!OperatingSystem.IsWindows()) return;
            await Task.Delay(25).ConfigureAwait(false);
        }
    }
    private void Fail(Exception exception, Pending? correlatedCall = null)
    {
        if (Interlocked.CompareExchange(ref _failure, exception, null) != null) return;
        string? suspect = null;
        if (SupportsMultiplexing)
        {
            // A correlated reply may already have completed its pending task. Never
            // infer a protocol fault from a different call that happens to be waiting.
            if (correlatedCall == null && exception is PluginWorkerException { Code: "worker-exit" or "memory-limit" })
            {
                Pending[] active = _pending.Values.Where(call => call.Published && !call.Completion.Task.IsCompleted).ToArray();
                if (active.Length == 1) correlatedCall = active[0];
            }
            if (correlatedCall is { Published: true } call
                && call.Envelope.Operation is not ("hello" or "describe" or ProtocolVersion.UnloadOperation))
                suspect = call.Slot.Identity.InstanceId;
        }
        foreach (Pending pending in _pending.Values) pending.Completion.TrySetException(exception);
        // A failed process invalidates every counter-request immediately, even if the
        // caller has not disposed/retried the client yet.
        _failureCancellation = _lifetime.CancelAsync();
        _terminated.TrySetResult(suspect);
    }
    private static void Kill(Process process)
    {
        try { ProcessGroup.KillWorkerGroup(process.Id); if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
    public ValueTask DisposeAsync()
    {
        lock (_disposeGate) return new(_disposeTask ??= DisposeCoreAsync());
    }
    private async Task DisposeCoreAsync()
    {
        Volatile.Write(ref _disposed, 1);
        bool stopped = false;
        try
        {
            Fail(new PluginWorkerException("stopped", "Plugin worker was stopped."));
            await _lifetime.CancelAsync().ConfigureAwait(false);
            await _failureCancellation.ConfigureAwait(false);
            _processTree.Kill();
            using CancellationTokenSource exitDeadline = new(TimeSpan.FromSeconds(5));
            try
            {
                await _processTree.WaitForExitAsync(exitDeadline.Token).ConfigureAwait(false);
                await WorkerWorkspaceQuota.WaitForGroupExitAsync(_processId, exitDeadline.Token).ConfigureAwait(false);
                stopped = true;
            }
            catch (OperationCanceledException) when (exitDeadline.IsCancellationRequested) { }
            using CancellationTokenSource drainDeadline = new(TimeSpan.FromSeconds(5));
            // The reader registers a service only after its async handler yields.
            // Stop/drain that producer before snapshotting the service tasks;
            // otherwise a host callback can start during the snapshot and outlive
            // completed disposal. Both phases share the original bounded budget.
            try { await Task.WhenAll(_reader, _exitMonitor, _logs, _temporaryMonitor).WaitAsync(drainDeadline.Token).ConfigureAwait(false); } catch (Exception) { }
            try { await Task.WhenAll(_serviceTasks.Values).WaitAsync(drainDeadline.Token).ConfigureAwait(false); } catch (Exception) { }
        }
        finally
        {
            DisposeWorkspaceWatcher();
            // In particular, a failed native job query must still release handles and
            // admission before propagating its diagnostic to the owner.
            _processTree.Dispose(); _process.Dispose(); _codec.Dispose(); _lifetime.Dispose(); _processLease.Dispose(); await TryDeleteWorkspaceAsync(_workingDirectory).ConfigureAwait(false);
            long remaining = ScanWorkspaceBytes(_workingDirectory, _options.MaximumTemporaryBytes);
            Interlocked.Exchange(ref _observedTemporaryBytes, remaining);
            _sharedBudget?.CompleteWorker(_workingDirectory, remaining, stopped && WorkspaceIsAbsent(_workingDirectory));
        }
    }
    private sealed class SlotBinding(PluginWorkerIdentity identity, IPluginHostServices services)
    {
        public PluginWorkerIdentity Identity { get; } = identity;
        public IPluginHostServices Services { get; } = services;
        public PluginDescription? Description { get; set; }
        public int ActiveServices;
    }

    private sealed record Pending(SlotBinding Slot, WireEnvelope Envelope, PluginOperationContext? Context, CancellationToken Token, object? Request)
    {
        public TaskCompletionSource<WireEnvelope> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Published;
    }
}

internal sealed class WorkerSlotLease(WorkerConnection connection, PluginWorkerIdentity identity,
    PluginDescription description, Func<WorkerConnection, PluginWorkerIdentity, Task> releaseAsync,
    string? sharingGroup = null, int slotCapacity = 1) : IAsyncDisposable
{
    private int _disposed;
    private Task? _disposeTask;
    private readonly object _gate = new();
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public WorkerConnection Connection { get; } = connection;
    public PluginWorkerIdentity Identity { get; } = identity;
    public PluginDescription Description { get; } = description;
    public bool IsAlive => Volatile.Read(ref _disposed) == 0 && Connection.IsSlotAlive(Identity.InstanceId);
    internal Task Released => _released.Task;
    public PluginWorkerSnapshot Snapshot => Connection.GetSlotSnapshot(Identity) with
    {
        SharingGroup = sharingGroup,
        SlotCapacity = slotCapacity
    };
    public long GetTemporaryBytes() => Connection.GetTemporaryBytes();
    public Task<TResponse> InvokeAsync<TRequest, TResponse>(string operation, TRequest request,
        PluginOperationContext? context, TimeSpan timeout, CancellationToken cancellationToken) =>
        Connection.InvokeSlotAsync<TRequest, TResponse>(Identity, operation, request, context, timeout, cancellationToken);

    public ValueTask DisposeAsync()
    {
        lock (_gate) return new(_disposeTask ??= DisposeCoreAsync());
    }

    private Task DisposeCoreAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return Task.CompletedTask;
        _released.TrySetResult();
        return releaseAsync(Connection, Identity);
    }
}
