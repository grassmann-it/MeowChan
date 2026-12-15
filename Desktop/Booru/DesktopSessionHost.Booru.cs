using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;

namespace MeowChan.Desktop;

// Danbooru composition lifecycle of one desktop session.
//
// A published composition owns the original-media client for the whole session. Availability changes replace only
// the watcher generation; they do not replace the composition or its queue owner. The shared DownloadQueue has no
// owner-scoped drain that can prove an old client is no longer referenced, so a transport is retired only by the
// terminal queue-drain path below.
//
// Start: only once the session is Ready (registry restored, profile admission Ready, shared queue running) and only
// while the Danbooru plugin is delivered and enabled. A plugin enabled later in the running session composes then.
// Stop: first step of the engine shutdown, BEFORE the shared queue and the registry stop and before the profile is
// released, so a running watcher check is cancelled and persisted while the profile still accepts writes.
internal sealed partial class DesktopSessionHost
{
    private static readonly TimeSpan BooruStopWait = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _booruGate = new(1, 1);
    private readonly object _booruSync = new();
    private readonly Dictionary<string, BooruSessionComposition> _booruCompositions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BooruSessionComposition> _booruPendingInitial = new(StringComparer.Ordinal);
    private readonly Dictionary<BooruWorkbenchServices, BooruWatcherListModel> _booruWatcherLists = new();
    // Every composition that may have reached StartAsync is retained until the shared queue has physically drained.
    // This is deliberately broader than the UI availability gate: a recovery or an accepted original may still hold
    // the composition's client after its watcher host was stopped. There is no owner-scoped DownloadQueue drain in
    // this layer, so removing an entry on Disable/Replace would be an unsafe, unproved early retirement.
    private readonly List<BooruSessionComposition> _booruTransportOwners = new();
    private readonly HashSet<string> _booruFailedSources = new(StringComparer.Ordinal);
    private BooruProviderBinding[] _booruBindings = [];
    private BooruWorkbenchServices? _booruServicesOverride;
    private IDisposable? _booruHiddenRelease;
    private string? _booruStartingSourceId;
    private bool _booruInitialStartCompleted;
    private bool _booruClosed;

    // One family for the whole profile session; F4 plugin disable stops a host, never this reversible family.
    private BooruProducerLifecycle _booruProducers = null!;
    internal BooruProducerLifecycle BooruProducers => _booruProducers;
    internal Func<CancellationToken, Task>? BeforeBooruStartForTests { get; set; }
    internal string? StartingBooruSourceIdForTests { get { lock (_booruSync) return _booruStartingSourceId; } }

    private void OpenBooruProducers()
    {
        lock (_lifecycle)
            if (_state is not (DesktopSessionState.Starting or DesktopSessionState.Ready))
                throw new InvalidOperationException("Session stopping before Danbooru producer activation.");
        // Changed observers may reenter the host. Stop in the gap wins because Open refuses a stopped family.
        _booruProducers.Open();
    }

    private void SyncBooruSessionPause()
    {
        BooruSessionComposition[] owners;
        lock (_booruSync) owners = _booruTransportOwners.ToArray();
        // A composition may already recover/start before it is published as _booru. Include those owners too;
        // each one reads the current queue state itself so an old snapshot cannot overwrite a later pause.
        foreach (BooruSessionComposition owner in owners) owner.SyncSessionPause();
    }

    internal TimeSpan GetBooruWatcherInterval() => TimeSpan.FromMinutes(
        (Volatile.Read(ref _confirmedConfig) ?? Config).ClampedBooruWatcherIntervalMinutes());

    private void ApplyBooruWatcherInterval()
    {
        BooruSessionComposition[] owners;
        lock (_booruSync) owners = _booruTransportOwners.ToArray();
        foreach (BooruSessionComposition owner in owners) owner.SyncWatcherInterval();
    }

    /// <summary>
    /// Drops resident Booru catalog, pending-content, watcher check-report and HTTP preview/sample byte caches
    /// while the main window is hidden in the tray, keeping the lightweight catalog summary and all content
    /// boundaries intact. Re-materializes lazily on demand.
    /// </summary>
    internal void ReleaseHiddenBooruCaches()
    {
        if (_disposed) return;
        _registry.BooruCatalog?.ReleaseCachedSnapshot();
        BooruWatcherCheckReportStore.ReleaseCache(_profileLease);
        BooruSessionComposition[] compositions;
        lock (_booruSync) compositions = _booruCompositions.Values.ToArray();
        foreach (BooruSessionComposition composition in compositions)
            composition.ReleaseCachedPreviewBytes();
    }

    /// <summary>
    /// The ports behind the Danbooru window: the production composition while the Danbooru plugin is enabled, null
    /// otherwise (the menu entry then stays hidden). The UI never creates a queue, a store or a scheduler of its own.
    /// Assigning a value replaces the composed ports (fakes in smokes); assigning null returns to the composition.
    /// </summary>
    internal BooruWorkbenchServices? BooruServices
    {
        get => ActiveBooruServices.FirstOrDefault();
        set
        {
            Volatile.Write(ref _booruServicesOverride, value);
            SyncBooruNoticeObservation();
        }
    }

    internal IReadOnlyList<BooruWorkbenchServices> ActiveBooruServices
    {
        get
        {
            if (Volatile.Read(ref _booruServicesOverride) is { } overridden) return [overridden];
            lock (_booruSync)
                return _booruCompositions.Values.Where(composition => composition.IsAvailable)
                    .Select(composition => composition.Services)
                    .OrderBy(services => services.Search.ProviderId != DanbooruPostReference.ProviderId)
                    .ThenBy(services => services.Search.ProviderId, StringComparer.Ordinal).ToArray();
        }
    }

    internal BooruWatcherListModel GetBooruWatcherList(BooruWorkbenchServices services)
    {
        lock (_booruSync)
        {
            if (_booruClosed) throw new ObjectDisposedException(nameof(DesktopSessionHost));
            if (!_booruWatcherLists.TryGetValue(services, out BooruWatcherListModel? list))
                _booruWatcherLists.Add(services, list = new(services.Watchers, services.Clock));
            return list;
        }
    }

    internal BooruWorkbenchServices? DisabledBooruWorkbenchServices
    {
        get { lock (_booruSync) return _booruInitialStartCompleted ? _disabledBooruWorkbenchServices : null; }
    }

    internal bool BooruInitialStartCompleted => Volatile.Read(ref _booruServicesOverride) is not null || IsBooruInitialStartCompleted();
    private bool IsBooruInitialStartCompleted() { lock (_booruSync) return _booruInitialStartCompleted; }

    private BooruWorkbenchServices? _disabledBooruWorkbenchServices;

    /// <summary>
    /// Raised (on any thread) once per finished automatic watcher check that queued new originals; the main window shows it
    /// as a notification. Follows whichever ports <see cref="BooruServices"/> currently names.
    /// </summary>
    internal event Action<BooruWatcherCheckNotice>? BooruWatcherQueued;

    /// <summary>Raised (on any thread) when a Booru original-download queue drains after saving one or more originals.</summary>
    internal event Action<string, int>? BooruDownloadsCompleted;

    private sealed class ObservedBooruQueue(string sourceName, Action<BooruOriginalDownloadOutcome> handler)
    {
        public string SourceName { get; } = sourceName;
        public Action<BooruOriginalDownloadOutcome> Handler { get; } = handler;
        public int LinkedCount;
    }

    private readonly HashSet<IBooruWatcherPort> _observedWatchers = new();
    private readonly Dictionary<BooruOriginalQueue, ObservedBooruQueue> _observedBooruQueues = new();

    private void SyncBooruNoticeObservation()
    {
        lock (_booruSync)
        {
            HashSet<IBooruWatcherPort> current = ActiveBooruServices.Select(services => services.Watchers).ToHashSet();
            foreach (IBooruWatcherPort port in _observedWatchers.Except(current).ToArray())
            {
                port.CheckQueued -= OnBooruCheckQueued;
                _observedWatchers.Remove(port);
            }
            foreach (IBooruWatcherPort port in current)
                if (_observedWatchers.Add(port)) port.CheckQueued += OnBooruCheckQueued;

            HashSet<BooruOriginalQueue> currentQueues = _booruClosed
                ? new HashSet<BooruOriginalQueue>()
                : _booruCompositions.Values.Select(composition => composition.Originals).ToHashSet();
            foreach (KeyValuePair<BooruOriginalQueue, ObservedBooruQueue> entry in _observedBooruQueues.ToArray())
            {
                if (currentQueues.Contains(entry.Key)) continue;
                entry.Key.OutcomeChanged -= entry.Value.Handler;
                _observedBooruQueues.Remove(entry.Key);
            }
            if (!_booruClosed)
            {
                foreach (BooruSessionComposition composition in _booruCompositions.Values)
                {
                    BooruOriginalQueue queue = composition.Originals;
                    if (_observedBooruQueues.ContainsKey(queue)) continue;
                    string sourceName = composition.Services.Search.ProviderName;
                    ObservedBooruQueue observed = new(sourceName, outcome => OnBooruOriginalOutcome(queue, outcome));
                    _observedBooruQueues.Add(queue, observed);
                    queue.OutcomeChanged += observed.Handler;
                }
            }
        }
    }

    private void OnBooruCheckQueued(BooruWatcherCheckNotice notice) => BooruWatcherQueued?.Invoke(notice);

    private void OnBooruOriginalOutcome(BooruOriginalQueue queue, BooruOriginalDownloadOutcome outcome)
    {
        bool linked = outcome.State == BooruOriginalDownloadState.Linked;
        int active = queue.ActiveCount;
        if (!linked && active > 0) return;

        string? sourceName = null;
        int completed = 0;
        lock (_booruSync)
        {
            if (_booruClosed || !_observedBooruQueues.TryGetValue(queue, out ObservedBooruQueue? observed)) return;
            if (linked) observed.LinkedCount++;
            if (observed.LinkedCount > 0 && active == 0)
            {
                sourceName = observed.SourceName;
                completed = observed.LinkedCount;
                observed.LinkedCount = 0;
            }
        }
        if (sourceName != null && completed > 0)
            BooruDownloadsCompleted?.Invoke(sourceName, completed);
    }

    /// <summary>The running composition (tests, diagnostics); null when Danbooru is not composed.</summary>
    internal BooruSessionComposition? BooruComposition
    {
        get { lock (_booruSync) return _booruCompositions.GetValueOrDefault(DanbooruPostReference.ProviderId); }
    }

    private void CloseBooruPortIngress()
    {
        BooruSessionComposition[] owners;
        lock (_booruSync) owners = _booruTransportOwners.ToArray();
        foreach (BooruSessionComposition owner in owners) owner.ClosePortIngress();
    }

    /// <summary>Test seam: supplies the plugin binding instead of the plugin session (loopback stubs, in-process plugin).</summary>
    internal Func<BooruProviderBinding?>? BooruBindingForTests { get; set; }
    internal BooruProviderBinding[]? BooruBindingsForTests { get; set; }
    internal Func<BooruProviderBinding[], BooruProviderBinding[]>? OrderBooruBindingsForTests { get; set; }
    internal TimeProvider? BooruClockForTests { get; set; }
    internal DanbooruWatcherSchedulerOptions? BooruSchedulerOptionsForTests { get; set; }

    /// <summary>Test observer: runs right after the watcher host stopped during shutdown with "is the shared queue stopping".</summary>
    internal Action<bool>? AfterBooruStoppedForTests { get; set; }

    /// <summary>Raised after the composition was created, started or stopped.</summary>
    internal event Action? BooruChanged;

    private Task _booruStart = Task.CompletedTask;
    private Task _booruRefresh = Task.CompletedTask;

    private void StartBooruInBackground()
    {
        lock (_booruSync)
            if (!_booruClosed) _booruStart = Task.Run(StartBooruAfterReadyAsync);
    }

    private BooruProviderBinding[] ResolveBooruBindings()
    {
        BooruProviderBinding[] bindings = BooruBindingForTests is { } factory
            ? (factory() is { } binding ? [binding] : [])
            : (BooruBindingsForTests ?? Plugins?.BooruSources.Values.ToArray() ?? [])
                .Where(binding => binding.SupportsWorkbench).ToArray();
        return OrderBooruBindingsForTests is { } order ? order(bindings) : bindings;
    }

    // Ready continuation of StartCoreAsync. Never throws: Danbooru is optional and must not fail the session.
    private async Task StartBooruAfterReadyAsync()
    {
        try
        {
            BooruProviderBinding[] bindings;
            try { bindings = ResolveBooruBindings(); }
            catch (Exception exception)
            {
                _logger.Error(exception, "The Danbooru binding could not be resolved.");
                return;
            }
            lock (_booruSync)
            {
                if (_booruClosed) return;
                _booruBindings = bindings;
                foreach (BooruProviderBinding binding in bindings) binding.AvailabilityChanged += OnBooruAvailabilityChanged;
            }
            foreach (BooruProviderBinding binding in bindings)
                await EnsureBooruComposedAsync(binding, publishImmediately: false).ConfigureAwait(false);
            await PrepareDisabledBooruWorkbenchAsync(publishImmediately: false).ConfigureAwait(false);
        }
        finally
        {
            BooruSessionComposition[] aborted = [];
            bool published = false;
            lock (_booruSync)
            {
                if (_booruClosed) aborted = _booruPendingInitial.Values.ToArray();
                else
                {
                    foreach (var (id, composition) in _booruPendingInitial)
                    {
                        _booruCompositions.Add(id, composition);
                        composition.AvailabilityChanged += NotifyBooruChanged;
                    }
                    _booruInitialStartCompleted = published = true;
                }
                _booruPendingInitial.Clear();
            }
            if (aborted.Length > 0) await Task.WhenAll(aborted.Select(c => c.StopAsync())).ConfigureAwait(false);
            if (published) { SyncBooruSessionPause(); NotifyBooruChanged(); }
        }
    }

    private void OnBooruAvailabilityChanged()
    {
        lock (_booruSync)
        {
            if (_booruClosed) return;
            BooruProviderBinding[] bindings = _booruBindings;
            Task start = _booruStart, previous = _booruRefresh;
            _booruRefresh = Task.Run(async () =>
            {
                await start.ConfigureAwait(false);
                await previous.ConfigureAwait(false);
                foreach (BooruProviderBinding binding in bindings)
                    await EnsureBooruComposedAsync(binding).ConfigureAwait(false);
                await PrepareDisabledBooruWorkbenchAsync().ConfigureAwait(false);
            });
        }
    }

    private bool HasAvailableBooruComposition()
    {
        if (Volatile.Read(ref _booruServicesOverride) is not null) return true;
        lock (_booruSync) return _booruCompositions.Values.Concat(_booruPendingInitial.Values).Any(c => c.IsAvailable);
    }

    private async Task PrepareDisabledBooruWorkbenchAsync(bool publishImmediately = true)
    {
        if (HasAvailableBooruComposition() || Plugins is not { } plugins) return;
        lock (_booruSync) if (_disabledBooruWorkbenchServices is not null) return;
        BooruProviderBinding? disabled = plugins.BooruSources.Values.FirstOrDefault(binding =>
            binding.SupportsWorkbench && plugins.IsBooruSourceDisabled(binding));
        if (disabled is null) return;
        await EnsureBooruComposedAsync(disabled, includeDisabled: true, publishImmediately: publishImmediately).ConfigureAwait(false);
        bool notify = false;
        lock (_booruSync)
        {
            if (_booruClosed || _disabledBooruWorkbenchServices is not null) return;
            BooruSessionComposition? composition = _booruCompositions.GetValueOrDefault(disabled.Source.SourceId)
                ?? _booruPendingInitial.GetValueOrDefault(disabled.Source.SourceId);
            if (composition is null) return;
            _disabledBooruWorkbenchServices = composition.Services;
            notify = publishImmediately;
        }
        if (notify) NotifyBooruChanged();
    }

    private async Task EnsureBooruComposedAsync(BooruProviderBinding binding, bool includeDisabled = false, bool publishImmediately = true)
    {
        try
        {
            await _booruGate.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { return; }
        bool changed = false, stateChanged = false, starting = false;
        string sourceId = binding.Source.SourceId;
        try
        {
            lock (_booruSync)
            {
                if (_booruClosed || _booruCompositions.ContainsKey(sourceId) || _booruPendingInitial.ContainsKey(sourceId)
                    || State != DesktopSessionState.Ready || (!includeDisabled && !binding.IsEnabled())) return;
                _booruStartingSourceId = sourceId;
                _booruFailedSources.Remove(sourceId);
                starting = true;
            }
            BooruCatalogStore? catalog = _registry.BooruCatalog;
            if (catalog == null)
            {
                lock (_booruSync) if (!_booruClosed && !includeDisabled) stateChanged = _booruFailedSources.Add(sourceId);
                _logger.Warning("Danbooru is enabled, but the profile has no booru catalog; the window stays hidden.");
                return;
            }
            BooruSessionComposition composition = BooruSessionComposition.Create(binding, _downloadQueue, catalog,
                () => ConfirmedDownloadRoot,
                _booruProducers, BooruClockForTests, BooruSchedulerOptionsForTests,
                getWatcherInterval: BooruSchedulerOptionsForTests is null ? GetBooruWatcherInterval : null);
            // Recovery may hand originals to the shared queue before StartAsync completes. The session owns
            // their transport even if this composition never publishes. Stop/availability drain only producer
            // ingress; the only proven transport retirement point remains after the shared queue has stopped.
            lock (_booruSync) _booruTransportOwners.Add(composition);
            composition.SyncWatcherInterval();
            try
            {
                // Shutdown cancels this token before it waits for the gate, so a start never outlives the session.
                if (BeforeBooruStartForTests is { } beforeStart)
                    await beforeStart(_startupCancellation.Token).ConfigureAwait(false);
                await composition.StartAsync(_startupCancellation.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                if (exception is not OperationCanceledException)
                {
                    lock (_booruSync) if (!_booruClosed && !includeDisabled) stateChanged = _booruFailedSources.Add(sourceId);
                    _logger.Error(exception, "The Danbooru watchers could not be started.");
                }
                await composition.StopAsync().ConfigureAwait(false);
                return;
            }
            lock (_booruSync)
            {
                if (!_booruClosed)
                {
                    if (publishImmediately) { _booruCompositions.Add(sourceId, composition); composition.AvailabilityChanged += NotifyBooruChanged; }
                    else _booruPendingInitial.Add(sourceId, composition);
                    changed = true;
                }
            }
            // Re-read after publication as well; SetPaused includes starting/unpublished owners in its snapshot.
            if (changed) SyncBooruSessionPause();
            if (!changed)
            {
                await composition.StopAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            lock (_booruSync) if (!_booruClosed && !includeDisabled) stateChanged = _booruFailedSources.Add(sourceId);
            _logger.Error(exception, "The Danbooru composition failed; the window stays hidden.");
        }
        finally
        {
            if (starting) lock (_booruSync) if (_booruStartingSourceId == sourceId) _booruStartingSourceId = null;
            _booruGate.Release();
        }
        if (publishImmediately && (changed || stateChanged)) NotifyBooruChanged();
    }

    private async Task<bool> WaitForBooruSourceAvailableAsync(string sourceId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (ActiveBooruServices.Any(services => services.Search.ProviderId == sourceId)) return true;
        BooruProviderBinding? binding;
        lock (_booruSync) binding = _booruBindings.FirstOrDefault(item => item.Source.SourceId == sourceId);
        binding ??= Plugins?.BooruSources.GetValueOrDefault(sourceId);
        if (binding is not { SupportsWorkbench: true }) return false;

        TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (ActiveBooruServices.Any(services => services.Search.ProviderId == sourceId))
                ready.TrySetResult(true);
        }
        BooruChanged += Check;
        try
        {
            Check();
            if (ready.Task.IsCompleted) return true;
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout);
            Task start;
            lock (_booruSync) start = _booruStart;
            if (!start.IsCompleted) await start.WaitAsync(linked.Token).ConfigureAwait(false);
            if (ready.Task.IsCompleted) return true;
            await EnsureBooruComposedAsync(binding).ConfigureAwait(false);
            return await ready.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ActiveBooruServices.Any(services => services.Search.ProviderId == sourceId);
        }
        finally { BooruChanged -= Check; }
    }

    internal IReadOnlyList<BooruDisabledSourceInfo> GetInstalledBooruWorkbenchSources()
    {
        if (Plugins is not { } plugins) return Array.Empty<BooruDisabledSourceInfo>();
        return plugins.BooruSources.Values
            .Where(binding => binding.SupportsWorkbench && (binding.IsSourceEnabled || plugins.IsBooruSourceDisabled(binding)))
            .OrderBy(binding => binding.Source.SourceId != DanbooruPostReference.ProviderId)
            .ThenBy(binding => binding.Source.Name, StringComparer.OrdinalIgnoreCase)
            .Select(binding => new BooruDisabledSourceInfo(
                binding.Source,
                binding.PluginId,
                binding.Source.Account?.Access == MeowChan.PluginSdk.BooruAccountAccess.Required,
                GetInactiveBooruSourceState(plugins, binding)))
            .ToArray();
    }

    private BooruInactiveSourceState GetInactiveBooruSourceState(PluginSession plugins, BooruProviderBinding binding)
    {
        if (plugins.IsBooruSourceDisabled(binding)) return BooruInactiveSourceState.Disabled;
        string sourceId = binding.Source.SourceId;
        lock (_booruSync)
            return !_booruFailedSources.Contains(sourceId)
                && (!_booruInitialStartCompleted || _booruStartingSourceId == sourceId
                    || (_booruCompositions.TryGetValue(sourceId, out var composition) && composition.IsRefreshing))
                ? BooruInactiveSourceState.Starting
                : BooruInactiveSourceState.Unavailable;
    }

    private void NotifyBooruChanged()
    {
        SyncBooruNoticeObservation();
        BooruChanged?.Invoke();
    }

    /// <summary>
    /// First shutdown step: closes composition and stops the watcher host (running check cancelled and persisted).
    /// Waits at most <see cref="BooruStopWait"/> so a stuck check can never hold back the queue stop; the returned
    /// task still completes only when the host has really stopped.
    /// </summary>
    private async Task<Task> StopBooruBeforeQueueAsync()
    {
        Task background;
        BooruWatcherListModel[] watcherLists;
        lock (_booruSync)
        {
            _booruClosed = true;
            _booruStartingSourceId = null;
            _booruFailedSources.Clear();
            watcherLists = _booruWatcherLists.Values.ToArray();
            _booruWatcherLists.Clear();
            _disabledBooruWorkbenchServices = null;
            foreach (BooruProviderBinding binding in _booruBindings) binding.AvailabilityChanged -= OnBooruAvailabilityChanged;
            background = Task.WhenAll(_booruStart, _booruRefresh);
        }
        foreach (BooruWatcherListModel list in watcherLists) list.Dispose();
        Task stopped = Task.WhenAll(background, StopComposedBooruAsync());
        try { await stopped.WaitAsync(BooruStopWait).ConfigureAwait(false); }
        catch (TimeoutException) { _logger.Warning("The Danbooru watchers did not stop within {Seconds} s; the queue stops anyway.", BooruStopWait.TotalSeconds); }
        catch (Exception) { /* observed by the caller through the returned task */ }
        AfterBooruStoppedForTests?.Invoke(_downloadQueue.IsStopping);
        return stopped;
    }

    private async Task StopComposedBooruAsync()
    {
        // A composition that is still starting holds the gate; its start observes the cancelled startup token.
        await _booruGate.WaitAsync().ConfigureAwait(false);
        BooruSessionComposition[] compositions;
        try
        {
            lock (_booruSync) compositions = _booruCompositions.Values.ToArray();
        }
        finally { _booruGate.Release(); }
        foreach (BooruSessionComposition composition in compositions)
            composition.AvailabilityChanged -= NotifyBooruChanged;
        await Task.WhenAll(compositions.Select(composition => composition.StopAsync())).ConfigureAwait(false);
        NotifyBooruChanged();
    }

    /// <summary>
    /// The sole transport-retirement point: the shared queue has stopped, so no accepted job can call the
    /// composition's provider client again. Booru/availability drains alone are intentionally insufficient.
    /// Idempotent for both published and unpublished owners.
    /// </summary>
    private void ReleaseBooruAfterQueue()
    {
        BooruSessionComposition[] owners;
        lock (_booruSync)
        {
            owners = _booruTransportOwners.ToArray();
            _booruTransportOwners.Clear();
        }
        foreach (BooruSessionComposition composition in owners) composition.ReleaseTransport();
    }
}
