using MeowChan.Diagnostics;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;
using MeowChan.PluginHost.Filters;

namespace MeowChan.PluginHost.Runtime;

/// <summary>One owner per host session for production/test processes and fair bounded calls.</summary>
public sealed class PluginWorkerManager : IAsyncDisposable
{
    private readonly PluginWorkerOptions _options;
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
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _eviction;
    private bool _disposed;
    private Task? _disposeTask;

    internal Func<PluginArtifact, CancellationToken, Task<PluginArtifact>>? PrepareArtifactForStartAsync { get; init; }

    public PluginWorkerManager(PluginWorkerOptions? options = null)
    {
        _options = options ?? new();
        ValidateOptions(_options);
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
        CancellationToken cancellationToken = default, bool filterWorker = false)
    {
        PluginWorkerClient client;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_clients.Count >= _options.MaximumQueuedCalls + _options.MaximumProductionWorkers + _options.MaximumTestWorkers)
                throw new PluginWorkerException("capacity", "The number of registered worker revisions is bounded.");
            client = new(this, launch, artifact, configuration, services, _options with { HeapLimitBytes = filterWorker ? _options.FilterHeapLimitBytes : _options.SourceHeapLimitBytes }, testWorker, _shutdown.Token);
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

    internal (long RssBytes, long CpuMs) SampleResources()
    {
        PluginWorkerClient[] clients;
        lock (_sync) clients = _clients.ToArray();
        long rss = 0, cpu = 0;
        foreach (PluginWorkerClient client in clients)
        {
            var sample = client.SampleResources();
            rss += sample.RssBytes;
            cpu += sample.CpuMs;
        }
        return (rss, cpu);
    }

    internal async Task<WorkerConnection> StartConnectionAsync(PluginWorkerClient owner, PluginWorkerLaunch launch,
        PluginArtifact artifact, PluginConfiguration configuration, IPluginHostServices services,
        PluginWorkerOptions options, bool testWorker, Action? onProcessStartAttempt, CancellationToken token)
    {
        // Evict an idle revision when a different plugin needs capacity. Busy workers retain
        // their leases. Serial calls enqueue only once at the global FIFO, so one source
        // cannot flood the front of the shared call queue.
        PluginWorkerClient[] idle;
        lock (_sync) idle = _clients.Where(client => !ReferenceEquals(client, owner) && client.IsTestWorker == testWorker)
            .OrderBy(client => client.LastUsed).ToArray();
        AsyncAdmission admission = testWorker ? _tests : _production;
        Task<IDisposable> admitted = admission.EnterAsync(token);
        if (!admitted.IsCompleted)
            foreach (PluginWorkerClient candidate in idle)
                if (await candidate.EvictIfIdleAsync(TimeSpan.Zero).ConfigureAwait(false)) break;
        IDisposable process = await admitted.ConfigureAwait(false);
        try
        {
            using IDisposable starting = await _starts.EnterAsync(token).ConfigureAwait(false);
            await InventoryTemporaryRootAsync(launch.WorkingDirectory, token).ConfigureAwait(false);
            return await WorkerConnection.StartAsync(launch, artifact, configuration, services, options, process, token,
                temporaryBytes: TemporaryBytesWithExternal, sharedBudget: TemporaryBudget, workspaceQuota: WorkspaceQuota,
                onProcessStartAttempt: onProcessStartAttempt, prepareArtifact: PrepareArtifactForStartAsync).ConfigureAwait(false);
        }
        catch { process.Dispose(); throw; }
    }
    internal async Task NotifyIdleAsync(PluginWorkerClient client)
    {
        if ((client.IsTestWorker ? _tests : _production).HasWaiters)
            await client.EvictIfIdleAsync(TimeSpan.Zero).ConfigureAwait(false);
    }
    internal void Remove(PluginWorkerClient client) { lock (_sync) _clients.Remove(client); }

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
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(clients.Select(async client => await client.DisposeAsync().ConfigureAwait(false))).ConfigureAwait(false);
        await _eviction.ConfigureAwait(false);
        _shutdown.Dispose();
    }
    private static void ValidateOptions(PluginWorkerOptions options)
    {
        if (options.MaximumProductionWorkers is < 1 or > 8 || options.MaximumTestWorkers is < 1 or > 2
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
            || options.RestartWindowMinutes is < PluginWorkerOptions.RestartWindowMinutesMinimum or > PluginWorkerOptions.RestartWindowMinutesMaximum
            || options.HandshakeTimeout <= TimeSpan.Zero || options.OperationTimeout <= TimeSpan.Zero
            || options.CancellationGrace <= TimeSpan.Zero || options.IdleTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid or unbounded plugin runtime limits.");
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

/// <summary>Convenience entrypoints share one process/call budget. Session owners may instead own a manager.</summary>
public static class PluginWorkerFactory
{
    private static readonly PluginWorkerManager Shared = new();
    public static Task<IPluginWorkerClient> StartAsync(PluginWorkerLaunch launch, PluginArtifact artifact,
        PluginConfiguration configuration, IPluginHostServices services, bool testWorker = false,
        CancellationToken cancellationToken = default, bool filterWorker = false) => Shared.StartAsync(launch, artifact, configuration, services, testWorker, cancellationToken, filterWorker);
    public static Task<PluginDescription> DescribeAsync(PluginWorkerLaunch launch, PluginArtifact artifact,
        CancellationToken cancellationToken = default) => Shared.DescribeAsync(launch, artifact, cancellationToken);
}
