using System.Diagnostics;
using MeowChan.Diagnostics;
using MeowChan.Storage;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;
using MeowChan.PluginHost.Filters;

namespace MeowChan.PluginHost.Runtime;

/// <summary>One owner per host session for production/test processes and fair bounded calls.</summary>
public sealed class PluginWorkerManager : IAsyncDisposable
{
    private readonly PluginWorkerOptions _options;
    internal PluginWorkerOptions Options => _options;
    internal FilterTemporaryBudget TemporaryBudget { get; }
    private readonly AsyncAdmission _temporaryInventoryGate;
    private readonly HashSet<string> _inventoriedRoots = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly AsyncAdmission _production;
    private readonly AsyncAdmission _tests;
    private readonly AsyncAdmission _starts;
    internal readonly AsyncAdmission Calls;
    internal readonly AsyncAdmission OutstandingCalls;
    private readonly object _sync = new();
    private readonly HashSet<PluginWorkerClient> _clients = new();
    private readonly List<SharedHostEntry> _sharedHosts = new();
    private readonly Dictionary<(string Group, string Revision), Queue<DateTimeOffset>> _sharedCrashes = new();
    private readonly HashSet<(string Group, string Revision)> _crashIsolated = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationTokenSource _recoveryStop = new();
    private readonly Task _eviction;
    private bool _disposed;
    private Task? _disposeTask;
    private Task? _recoveryStopped;
    internal CancellationToken RecoveryToken { get; }

    internal Func<IntegrityReadMeter.Scope>? MeasureRecoveryReads { get; init; }
    internal Func<PluginArtifact, CancellationToken, Task<PluginArtifact>>? PrepareArtifactForStartAsync { get; init; }
    internal Action<ProcessStartInfo>? BeforeWorkerProcessSpawn { get; init; }
    internal event Action<PluginWorkerClient>? ProductionRecoveryChanged;

    internal void NotifyRecoveryChanged(PluginWorkerClient client)
    {
        if (client.IsTestWorker || RecoveryToken.IsCancellationRequested || ProductionRecoveryChanged is not { } changed) return;
        try { changed(client); }
        catch (Exception) { /* Presentation is observational and cannot change the worker's recovery outcome. */ }
    }

    public PluginWorkerManager(PluginWorkerOptions? options = null)
    {
        _options = options ?? new();
        ValidateOptions(_options);
        RecoveryToken = _recoveryStop.Token;
        TemporaryBudget = new(_options.MaximumTemporaryBytes);
        _production = new(_options.MaximumProductionWorkers, _options.MaximumQueuedCalls);
        _tests = new(_options.MaximumTestWorkers, _options.MaximumQueuedCalls);
        _starts = new(_options.MaximumConcurrentStarts, _options.MaximumQueuedCalls);
        _temporaryInventoryGate = new(1, _options.MaximumConcurrentStarts);
        Calls = new(_options.MaximumConcurrentCalls, _options.MaximumQueuedCalls);
        OutstandingCalls = new(_options.MaximumConcurrentCalls + _options.MaximumQueuedCalls, 0);
        _eviction = EvictLoopAsync();
    }

    public async Task<IPluginWorkerClient> StartAsync(PluginWorkerLaunch launch, PluginArtifact artifact,
        PluginConfiguration configuration, IPluginHostServices services, bool testWorker = false,
        CancellationToken cancellationToken = default, bool filterWorker = false, string? sharingGroup = null)
    {
        string? effectiveGroup = !testWorker && !filterWorker && !string.IsNullOrWhiteSpace(sharingGroup)
            && _options.MaximumSharedPluginsPerWorker > 1 ? sharingGroup : null;
        PluginWorkerClient client;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_clients.Count >= _options.MaximumQueuedCalls + _options.MaximumProductionWorkers * _options.MaximumSharedPluginsPerWorker + _options.MaximumTestWorkers)
                throw new PluginWorkerException("capacity", "The number of registered worker revisions is bounded.");
            client = new(this, launch, artifact, configuration, services, _options with { HeapLimitBytes = filterWorker ? _options.FilterHeapLimitBytes : _options.SourceHeapLimitBytes }, testWorker, _shutdown.Token, effectiveGroup);
            _clients.Add(client);
        }
        try { await client.InitializeAsync(cancellationToken).ConfigureAwait(false); return client; }
        catch { await client.DisposeAsync().ConfigureAwait(false); throw; }
    }

    public async Task<PluginDescription> DescribeAsync(PluginWorkerLaunch launch, PluginArtifact artifact,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        // Opt-in startup evidence (inert without an active diagnostic run): admission, inventory, start, stop.
        PerformanceDiagnostics.Measurement span = PerformanceDiagnostics.Measure("plugin.describe.admission", asset: artifact.ExecutionRevision);
        using IDisposable process = await _tests.EnterAsync(lifetime.Token).ConfigureAwait(false);
        using IDisposable starting = await _starts.EnterAsync(lifetime.Token).ConfigureAwait(false);
        span.Dispose();
        PluginConfiguration configuration = new("describe", new("1", []), new Dictionary<string, SettingsSnapshot>());
        using (PerformanceDiagnostics.Measure("plugin.describe.inventory", asset: artifact.ExecutionRevision))
            await InventoryTemporaryRootAsync(launch.WorkingDirectory, lifetime.Token).ConfigureAwait(false);
        WorkerConnection connection;
        using (PerformanceDiagnostics.Measure("plugin.describe.start", asset: artifact.ExecutionRevision))
            connection = await WorkerConnection.StartAsync(launch, artifact, configuration,
                NoHostServices.Instance, _options, process, lifetime.Token, describeOnly: true, sharedBudget: TemporaryBudget, workspaceQuota: WorkspaceQuota,
                prepareArtifact: PrepareArtifactForStartAsync).ConfigureAwait(false);
        try { return connection.Description; }
        finally
        {
            using (PerformanceDiagnostics.Measure("plugin.describe.stop", asset: artifact.ExecutionRevision))
                await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    public long GetTemporaryBytes() => TemporaryBudget.ObservedWorkerBytes;
    private long TemporaryBytesWithExternal()
    {
        long workers = GetTemporaryBytes(), external = Math.Max(0, _options.ExternalTemporaryBytes?.Invoke() ?? 0);
        return external > long.MaxValue - workers ? long.MaxValue : workers + external;
    }
    private long WorkspaceQuota => _options.WorkspaceByteQuota ?? Math.Max(1,
        Math.Min(64L * 1024 * 1024, TemporaryBudget.LimitBytes / (_options.MaximumProductionWorkers + _options.MaximumTestWorkers)));

    internal async Task InventoryTemporaryRootAsync(string directory, CancellationToken token)
    {
        string root = Path.GetFullPath(directory);
        using IDisposable inventory = await _temporaryInventoryGate.EnterAsync(token).ConfigureAwait(false);
        if (!_inventoriedRoots.Contains(root))
        {
            // Pre-existing workspaces have no live client to report them. Preserve
            // them and charge the bounded initial inventory for this manager's life.
            long bytes = WorkerConnection.ScanWorkspaceBytes(root, _options.MaximumTemporaryBytes, token);
            TemporaryBudget.ObserveWorker(root, bytes);
            _inventoriedRoots.Add(root);
        }
        if (!TemporaryBudget.Fits()) throw new PluginWorkerException("temporary-limit", "Existing worker temporary data exceeds the shared budget.");
    }

    public IReadOnlyList<PluginWorkerSnapshot> GetSnapshots()
    {
        lock (_sync) return _clients.Select(client => client.Snapshot).ToArray();
    }

    internal bool IsCrashIsolated(string group, string revision)
    {
        lock (_sync) return _crashIsolated.Contains((group, revision));
    }

    internal void RecordSharedCrash(string group, string revision)
    {
        lock (_sync)
        {
            var key = (group, revision);
            if (_disposed || _crashIsolated.Contains(key)) return;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            TimeSpan window = TimeSpan.FromMinutes(_options.RestartWindowMinutes);
            foreach (var (candidate, crashes) in _sharedCrashes)
            {
                while (crashes.TryPeek(out DateTimeOffset first) && now - first > window) crashes.Dequeue();
                if (crashes.Count == 0) _sharedCrashes.Remove(candidate);
            }
            if (!_sharedCrashes.TryGetValue(key, out var history)) _sharedCrashes.Add(key, history = new());
            history.Enqueue(now);
            if (history.Count < _options.SharedCrashIsolationThreshold) return;
            _sharedCrashes.Remove(key);
            _crashIsolated.Add(key);
        }
    }

    internal (long RssBytes, long CpuMs) SampleResources()
    {
        PluginWorkerClient[] clients;
        lock (_sync) clients = _clients.ToArray();
        HashSet<WorkerConnection> seen = new(ReferenceEqualityComparer.Instance);
        long rss = 0, cpu = 0;
        foreach (PluginWorkerClient client in clients)
        {
            if (client.CurrentConnection is not { } connection || !seen.Add(connection)) continue;
            var sample = connection.SampleResources();
            rss += sample.RssBytes;
            cpu += sample.CpuMs;
        }
        return (rss, cpu);
    }

    internal PluginWorkerResourceSample SampleDetailedResources()
    {
        PluginWorkerClient[] clients;
        lock (_sync) clients = _clients.ToArray();
        HashSet<WorkerConnection> seen = new(ReferenceEqualityComparer.Instance);
        int liveProcesses = 0, activeSlots = 0;
        long rss = 0, cpu = 0;
        foreach (PluginWorkerClient client in clients)
        {
            if (client.CurrentConnection is not { } connection || !seen.Add(connection)) continue;
            var sample = connection.SampleResources();
            if (!connection.IsAlive) continue;
            liveProcesses++;
            activeSlots += connection.ActiveSlotCount;
            rss += sample.RssBytes;
            cpu += sample.CpuMs;
        }
        return new(liveProcesses, activeSlots, rss, cpu, GetTemporaryBytes());
    }

    internal async Task<WorkerSlotLease> StartSlotAsync(PluginWorkerClient owner, PluginWorkerLaunch launch,
        PluginArtifact artifact, PluginConfiguration configuration, IPluginHostServices services,
        PluginWorkerOptions options, bool testWorker, string? sharingGroup, Action? onRecoveryStartAttempt, CancellationToken token,
        bool onlyIfCapacityAvailable = false)
    {
        if (sharingGroup is null || testWorker || options.MaximumSharedPluginsPerWorker <= 1)
            return await StartDedicatedSlotAsync(owner, launch, artifact, configuration, services, options, testWorker,
                onRecoveryStartAttempt, token, onlyIfCapacityAvailable).ConfigureAwait(false);

        SharedHostKey key = new(sharingGroup, Path.GetFullPath(launch.ExecutablePath),
            string.Join('\u001f', launch.Arguments), Path.GetFullPath(launch.WorkingDirectory), options.HeapLimitBytes);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            SharedHostEntry entry;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                entry = _sharedHosts.FirstOrDefault(candidate => !candidate.Retired && candidate.Key == key
                        && candidate.ReservedSlots < options.MaximumSharedPluginsPerWorker
                        && (candidate.Connection == null || candidate.Connection is { IsAlive: true, SupportsMultiplexing: true }))
                    ?? CreateSharedHostEntry(key);
                entry.ReservedSlots++;
            }

            bool attached = false;
            try
            {
                using IDisposable gateLease = await entry.Gate.EnterAsync(token).ConfigureAwait(false);
                if (entry.Retired || entry.Connection is { IsAlive: false })
                {
                    WorkerConnection? dead = null;
                    lock (_sync)
                    {
                        if (entry.Connection is { IsAlive: false } && entry.ActiveSlots <= 0)
                        {
                            dead = entry.Connection;
                            entry.Connection = null;
                        }
                        entry.Retired = true;
                        _sharedHosts.Remove(entry);
                    }
                    if (dead != null) await dead.DisposeAsync().ConfigureAwait(false);
                    continue;
                }

                if (entry.Connection is { IsAlive: true, SupportsMultiplexing: true } existing)
                {
                    PluginArtifact prepared = PrepareArtifactForStartAsync is not null
                        ? await PrepareArtifactForStartAsync(artifact, token).ConfigureAwait(false) : artifact;
                    Dictionary<string, string> resources;
                    using (PerformanceDiagnostics.Measure("plugin.worker.verify", asset: prepared.ExecutionRevision))
                        resources = await ArtifactVerifier.VerifyAsync(prepared, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    PluginWorkerIdentity slotIdentity = new(Guid.NewGuid().ToString("N"), prepared.ExecutionRevision, configuration.Revision);
                    bool attemptedAttach = false;
                    PluginDescription description;
                    try
                    {
                        description = await existing.AttachSlotAsync(slotIdentity, prepared, resources, configuration, services, token, () =>
                        {
                            onRecoveryStartAttempt?.Invoke();
                            attemptedAttach = true;
                        }).ConfigureAwait(false);
                    }
                    catch (PluginWorkerException) when (!attemptedAttach && !existing.IsAlive && !token.IsCancellationRequested)
                    {
                        // The selected host stopped before this attach reached the wire.
                        // Look for capacity again without replaying work or spending a restart.
                        continue;
                    }
                    lock (_sync) entry.ActiveSlots++;
                    attached = true;
                    return new WorkerSlotLease(existing, slotIdentity, description, (conn, id) => ReleaseSharedSlotAsync(entry, conn, id),
                        sharingGroup, options.MaximumSharedPluginsPerWorker);
                }

                WorkerConnection? started = null;
                try
                {
#pragma warning disable CA2000 // The returned slot lease takes ownership; finally disposes connections that never reach a lease.
                    started = await StartConnectionAsync(owner, launch, artifact, configuration, services, options, testWorker: false, onRecoveryStartAttempt, token).ConfigureAwait(false);
#pragma warning restore CA2000
                    if (!started.SupportsMultiplexing)
                    {
                        lock (_sync) { entry.Retired = true; _sharedHosts.Remove(entry); }
                        WorkerSlotLease dedicated = new(started, started.Identity, started.Description,
                            static (conn, _) => conn.DisposeAsync().AsTask());
                        started = null;
                        return dedicated;
                    }
                    lock (_sync)
                    {
                        WorkerSlotLease shared = new(started, started.Identity, started.Description,
                            (conn, id) => ReleaseSharedSlotAsync(entry, conn, id), sharingGroup, options.MaximumSharedPluginsPerWorker);
                        entry.Connection = started;
                        entry.ActiveSlots = 1;
                        started = null;
                        attached = true;
                        return shared;
                    }
                }
                finally
                {
                    if (started is not null) await started.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                if (!attached)
                {
                    lock (_sync)
                    {
                        entry.ReservedSlots--;
                        if (entry.ReservedSlots <= 0 && entry.ActiveSlots <= 0 && entry.Connection == null)
                        {
                            entry.Retired = true;
                            _sharedHosts.Remove(entry);
                        }
                    }
                }
            }
        }

        return await StartDedicatedSlotAsync(owner, launch, artifact, configuration, services, options, testWorker: false, onRecoveryStartAttempt, token).ConfigureAwait(false);
    }

    private async Task<WorkerSlotLease> StartDedicatedSlotAsync(PluginWorkerClient owner, PluginWorkerLaunch launch,
        PluginArtifact artifact, PluginConfiguration configuration, IPluginHostServices services,
        PluginWorkerOptions options, bool testWorker, Action? onRecoveryStartAttempt, CancellationToken token,
        bool onlyIfCapacityAvailable = false)
    {
        WorkerConnection? connection = null;
        try
        {
#pragma warning disable CA2000 // The returned slot lease disposes the connection; finally handles failed transfers.
            connection = await StartConnectionAsync(owner, launch, artifact, configuration, services, options, testWorker,
                onRecoveryStartAttempt, token, onlyIfCapacityAvailable).ConfigureAwait(false);
#pragma warning restore CA2000
            WorkerSlotLease slot = new(connection, connection.Identity, connection.Description,
                static (conn, _) => conn.DisposeAsync().AsTask());
            connection = null;
            return slot;
        }
        finally
        {
            if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private SharedHostEntry CreateSharedHostEntry(SharedHostKey key)
    {
        SharedHostEntry created = new(key);
        _sharedHosts.Add(created);
        return created;
    }

    private async Task ReleaseSharedSlotAsync(SharedHostEntry entry, WorkerConnection connection, PluginWorkerIdentity slotIdentity)
    {
        using IDisposable gateLease = await entry.Gate.EnterAsync(CancellationToken.None).ConfigureAwait(false);
        bool detachSlot;
        lock (_sync) detachSlot = entry.ActiveSlots > 1 && connection.IsAlive;
        // Keep both counts charged while the slot still occupies the worker. The
        // last slot does not need an unload since the entire process is retired.
        if (detachSlot) await connection.DetachSlotAsync(slotIdentity).ConfigureAwait(false);

        bool disposeProcess;
        lock (_sync)
        {
            entry.ActiveSlots--;
            entry.ReservedSlots--;
            disposeProcess = entry.ActiveSlots <= 0 || !connection.IsAlive;
            if (disposeProcess)
            {
                entry.Retired = true;
                _sharedHosts.Remove(entry);
                if (ReferenceEquals(entry.Connection, connection)) entry.Connection = null;
            }
        }
        if (disposeProcess) await connection.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<WorkerConnection> StartConnectionAsync(PluginWorkerClient owner, PluginWorkerLaunch launch,
        PluginArtifact artifact, PluginConfiguration configuration, IPluginHostServices services,
        PluginWorkerOptions options, bool testWorker, Action? onRecoveryStartAttempt, CancellationToken token,
        bool onlyIfCapacityAvailable = false)
    {
        AsyncAdmission admission = testWorker ? _tests : _production;
        token.ThrowIfCancellationRequested();
        // An isolated background restart must not queue: even merely joining the
        // queue lets NotifyIdleAsync evict a healthy slot on its behalf.
#pragma warning disable CA2000 // StartAsync takes the admission on success; the catch releases it on failure.
        IDisposable process = onlyIfCapacityAvailable
            ? admission.TryEnter() ?? throw new PluginWorkerException("capacity", "Plugin worker is unavailable.")
            : await AdmitProcessAsync(owner, testWorker, admission, token).ConfigureAwait(false);
#pragma warning restore CA2000
        try
        {
            using IDisposable starting = await _starts.EnterAsync(token).ConfigureAwait(false);
            await InventoryTemporaryRootAsync(launch.WorkingDirectory, token).ConfigureAwait(false);
            return await WorkerConnection.StartAsync(launch, artifact, configuration, services, options, process, token,
                temporaryBytes: TemporaryBytesWithExternal, sharedBudget: TemporaryBudget, workspaceQuota: WorkspaceQuota,
                prepareArtifact: PrepareArtifactForStartAsync, onRecoveryStartAttempt: onRecoveryStartAttempt,
                beforeSpawn: BeforeWorkerProcessSpawn,
                spawnRecoveryProcess: onRecoveryStartAttempt is null ? null : start => SpawnRecoveryProcess(start, token),
                recoveryStop: onRecoveryStartAttempt is null ? default : RecoveryToken).ConfigureAwait(false);
        }
        catch { process.Dispose(); throw; }
    }

    private Process? SpawnRecoveryProcess(ProcessStartInfo start, CancellationToken token)
    {
        // StopAutomaticRestartsAsync uses the same lock. No workspace setup or
        // handshake under this lock: only the last checks and the OS spawn.
        lock (_sync)
        {
            RecoveryToken.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            return Process.Start(start);
        }
    }

    private async Task<IDisposable> AdmitProcessAsync(PluginWorkerClient owner, bool testWorker, AsyncAdmission admission, CancellationToken token)
    {
        // Evict an idle revision when a different plugin needs capacity. Busy workers retain
        // their leases. Serial calls enqueue only once at the global FIFO, so one source
        // cannot flood the front of the shared call queue.
        PluginWorkerClient[] idle;
        lock (_sync) idle = _clients.Where(client => !ReferenceEquals(client, owner) && client.IsTestWorker == testWorker)
            .OrderBy(client => client.LastUsed).ToArray();
        Task<IDisposable> admitted = admission.EnterAsync(token);
        if (!admitted.IsCompleted)
            foreach (PluginWorkerClient candidate in idle)
            {
                await candidate.EvictIfIdleAsync(TimeSpan.Zero).ConfigureAwait(false);
                if (admitted.IsCompleted) break;
            }
        return await admitted.ConfigureAwait(false);
    }
    internal async Task NotifyIdleAsync(PluginWorkerClient client)
    {
        if ((client.IsTestWorker ? _tests : _production).HasWaiters)
            await client.EvictIfIdleAsync(TimeSpan.Zero).ConfigureAwait(false);
    }
    internal void Remove(PluginWorkerClient client) { lock (_sync) _clients.Remove(client); }
    // The desktop seals recovery before draining accepted operations on still-live workers.
    internal Task StopAutomaticRestartsAsync()
    {
        lock (_sync) return _recoveryStopped ??= _recoveryStop.CancelAsync();
    }

    private async Task EvictLoopAsync()
    {
        try
        {
            TimeSpan interval = TimeSpan.FromMilliseconds(Math.Clamp(_options.IdleTimeout.TotalMilliseconds / 2, 100, 30000));
            using PeriodicTimer timer = new(interval);
            while (await timer.WaitForNextTickAsync(_shutdown.Token).ConfigureAwait(false))
            {
                PluginWorkerClient[] clients;
                lock (_sync) clients = _clients.ToArray();
                foreach (PluginWorkerClient client in clients) await client.EvictIfIdleAsync(_options.IdleTimeout).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }
    public ValueTask DisposeAsync()
    {
        lock (_sync) return new(_disposeTask ??= DisposeCoreAsync());
    }
    private async Task DisposeCoreAsync()
    {
        PluginWorkerClient[] clients;
        lock (_sync) { if (_disposed) return; _disposed = true; clients = _clients.ToArray(); }
        Task recoveryStopped = StopAutomaticRestartsAsync();
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(clients.Select(async client => await client.DisposeAsync().ConfigureAwait(false))).ConfigureAwait(false);
        await recoveryStopped.ConfigureAwait(false);
        await _eviction.ConfigureAwait(false);
        _shutdown.Dispose();
        _recoveryStop.Dispose();
    }
    private static void ValidateOptions(PluginWorkerOptions options)
    {
        if (options.MaximumProductionWorkers is < 1 or > 8 || options.MaximumTestWorkers is < 1 or > 2
            || options.MaximumSharedPluginsPerWorker is < PluginWorkerOptions.SharedPluginsPerWorkerMinimum or > PluginWorkerOptions.SharedPluginsPerWorkerMaximum
            || options.MaximumConcurrentStarts is < 1 or > 4 || options.MaximumConcurrentCalls is < 1 or > 8
            || options.MaximumQueuedCalls is < 1 or > 1024 || options.MaximumLogBytes is < 1024 or > 1024 * 1024
            || options.HeapLimitBytes < 64L * 1024 * 1024 || options.HeapLimitBytes > 2L * 1024 * 1024 * 1024
            || options.SourceHeapLimitBytes < 128L * 1024 * 1024 || options.SourceHeapLimitBytes > 1024L * 1024 * 1024
            || options.FilterHeapLimitBytes < 256L * 1024 * 1024 || options.FilterHeapLimitBytes > 2048L * 1024 * 1024
            || options.Gen0BudgetBytes < PluginWorkerOptions.Gen0BudgetMiBMinimum * 1024L * 1024
            || options.Gen0BudgetBytes > PluginWorkerOptions.Gen0BudgetMiBMaximum * 1024L * 1024
            || options.WorkspaceByteQuota is < 1 or > 2L * 1024 * 1024 * 1024
            || options.MaximumTemporaryBytes < 1 || options.MaximumTemporaryBytes > 2L * 1024 * 1024 * 1024
            || options.MaximumAutomaticRestarts is < PluginWorkerOptions.AutomaticRestartsMinimum or > PluginWorkerOptions.AutomaticRestartsMaximum
            || options.MaximumConsecutiveFailedStarts is < PluginWorkerOptions.ConsecutiveFailedStartsMinimum or > PluginWorkerOptions.ConsecutiveFailedStartsMaximum
            || options.RestartWindowMinutes is < PluginWorkerOptions.RestartWindowMinutesMinimum or > PluginWorkerOptions.RestartWindowMinutesMaximum
            || options.SharedCrashIsolationThreshold is < PluginWorkerOptions.SharedCrashIsolationThresholdMinimum or > PluginWorkerOptions.SharedCrashIsolationThresholdMaximum
            || options.ExitDrainGraceSeconds is < PluginWorkerOptions.ExitDrainGraceSecondsMinimum or > PluginWorkerOptions.ExitDrainGraceSecondsMaximum
            || options.HandshakeTimeout <= TimeSpan.Zero || options.OperationTimeout <= TimeSpan.Zero
            || options.CancellationGrace <= TimeSpan.Zero || options.IdleTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid or unbounded plugin runtime limits.");
    }
    private sealed record SharedHostKey(string Group, string ExecutablePath, string Arguments, string WorkingDirectory, long HeapLimitBytes);
    private sealed class SharedHostEntry(SharedHostKey key)
    {
        public SharedHostKey Key { get; } = key;
        public AsyncAdmission Gate { get; } = new(1, int.MaxValue);
        public WorkerConnection? Connection;
        public int ReservedSlots;
        public int ActiveSlots;
        public bool Retired;
    }

    private sealed class NoHostServices : IPluginHostServices
    {
        public static readonly NoHostServices Instance = new();
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Describe does not access host services.");
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Describe does not access host services.");
    }
}

/// <summary>Snapshot of live plugin worker processes, active slots and resource consumption for minute diagnostics.</summary>
internal readonly record struct PluginWorkerResourceSample(int LiveProcesses, int ActiveSlots,
    long RssBytes, long CpuMs, long TemporaryBytes);

/// <summary>Convenience entrypoints share one process/call budget. Session owners may instead own a manager.</summary>
public static class PluginWorkerFactory
{
    private static readonly PluginWorkerManager Shared = new();
    public static Task<IPluginWorkerClient> StartAsync(PluginWorkerLaunch launch, PluginArtifact artifact,
        PluginConfiguration configuration, IPluginHostServices services, bool testWorker = false,
        CancellationToken cancellationToken = default, bool filterWorker = false, string? sharingGroup = null) =>
        Shared.StartAsync(launch, artifact, configuration, services, testWorker, cancellationToken, filterWorker, sharingGroup);
    public static Task<PluginDescription> DescribeAsync(PluginWorkerLaunch launch, PluginArtifact artifact,
        CancellationToken cancellationToken = default) => Shared.DescribeAsync(launch, artifact, cancellationToken);
}
