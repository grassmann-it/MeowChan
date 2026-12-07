namespace MeowChan;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Notifications;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using System.Text.Json;
using Serilog;

public enum AdmissionStatus { Added, AlreadyPresent, Invalid, Unsupported, ArchiveOncePending }
public sealed record AdmissionResult(AdmissionStatus Status, IThread? Thread = null, IBoard? Board = null);

/// <summary>Owns admission, durable session intent, watch lifetimes and the shared queue. Construction is passive.</summary>
public sealed partial class Registry : IAsyncDisposable
{
    private sealed record ResourceKey(string Source, string Board, string? Thread = null);
    private sealed record Resource(ResourceKey Key, string Url, IThread? Thread, IBoard? Board);
    // Carries a reserved retirement across the caller's gate boundary.
    private sealed class WatchSetupFailure(ResourceKey key, Watch watch, List<Exception> failures)
        : Exception(failures[0].Message, failures[0])
    {
        public ResourceKey Key { get; } = key;
        public Watch Watch { get; } = watch;
        public List<Exception> Failures { get; } = failures;
    }

    private sealed class Watch
    {
        public IThread? Thread { get; init; }
        public IBoard? Board { get; init; }
        public required string OutputRoot { get; init; }
        public bool Stopping => StopAttempt != null;
        public bool Ready { get; set; }
        // A faulted attempt still reserves this watch. Shutdown can install a new attempt.
        public TaskCompletionSource? StopAttempt { get; set; }
        public IDisposable? OwnerRegistration { get; set; }
        public ObservedCatalogPages? CatalogPages { get; set; }
        public PropertyChangedEventHandler? StateHandler { get; set; }
        public int RemovalRequested;
        public ProfileProducerEpoch.Use? ProducerLifetime;
        /// <summary>Last <see cref="BaseThread.StateVersion"/> that scheduled a completion scan.</summary>
        public long SeenStateVersion = -1;
    }

    private IImageBoard[] _providers;
    private ProviderDescriptor[] _providerDescriptors;
    private readonly ILogger _logger;
    private readonly CoalescedEvent<Action> _stateChanges;
    private readonly Queue<string> _warnings = new Queue<string>();
    private readonly DownloadQueue _queue;
    private readonly ISessionStore? _sessionStore;
    private readonly IWorkStateStore? _workStore;
    private readonly bool _durableWork;
    private ThreadWorkSnapshot[] _workCache = Array.Empty<ThreadWorkSnapshot>();
    private IReadOnlyDictionary<string, ThreadWorkSnapshot> _workCacheByUrl = new ReadOnlyDictionary<string, ThreadWorkSnapshot>(
        new Dictionary<string, ThreadWorkSnapshot>(StringComparer.Ordinal));
    private readonly Dictionary<ResourceKey, WorkResource> _workResources = new();
    private readonly ThreadContentRuntime? _contentRuntime;
    // Optional until a profile is prepared; once bound, this is the profile-owned
    // additive Booru catalog used by the later search/queue slices.
    private BooruCatalogStore? _booruCatalog;
    private string _outputDirectory;
    private DownloadRootBinding? _confirmedDownloadRoot;
    internal DownloadRootBinding? ConfirmedDownloadRoot
    {
        get => _confirmedDownloadRoot;
        init => _confirmedDownloadRoot = value;
    }
    private TimeSpan _threadInterval;
    private TimeSpan _boardInterval;
    private bool _persistSession;
    private bool _restoreRequired;
    private SessionSnapshot _session = new SessionSnapshot();
    private bool _restored;
    private bool _hasMutations;
    private readonly OperationGate _pauseTransitions = new();
    private readonly OperationGate _chanMediaAdmission = new();
    private readonly OperationGate _gate = new();
    private readonly object _state = new object();
    private readonly Dictionary<ResourceKey, Watch> _watches = new Dictionary<ResourceKey, Watch>();
    private readonly HashSet<ResourceKey> _suppressed = new HashSet<ResourceKey>();
    private readonly HashSet<Task> _backgroundTasks = new HashSet<Task>();
    private readonly object _shutdownLock = new object();
    private bool _stopping;
    internal const int CompletionScanVisibleMillisecondsDefault = 200;
    internal const int CompletionScanVisibleMillisecondsMinimum = 50;
    internal const int CompletionScanVisibleMillisecondsMaximum = 2_000;
    internal const int CompletionScanTrayMillisecondsDefault = 5_000;
    internal const int CompletionScanTrayMillisecondsMinimum = 100;
    internal const int CompletionScanTrayMillisecondsMaximum = 10_000;
    // Keep debounce time independent of the queue's retry and expiry clock.
    internal TimeProvider CompletionScanClock { get; init; } = TimeProvider.System;
    private volatile int _completionScanVisibleMilliseconds = CompletionScanVisibleMillisecondsDefault;
    private volatile int _completionScanTrayMilliseconds = CompletionScanTrayMillisecondsDefault;
    private int _completionScanQueued;
    private int _completionScanVersion;
    private long? _lastCompletionScanEnd;
    private volatile bool _completionWindowVisible = true;
    private Task? _shutdown;

    // Deterministic completion/admission interleaving seam; invoked before taking Registry locks.
    internal Func<Task>? BeforeCompletionScan { get; set; }
    internal Func<CancellationToken, Task>? BeforeChanMediaAdmission { get; set; }
    internal Action? BeforeLiveMediaRetry { get; set; }

    /// <summary>Asynchronous coalesced invalidation. Subscribe first, then read GetSnapshot; intermediate transitions may coalesce.</summary>
    public event Action? StateChanged
    {
        add => _stateChanges.Add(value);
        remove => _stateChanges.Remove(value);
    }

    public DownloadSessionSnapshot GetSnapshot()
    {
        RegistryView view = GetView();
        return new DownloadSessionSnapshot(Array.AsReadOnly(view.Threads.Values.ToArray()),
            Array.AsReadOnly(view.Boards.Values.ToArray()), view.IsStopping, view.Warnings) { IsPaused = view.IsPaused };
    }

    /// <summary>Captures exact resource handles with their copied state, for in-process views and removal commands.</summary>
    public RegistryView GetView()
    {
        IReadOnlyDictionary<string, ThreadWorkSnapshot> work = Volatile.Read(ref _workCacheByUrl);
        Watch[] watches;
        bool stopping;
        string[] warnings;
        lock (_state)
        {
            watches = _watches.Values.Where(watch => watch.Ready && !watch.Stopping).ToArray();
            stopping = _stopping;
            warnings = _warnings.ToArray();
        }
        IThread[] threads = watches.Where(watch => watch.Thread != null).Select(watch => watch.Thread!).ToArray();
        IReadOnlyDictionary<IThread, DownloadCounts> counts = _queue.GetThreadCounts(threads);
        Dictionary<IThread, ThreadSnapshot> threadSnapshots = new Dictionary<IThread, ThreadSnapshot>(ReferenceEqualityComparer.Instance);
        Dictionary<IBoard, BoardSnapshot> boardSnapshots = new Dictionary<IBoard, BoardSnapshot>(ReferenceEqualityComparer.Instance);
        foreach (IThread thread in threads)
        {
            ThreadSnapshot snapshot = thread.GetSnapshot(counts[thread]);
            threadSnapshots.Add(thread, work.TryGetValue(snapshot.Url, out ThreadWorkSnapshot? state)
                ? snapshot with { Work = state } : snapshot);
        }
        foreach (Watch watch in watches)
        {
            if (watch.Board == null) continue;
            string directory = StorageLayout.GetBoardDirectory(watch.OutputRoot, watch.Board);
            boardSnapshots.Add(watch.Board, watch.Board.GetSnapshot(directory));
        }
        return new RegistryView(new ReadOnlyDictionary<IThread, ThreadSnapshot>(threadSnapshots),
            new ReadOnlyDictionary<IBoard, BoardSnapshot>(boardSnapshots), stopping, Array.AsReadOnly(warnings)) { IsPaused = _queue.IsPaused };
    }

    public IReadOnlyList<ThreadWorkSnapshot> GetWorkSnapshots()
    {
        return Array.AsReadOnly(Volatile.Read(ref _workCache));
    }


    /// <summary>Passive registry descriptions; does not resolve URLs, make requests or create watches.</summary>
    public IReadOnlyList<ProviderDescriptor> GetProviderDescriptors() => Array.AsReadOnly(_providerDescriptors
        .Select(descriptor => descriptor with { CaptureAvailable = _contentRuntime?.IsInitialized == true
            && descriptor.Capabilities?.HasFlag(ProviderCapabilities.PostCapture) == true }).ToArray());

    public IReadOnlyList<IThread> Threads
    {
        get { lock (_state) { return _watches.Values.Where(w => w.Thread != null && w.Ready && !w.Stopping).Select(w => w.Thread!).ToArray(); } }
    }
    public IReadOnlyList<IBoard> Boards
    {
        get { lock (_state) { return _watches.Values.Where(w => w.Board != null && w.Ready && !w.Stopping).Select(w => w.Board!).ToArray(); } }
    }

    public Registry(IEnumerable<IImageBoard> providers, DownloadQueue queue, string outputDirectory,
        TimeSpan threadInterval, int boardIntervalSeconds, ISessionStore? sessionStore = null, bool persistSession = true, ILogger? logger = null,
        ThreadContentRuntime? contentRuntime = null, IWorkStateStore? workStore = null)
    {
        _contentRuntime = contentRuntime;
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (threadInterval.TotalMilliseconds < 1 || threadInterval.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(threadInterval));
        if (boardIntervalSeconds <= 0 || TimeSpan.FromSeconds(boardIntervalSeconds).TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(boardIntervalSeconds));
        _providers = providers.ToArray();
        if (_providers.Any(p => p == null) || _providers.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != _providers.Length)
            throw new ArgumentException("Providers must have distinct, non-null source identities.", nameof(providers));
        _providerDescriptors = _providers.Select(provider =>
        {
            IProviderDescriptorSource? description = provider as IProviderDescriptorSource;
            return new ProviderDescriptor(provider.Name, provider.NiceName, provider.BaseUri, description?.Capabilities,
                Array.AsReadOnly(description?.SupportedHosts.ToArray() ?? Array.Empty<string>()), description?.AdapterVersion, false);
        }).ToArray();
        string resolvedOutputDirectory = Path.GetFullPath(outputDirectory);
        _logger = logger ?? Serilog.Core.Logger.None;
        _stateChanges = new CoalescedEvent<Action>(handler => handler(),
            exception => _logger.Error(exception, "Session observer failed"));
        _queue = queue;
        _queue.StateChanged += SignalChanged;
        _queue.PersistenceFailed += Warn;
        _outputDirectory = resolvedOutputDirectory;
        _threadInterval = threadInterval;
        _boardInterval = TimeSpan.FromSeconds(boardIntervalSeconds);
        _sessionStore = sessionStore;
        _durableWork = workStore != null;
        _workStore = workStore ?? new MemoryWorkStateStore();
        _queue.ConfigureWorkState(_workStore);
        WorkStateAccess.For(_workStore).InvalidateAll(); // A new Registry always builds its own initial view.
        _persistSession = persistSession;
        _restoreRequired = sessionStore != null && persistSession;
    }

    public bool IsPaused => _queue.IsPaused;
    /// <summary>Cumulative received media bytes for the current session, including failed attempts.</summary>
    public long ReceivedMediaBytes => _queue.ReceivedMediaBytes;
    /// <summary>Profile-bound additive Booru metadata store, available after producer preparation.</summary>
    internal BooruCatalogStore? BooruCatalog => _booruCatalog;
    public void SetPaused(bool paused) => SetPausedAsync(paused).GetAwaiter().GetResult();

    public async Task SetPausedAsync(bool paused)
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        await SetPausedAdmittedAsync(paused, admission).ConfigureAwait(false);
    }

    internal async Task SetPausedAdmittedAsync(bool paused, ProfileAdmissionToken? admission)
    {
        ValidateRegistryAdmission(admission);
        await _pauseTransitions.WaitAsync().ConfigureAwait(false);
        try
        {
            if (paused)
            {
                Task transfers = _queue.SetPausedAsync(true);
                Watch[] active;
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    ObjectDisposedException.ThrowIf(_stopping, this);
                    lock (_state) active = _watches.Values.Where(watch => !watch.Stopping).ToArray();
                }
                finally { _gate.Release(); }
                // Provider callbacks may need _gate; never hold it while draining monitors.
                await Task.WhenAll(active.Select(StopWatchProducerAsync).Append(transfers)).ConfigureAwait(false);
            }
            else
            {
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    ObjectDisposedException.ThrowIf(_stopping, this);
                    Watch[] active;
                    lock (_state) active = _watches.Values.Where(watch => watch.Ready && !watch.Stopping).ToArray();
                    await _queue.SetPausedAsync(false).ConfigureAwait(false);
                    foreach (Watch watch in active)
                    {
                        if (ProducersMayRun) StartWatchProducer(watch.Thread != null ? Key(watch.Thread) : Key(watch.Board!), watch);
                    }
                }
                finally { _gate.Release(); }
            }
            SignalChanged();
        }
        finally { _pauseTransitions.Release(); }
    }

    public string GetDownloadDirectory(IBoard board)
    {
        ArgumentNullException.ThrowIfNull(board);
        lock (_state)
        {
            if (!_watches.TryGetValue(Key(board), out Watch? watch) || !ReferenceEquals(watch.Board, board))
                throw new InvalidOperationException("The board is not registered with this session.");
            return StorageLayout.GetBoardDirectory(watch.OutputRoot, board);
        }
    }

    public async Task<AdmissionResult> AddAsync(string url)
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        return await AddAdmittedAsync(url, admission).ConfigureAwait(false);
    }

    internal async Task<AdmissionResult> AddAdmittedAsync(string url, ProfileAdmissionToken? admission, bool archiveOnce = false)
    {
        ValidateRegistryAdmission(admission);
        while (true)
        {
            Task? oldLifetime = null;
            AdmissionResult? result = null;
            try
            {
                using var gate = await _gate.EnterAsync(CancellationToken.None).ConfigureAwait(false);
                ObjectDisposedException.ThrowIf(_stopping, this);
                EnsureRestoredForPersistence();
                AdmissionStatus status = Resolve(url, out Resource? resource, out bool isArchiveThread);
                if (resource == null) return new AdmissionResult(status);
                if (archiveOnce && !SupportsArchiveOnce(resource))
                    return new AdmissionResult(AdmissionStatus.Unsupported);
                bool effectiveArchiveOnce = archiveOnce || (isArchiveThread && SupportsArchiveOnce(resource));
                Watch? current;
                lock (_state) { _watches.TryGetValue(resource.Key, out current); }
                if (_archiveCleanupReservations.TryGetValue(resource.Key, out TaskCompletionSource? cleanup))
                    oldLifetime = cleanup.Task;
                else if (current != null)
                {
                    if (current.StopAttempt is { } stop) oldLifetime = stop.Task;
                    else if (!effectiveArchiveOnce && current.Thread is BaseThread { ArchivesOnce: true })
                        return new AdmissionResult(AdmissionStatus.ArchiveOncePending, current.Thread);
                    else
                    {
                        if (current.Thread != null && !effectiveArchiveOnce)
                        {
                            SessionSnapshot next = CopySnapshot(_session);
                            next.DiscoveredThreadUrls = next.DiscoveredThreadUrls.Where(value => value != resource.Url).ToArray();
                            if (next.DiscoveredThreadUrls.Length != _session.DiscoveredThreadUrls.Length)
                            {
                                await SaveSessionAsync(next, admission).ConfigureAwait(false);
                                _session = next;
                            }
                            _queue.SetThreadPriority(current.Thread, DownloadPriority.Manual);
                        }
                        result = new AdmissionResult(AdmissionStatus.AlreadyPresent, current.Thread, current.Board);
                    }
                }
                else
                {
                    WorkResource? previous = _workResources.GetValueOrDefault(resource.Key)
                        ?? (_workStore == null ? null : WorkStateAccess.For(_workStore).FindResource(resource.Url));
                    bool unfinishedArchive = HasUnfinishedArchive(previous);
                    if (!effectiveArchiveOnce && unfinishedArchive)
                        return new AdmissionResult(AdmissionStatus.ArchiveOncePending);
                    if (effectiveArchiveOnce && previous is { Intent: WorkIntent.Completed }
                        && (previous.ArchiveOnce || previous.Source == ThreadSourceStateValue.Archived))
                        return new AdmissionResult(AdmissionStatus.AlreadyPresent);
                    string root = previous?.OutputRoot ?? _outputDirectory;
                    oldLifetime = ArchiveCleanupWait(resource, root);
                    if (oldLifetime == null)
                    {
                        if (unfinishedArchive) _workResources[resource.Key] = previous!;
                        result = await AdmitAsync(resource, root, persist: !unfinishedArchive, admission: admission,
                            archiveOnce: effectiveArchiveOnce).ConfigureAwait(false);
                    }
                }
            }
            catch (WatchSetupFailure failure)
            {
                ExceptionDispatchInfo.Throw(await DrainFailedWatchSetupAsync(failure).ConfigureAwait(false));
                throw;
            }
            if (oldLifetime != null) { await oldLifetime.ConfigureAwait(false); continue; }
            if (result!.Status == AdmissionStatus.Added) SignalChanged();
            return result;
        }
    }

    /// <summary>Explicitly restores before user admissions. No partial restore snapshot is saved.</summary>
    /// <remarks>
    /// This method does not bootstrap a freshly acquired profile lease. For a new
    /// profile-bound session, await <see cref="StartAsync"/> instead: it performs
    /// recovery and restore before activating producers, including when persistence
    /// is disabled. Calling RestoreAsync after successful startup is a no-op.
    /// Unbound registries and new registries borrowing an already-ready lease may
    /// use RestoreAsync directly. A stopped registry cannot be restarted.
    /// </remarks>
    public async Task RestoreAsync()
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        await RestoreAdmittedAsync(admission).ConfigureAwait(false);
        await ScheduleStartupJournalPrune().ConfigureAwait(false);
    }

    internal async Task RestoreAdmittedAsync(ProfileAdmissionToken? admission, CancellationToken token = default)
    {
        ValidateRegistryAdmission(admission);
        // Restore and BindWork reuse identical payloads that fit the startup budget.
        using IDisposable? sharedJournal = (_workStore as WorkStateStore)?.ShareValidatedPayloads(JournalStartupCacheMiB);
        List<AdmissionResult> added = new List<AdmissionResult>();
        List<string> warnings = new List<string>();
        List<(string Url, WatchSetupFailure Failure)> failedSetups = new();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (_restored) return;
            if (_hasMutations) throw new InvalidOperationException("Restore the session before adding or removing watches.");
            // Validate the additive Booru catalog fail-closed at the same admitted restore
            // boundary used by both public standalone startup and the desktop host, without
            // pinning the full post/tag graph in memory until Booru or Media actually reads it.
            // An absent file remains the normal offline migration; malformed or
            // future data must fail closed before any watch is restored.
            _booruCatalog?.ValidateOnStartup();
            SessionLoadResult loaded = _sessionStore == null || !_persistSession
                ? new SessionLoadResult(new SessionSnapshot(), null, false)
                : await _sessionStore.LoadAsync(token).ConfigureAwait(false);
            if (loaded.Warning != null) warnings.Add(loaded.Warning);
            Dictionary<ResourceKey, Resource> resources = new Dictionary<ResourceKey, Resource>();
            Dictionary<string, string> canonicalUrls = new Dictionary<string, string>(StringComparer.Ordinal);
            HashSet<string> threads = NormalizeRestoredUrls(loaded.Snapshot.ThreadUrls, true, resources, canonicalUrls, warnings);
            HashSet<string> boards = NormalizeRestoredUrls(loaded.Snapshot.BoardUrls, false, resources, canonicalUrls, warnings);
            WorkResourceLoad journal = _workStore == null ? new WorkResourceLoad(Array.Empty<WorkResource>(), Array.Empty<UnreadableWorkRow>())
                : WorkStateAccess.For(_workStore).LoadReadableResources();
            HashSet<string> unreadable = journal.Unreadable.Select(row => row.Url).ToHashSet(StringComparer.Ordinal);
            RefreshWorkCache(warnings, unreadable, publish: false);
            IReadOnlyList<WorkResource> durable = journal.Resources.Select(saved =>
                RecoverInterruptedRepair(saved, admission)).ToArray();
            foreach (UnreadableWorkRow row in journal.Unreadable)
                warnings.Add($"Could not read durable watch '{row.Url}' ({row.Reason}); it was not restored and its journal entry was retained.");
            Dictionary<string, WorkResource> byUrl = durable.ToDictionary(item => item.Url, StringComparer.Ordinal);
            foreach (WorkResource saved in durable)
            {
                if (Resolve(saved.Url, out Resource? resolved) == AdmissionStatus.Added && resolved != null)
                    _workResources[resolved.Key] = saved;
                RestoreLegacyTargets(saved, resolved?.Thread, admission, token);
            }
            if (_workStore != null)
            {
                // The journal is authoritative; the JSON document is an idempotent projection.
                foreach (WorkResource saved in durable)
                {
                    if (saved.Intent != WorkIntent.Repairing
                        && (saved.Intent != WorkIntent.Watching || !(_persistSession || saved.ArchiveOnce))) continue;
                    AdmissionStatus status = Resolve(saved.Url, out Resource? resource);
                    if (resource == null) { warnings.Add($"Could not restore durable watch '{saved.Url}' ({status})."); continue; }
                    resources[resource.Key] = resource;
                    if (saved.IsThread) threads.Add(resource.Url); else boards.Add(resource.Url);
                }
                foreach (Resource resource in resources.Values.ToArray())
                {
                    if (byUrl.TryGetValue(resource.Url, out WorkResource? saved)
                        && saved.Intent is not (WorkIntent.Watching or WorkIntent.Repairing))
                    {
                        resources.Remove(resource.Key);
                        threads.Remove(resource.Url);
                        boards.Remove(resource.Url);
                    }
                }
                // An unreadable intent is unknown, not absent: never admit or re-create it at
                // generation 1. Its saved projection entry is kept for a later repair.
                foreach (Resource resource in resources.Values.ToArray())
                    if (unreadable.Contains(resource.Url)) resources.Remove(resource.Key);
            }
            HashSet<string> suppressedUrls = new HashSet<string>(StringComparer.Ordinal);
            _suppressed.Clear();
            InvalidateDiscovery();
            foreach (string url in loaded.Snapshot.SuppressedThreadUrls)
            {
                if (_workStore != null && byUrl.TryGetValue(url, out WorkResource? intent) && intent.Intent != WorkIntent.Suppressed)
                    continue;
                try
                {
                    AdmissionStatus status = Resolve(url, out Resource? resource);
                    if (resource?.Thread != null)
                    {
                        _suppressed.Add(resource.Key);
                        suppressedUrls.Add(resource.Url);
                        canonicalUrls[url] = resource.Url;
                    }
                    else { suppressedUrls.Add(url); warnings.Add($"Could not restore suppressed thread '{url}' ({status}); its saved entry was retained."); }
                }
                catch (Exception exception) { suppressedUrls.Add(url); warnings.Add($"Could not resolve suppressed thread '{url}': {exception.Message}"); }
            }
            if (_workStore != null)
            {
                foreach (WorkResource saved in durable.Where(item => item.IsThread && item.Intent == WorkIntent.Suppressed))
                    if (Resolve(saved.Url, out Resource? resolved) == AdmissionStatus.Added && resolved != null)
                    { _suppressed.Add(resolved.Key); suppressedUrls.Add(saved.Url); }
            }
            Dictionary<string, string> roots = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> entry in loaded.Snapshot.DownloadDirectories)
            {
                string canonical = canonicalUrls.TryGetValue(entry.Key, out string? mapped) ? mapped : entry.Key;
                roots[canonical] = entry.Value;
            }
            // Install every assignment before any provider starts and produces discoveries.
            foreach (Resource resource in resources.Values.Where(r => r.Board != null))
                roots.TryAdd(resource.Url, _outputDirectory);
            foreach (Resource resource in resources.Values.Where(r => r.Thread != null))
            {
                string boardUrl = resource.Thread!.Board.BoardUri.AbsoluteUri;
                string inherited = roots.TryGetValue(boardUrl, out string? boardRoot) ? boardRoot : _outputDirectory;
                roots.TryAdd(resource.Url, inherited);
            }
            foreach (Resource resource in resources.Values)
            {
                if (_workStore == null) break;
                if (!byUrl.TryGetValue(resource.Url, out WorkResource? saved))
                {
                    saved = CommitWorkIntent(new WorkResource { Url = resource.Url,
                        OutputRoot = roots[resource.Url], Generation = 1, Intent = WorkIntent.Watching,
                        IsThread = resource.Thread != null,
                        Discovered = loaded.Snapshot.DiscoveredThreadUrls.Contains(resource.Url, StringComparer.Ordinal) }, admission);
                }
                _workResources[resource.Key] = saved;
                roots[resource.Url] = saved.OutputRoot;
            }
            HashSet<string> discovered = loaded.Snapshot.DiscoveredThreadUrls
                .Select(url => canonicalUrls.TryGetValue(url, out string? canonical) ? canonical : url)
                .Where(threads.Contains).ToHashSet(StringComparer.Ordinal);
            SessionSnapshot normalized = new SessionSnapshot
            {
                ThreadUrls = threads.ToArray(), BoardUrls = boards.ToArray(), DiscoveredThreadUrls = discovered.ToArray(),
                SuppressedThreadUrls = suppressedUrls.ToArray(), DownloadDirectories = roots
            };
            bool missingAssignments = resources.Values.Any(resource =>
                !loaded.Snapshot.DownloadDirectories.TryGetValue(resource.Url, out string? savedRoot) || savedRoot != roots[resource.Url]);
            bool projectionChanged = missingAssignments
                || !threads.SetEquals(loaded.Snapshot.ThreadUrls)
                || !boards.SetEquals(loaded.Snapshot.BoardUrls)
                || !suppressedUrls.SetEquals(loaded.Snapshot.SuppressedThreadUrls)
                || !discovered.SetEquals(loaded.Snapshot.DiscoveredThreadUrls);
            if (_persistSession && !loaded.Recovered && projectionChanged)
            {
                // Migrate the entire valid legacy snapshot before activation, preserving
                // unsupported entries and suppressions. Recovery documents remain untouched.
                try { await SaveSessionAsync(normalized, admission).ConfigureAwait(false); }
                catch (Exception exception) when (_durableWork)
                { warnings.Add($"Session projection could not be saved: {exception.Message}"); }
            }
            _session = normalized;
            RefreshWorkCache(warnings, publish: false);
            PublishWorkCache();
            (long Connection, long Version, long CommittedWrites)? restoreJournalVersion =
                _workStore is WorkStateStore sqliteStore && !WorkStateAccess.For(_workStore).HasDirtyChanges
                    ? sqliteStore.ReadJournalVersion() : null;
            _restored = true;
            _restoreRequired = false;
            _restoreRamp = RestoreStartRamp<ResourceKey>.Create(RestoreStartWindow, resources.Values
                .Where(resource => resource.Thread != null && !_suppressed.Contains(resource.Key)).Select(resource => resource.Key));
            IReadOnlyDictionary<ResourceId, ArchiveWatchRegistrationResult>? preboundArchive = null;
            if (_contentRuntime != null && admission != null)
            {
                List<(BaseThread Thread, string OutputRoot)> batchThreads = new();
                foreach (Resource resource in resources.Values)
                {
                    if (resource.Thread is not BaseThread { SupportsContent: true } contentThread) continue;
                    if (_suppressed.Contains(resource.Key)) continue;
                    string root = roots[resource.Url];
                    if (ArchiveCleanupWait(resource, root) != null) continue;
                    if (_workStore != null && _workResources.TryGetValue(resource.Key, out WorkResource? preDurable)
                        && preDurable.ArchiveOnce && !SupportsArchiveOnce(resource)) continue;
                    batchThreads.Add((contentThread, root));
                }
                if (batchThreads.Count > 1)
                {
                    try
                    {
                        preboundArchive = await _contentRuntime.PrepareRestoredBatchAdmittedAsync(admission, batchThreads, token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException and not ObjectDisposedException)
                    {
                        // Keep per-watch failure isolation: fall back to individual binding so only the bad watch warns.
                        preboundArchive = null;
                    }
                }
            }
            bool allRestoredAdmitted = true;
            foreach (Resource resource in resources.Values)
            {
                if (resource.Thread != null && _suppressed.Contains(resource.Key)) continue;
                try
                {
                    added.Add(await AdmitAsync(resource, roots[resource.Url], persist: false, discovered: discovered.Contains(resource.Url),
                        admission: admission, restoreJournalVersion: restoreJournalVersion, preboundArchive: preboundArchive).ConfigureAwait(false));
                }
                catch (WatchSetupFailure failure)
                {
                    allRestoredAdmitted = false;
                    failedSetups.Add((resource.Url, failure));
                }
                catch (Exception exception)
                {
                    allRestoredAdmitted = false;
                    warnings.Add($"Could not start restored watch '{resource.Url}': {exception.Message}. Its saved entry was retained.");
                }
            }
            // No settled final snapshot text may survive restore in the long-lived resource map, even when a watch
            // could not be re-admitted. Unfinished one-time archives keep it for their retry.
            foreach (ResourceKey key in _workResources.Keys.ToArray())
                _workResources[key] = _workResources[key].RuntimeCopy();
            if (_workStore is WorkStateStore)
                lock (_state)
                    _startupPruneGenerations = journal.Resources.Where(resource => resource.Generation > 1)
                        .Select(resource => (resource.Url, resource.Generation)).ToArray();
            _restoredCleanJournalVersion = allRestoredAdmitted && restoreJournalVersion is { } clean
                && _workStore is WorkStateStore finalSqlite
                && !WorkStateAccess.For(_workStore).HasDirtyChanges
                && finalSqlite.ReadJournalVersion() == clean ? clean : null;
        }
        finally
        {
            _gate.Release();
            foreach (var (url, failure) in failedSetups)
            {
                Exception exception = await DrainFailedWatchSetupAsync(failure).ConfigureAwait(false);
                warnings.Add($"Could not start restored watch '{url}': {exception.Message}. Its saved entry was retained.");
            }
        }
        foreach (string warning in warnings) Warn(warning);
        if (added.Count > 0 || warnings.Count > 0) SignalChanged();
    }

    private void RestoreLegacyTargets(WorkResource owner, IThread? thread, ProfileAdmissionToken? admission, CancellationToken token)
    {
        // Completed resources may never have a live watch or another provider observation.
        if (owner.IsThread && owner.Intent != WorkIntent.Suppressed
            && _workCacheEntries.TryGetValue(owner.Url, out var cached) && cached.Generation == owner.Generation
            && (OperatingSystem.IsLinux() || cached.Snapshot.NeedsStorageCheck))
            _queue.RestoreLegacyTargets(thread, cached.Snapshot.Media, ConfirmedDownloadRoot, _outputDirectory, admission, token);
    }

    private WorkResource RecoverInterruptedRepair(WorkResource saved, ProfileAdmissionToken? admission)
    {
        if (saved.Intent != WorkIntent.Completed || !saved.IsThread || _workStore == null
            || !_workCacheEntries.TryGetValue(saved.Url, out var cached) || cached.Generation != saved.Generation
            || !cached.Snapshot.Media.Any(IsPendingRepair)) return saved;

        // A crash can separate the accepted media row from the thread intent commit.
        // Recheck this generation under its normal writer fence before binding the queue.
        var access = WorkStateAccess.For(_workStore);
        using var fence = access.Enter(saved.Url);
        if (access.FindResource(saved.Url) != saved) return saved;
        bool pending = _workStore is WorkStateStore journal
            ? journal.ScanMedia(saved.Url, saved.Generation, IsPendingRepair)
            : _workStore.LoadMedia(saved.Url, saved.Generation).Any(IsPendingRepair);
        if (!pending) return saved;
        return access.CommitStateUnderFence(saved with { Intent = WorkIntent.Repairing }, admission) ?? saved;

        static bool IsPendingRepair(MediaWork row) => row.ManualAttempt && !row.RequiresTargetConfirmation
            && row.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting;
    }

    public async Task ApplyOptionsAsync(SessionOptions options, bool persistSession, Action? commitSettings = null)
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        await ApplyOptionsAdmittedAsync(options, persistSession, commitSettings, admission).ConfigureAwait(false);
    }

    internal async Task ApplyOptionsAdmittedAsync(SessionOptions options, bool persistSession, Action? commitSettings, ProfileAdmissionToken? admission, bool reconfirmedRoot = false)
    {
        ValidateRegistryAdmission(admission);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        string nextRoot = Path.GetFullPath(options.DownloadPath);
        // A final Chan snapshot can enter _gate to save its terminal state.
        // Settings take the two gates in that same order.
        using IDisposable mediaAdmission = await _chanMediaAdmission.EnterAsync(CancellationToken.None).ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (persistSession && _restoreRequired && !_restored)
                throw new InvalidOperationException("Call RestoreAsync before applying persistent session options.");
            SessionSnapshot? previousDurable = null;
            if (persistSession && _sessionStore != null)
            {
                if (commitSettings != null) previousDurable = (await _sessionStore.LoadAsync().ConfigureAwait(false)).Snapshot;
                await SaveStoreSessionAsync(CopySnapshot(_session), admission).ConfigureAwait(false);
            }
            try { commitSettings?.Invoke(); }
            catch (Exception commitFailure)
            {
                if (previousDurable != null)
                {
                    try { await SaveStoreSessionAsync(previousDurable, admission).ConfigureAwait(false); }
                    catch (Exception rollbackFailure)
                    {
                        throw new AggregateException("Settings could not be committed and session rollback also failed.", commitFailure, rollbackFailure);
                    }
                }
                throw;
            }
            if (reconfirmedRoot || _confirmedDownloadRoot != options.ConfirmedDownloadRoot
                || !ProfileSnapshot.PathComparer.Equals(_outputDirectory, nextRoot))
                _queue.ResetAutomaticStorageChecks(cancel: false);
            Volatile.Write(ref _outputDirectory, nextRoot);
            bool checkTargets = options.ConfirmedDownloadRoot != null && (reconfirmedRoot || _confirmedDownloadRoot != options.ConfirmedDownloadRoot);
            _confirmedDownloadRoot = options.ConfirmedDownloadRoot;
            _queue.UpdateConcurrencyLimits(options.MaxParallelDownloads, options.ParallelDownloadsSafetyLimit, options.ParallelDownloadsPerSource);
            _queue.SetDownloadRetryPolicy(options.GetDownloadRetryPolicy());
            _queue.UpdateMaxBandwidth(options.BandwidthBytesPerSecond);
            Watch[] active;
            lock (_state) { active = _watches.Values.Where(w => !w.Stopping).ToArray(); }
            foreach (Watch watch in active)
            {
                if (watch.Thread != null) watch.Thread.UpdateMonitoringInterval(options.RecheckInterval);
                else if (watch.Board is { } board)
                    board.UpdateMonitoringInterval(ResolveBoardMonitoringInterval(board, options.RecheckInterval));
            }
            _threadInterval = options.RecheckInterval;
            _boardInterval = options.RecheckInterval;
            _persistSession = persistSession;
            if (!persistSession) _restoreRequired = false;
            if (checkTargets && options.ConfirmedDownloadRoot is { } confirmed)
            {
                long epoch = _queue.StorageCheckEpoch;
                Track(_ => QueueReconfirmedTargetsAsync(confirmed, epoch));
            }
        }
        finally { _gate.Release(); }
    }

    private async Task QueueReconfirmedTargetsAsync(DownloadRootBinding root, long epoch)
    {
        // Snapshot immutable media rows and resolve watch handles. Neither this worker's enumeration
        // nor the lane's file checks occupy the settings command.
        List<(IThread? Thread, IReadOnlyList<MediaWork> Rows)> selected = [];
        using (await _gate.EnterAsync(_queue.StoppingToken).ConfigureAwait(false))
        {
            if (_stopping || _confirmedDownloadRoot != root || epoch != _queue.StorageCheckEpoch) return;
            RefreshWorkCache();
            foreach (var cached in _workCacheEntries.Values)
            {
                var snapshot = cached.Snapshot;
                if (snapshot.Intent == WorkIntent.Suppressed || !OperatingSystem.IsLinux() && !snapshot.NeedsStorageCheck) continue;
                Resolve(snapshot.Url, out Resource? resource);
                if (resource != null && _archiveCleanupReservations.ContainsKey(resource.Key)) continue;
                selected.Add((LiveStorageThread(resource, out _) ?? resource?.Thread, snapshot.Media));
            }
        }
        foreach (var (thread, rows) in selected) _queue.QueueLegacyTargets(thread, rows, root, epoch);
    }

    // Caller holds the gate. Reserve the exclusive owner before changing durable or watch state.
    private async Task<AdmissionResult> AdmitAsync(Resource resource, string outputRoot, bool persist, bool discovered = false,
        ProfileAdmissionToken? admission = null, bool archiveOnce = false,
        (long Connection, long Version, long CommittedWrites)? restoreJournalVersion = null,
        IReadOnlyDictionary<ResourceId, ArchiveWatchRegistrationResult>? preboundArchive = null)
    {
        if (ArchiveCleanupWait(resource, outputRoot) != null)
            throw new InvalidOperationException("The archived resource is reserved for cleanup.");
        Watch watch = new Watch { Thread = resource.Thread, Board = resource.Board, OutputRoot = outputRoot };
        IDisposable ownerRegistration = RegisterWatchOwner(resource, watch, _producerEpoch);
        watch.OwnerRegistration = ownerRegistration;
        try { return await AdmitOwnedAsync(resource, watch, persist, discovered, admission, archiveOnce, restoreJournalVersion, preboundArchive).ConfigureAwait(false); }
        catch when (!watch.Stopping)
        {
            // A pre-activation commit failure releases the reservation without cancelling the resource.
            ownerRegistration.Dispose();
            throw;
        }
    }

    // Ownership is reserved; durable intent still precedes activation and public success.
    private async Task<AdmissionResult> AdmitOwnedAsync(Resource resource, Watch watch, bool persist, bool discovered,
        ProfileAdmissionToken? admission, bool archiveOnce,
        (long Connection, long Version, long CommittedWrites)? restoreJournalVersion = null,
        IReadOnlyDictionary<ResourceId, ArchiveWatchRegistrationResult>? preboundArchive = null)
    {
        string outputRoot = watch.OutputRoot;
        SessionSnapshot previous = _session;
        bool previouslySuppressed = _suppressed.Contains(resource.Key);
        WorkResource? durable = null;
        if (persist)
        {
            SessionSnapshot next = AdmissionSnapshot(resource, outputRoot, discovered);
            // Without a durable work authority, the session commit remains the admission barrier.
            if (!_durableWork) await SaveSessionAsync(next, admission).ConfigureAwait(false);
            if (_workStore != null)
            {
                _workResources.TryGetValue(resource.Key, out WorkResource? old);
                old ??= WorkStateAccess.For(_workStore).FindResource(resource.Url);
                durable = CommitWorkIntent(new WorkResource { Url = resource.Url, OutputRoot = outputRoot,
                    Generation = (old?.Generation ?? 0) + 1, Intent = WorkIntent.Watching,
                    IsThread = resource.Thread != null, Discovered = discovered, ArchiveOnce = archiveOnce, CapturePending = archiveOnce }, admission);
                _workResources[resource.Key] = durable;
            }
            if (_durableWork)
            {
                try { await SaveSessionAsync(next, admission).ConfigureAwait(false); }
                catch (Exception exception) { Warn($"Session projection could not be saved: {exception.Message}"); }
            }
            _session = next;
            _hasMutations = true;
            if (resource.Thread != null) _suppressed.Remove(resource.Key);
        }
        lock (_state) { _watches.Add(resource.Key, watch); }
        try
        {
            if (resource.Thread != null)
            {
                if (resource.Thread is BaseThread { RoutesChanMedia: true } routedThread)
                    routedThread.SetChanMediaRouting(() => Volatile.Read(ref _outputDirectory), () => ConfirmedDownloadRoot, _chanMediaAdmission.EnterAsync,
                        token => BeforeChanMediaAdmission?.Invoke(token) ?? Task.CompletedTask, _durableWork);
                if (_workStore != null)
                {
                    durable ??= _workResources[resource.Key];
                    if (durable.ArchiveOnce && !SupportsArchiveOnce(resource))
                        throw new NotSupportedException("The saved one-time request requires thread archive services.");
                    if (resource.Thread is BaseThread durableThread)
                    {
                        string url = resource.Url;
                        durableThread.ReadJournalWork = () => Volatile.Read(ref _workCacheByUrl).GetValueOrDefault(url);
                        durableThread.SetTimeProvider(_queue.Clock);
                        // A settled row keeps only a runtime copy in the map. Re-admission (retry, un-suppress) reads
                        // the one row back so the watch still gets its final snapshot; the map itself stays trimmed.
                        WorkResource restore = durable;
                        if (restore.FinalSnapshotJson == null && restore.Source != ThreadSourceStateValue.Active
                            && _workStore != null)
                            restore = WorkStateAccess.For(_workStore).FindResource(resource.Url) ?? restore;
                        durableThread.RestoreDurableState(restore);
                    }
                }
                if (_contentRuntime != null && resource.Thread is BaseThread { SupportsContent: true } contentThread)
                {
                    ProfileAdmissionToken requiredAdmission = admission
                        ?? throw new InvalidOperationException("Profile content requires its accepted command admission.");
                    ResourceId contentId = new ResourceId(contentThread.Board.ImageBoard.Name, contentThread.Board.BoardCode, contentThread.ThreadId);
                    if (!persist && preboundArchive != null && preboundArchive.TryGetValue(contentId, out ArchiveWatchRegistrationResult? prebound))
                        _contentRuntime.AttachPreboundAdmitted(requiredAdmission, contentThread, prebound);
                    else
                        await _contentRuntime.BindAdmittedAsync(requiredAdmission, contentThread, outputRoot, restored: !persist)
                            .ConfigureAwait(false);
                }
                // Bind captured decisions before restoring media work; resumed transfers use the same rule path.
                if (durable != null)
                {
                    IReadOnlyList<MediaWork>? preloadedMedia = !persist
                        && restoreJournalVersion is { } expectedVersion
                        && _workStore is WorkStateStore sqlite
                        && _workCacheEntries.TryGetValue(resource.Url, out WorkCacheEntry? cached)
                        && cached.Generation == durable.Generation
                        && sqlite.ReadJournalVersion() == expectedVersion
                        ? cached.Snapshot.Media : null;
                    _queue.BindWork(resource.Thread, durable, preloadedMedia);
                }
                // The watch owns the parsed final snapshot now. Keeping the durable text here as well multiplied it
                // by every thread. An unfinished one-time archive keeps it until its capture is settled.
                if (durable != null) _workResources[resource.Key] = durable.RuntimeCopy();
                if (resource.Thread is BaseThread thread)
                    SeedThreadEndgame(thread);
                // Thread notifications are coalesced and carry no property name. Request progress and routine
                // recheck flips only refresh the projection; a completion scan follows actual state changes (and
                // every queue change, which reports a drained watch).
                watch.StateHandler = resource.Thread is BaseThread observed
                    ? (_, _) =>
                    {
                        long version = observed.StateVersion;
                        if (Interlocked.Exchange(ref watch.SeenStateVersion, version) != version) SignalChanged();
                        else _stateChanges.Signal();
                    }
                    : (_, _) => SignalChanged();
                resource.Thread.PropertyChanged += watch.StateHandler;
                _queue.SetThreadPriority(resource.Thread, discovered ? DownloadPriority.BoardDiscovery : DownloadPriority.Manual);
                if (ProducersMayRun) StartWatchProducer(resource.Key, watch);
            }
            else
            {
                watch.StateHandler = (_, _) => SignalChanged();
                resource.Board!.PropertyChanged += watch.StateHandler;
                if (resource.Board is BaseBoard baseBoard)
                {
                    baseBoard.AttachSessionQueue(_queue);
                    if (CatalogEndgameSource.Supports(baseBoard.ImageBoard.Name))
                        baseBoard.CatalogPagesChanged = pages => PublishBoardEndgame(watch, pages);
                    baseBoard.WatchGeneration = (durable ?? _workResources.GetValueOrDefault(resource.Key))?.Generation ?? 0;
                    baseBoard.DiscoveryRevision = () => DiscoveryRevision;
                }
                if (ProducersMayRun) StartWatchProducer(resource.Key, watch);
                resource.Board.UpdateMonitoringInterval(ResolveBoardMonitoringInterval(resource.Board, _boardInterval));
            }
            lock (_state) { watch.Ready = true; }
            return new AdmissionResult(AdmissionStatus.Added, resource.Thread, resource.Board);
        }
        catch (Exception setupFailure)
        {
            List<Exception> failures = new List<Exception> { setupFailure };
            // Keep both the watch and its owner reserved until the producer is drained.
            // Shutdown can join this attempt, or retry it if the stop fails.
            lock (_state) watch.StopAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try { DetachObservers(watch); }
            catch (Exception cleanupFailure) { failures.Add(cleanupFailure); }
            if (persist && !_durableWork)
            {
                try
                {
                    await SaveSessionAsync(previous, admission).ConfigureAwait(false);
                    _session = previous;
                    if (previouslySuppressed) _suppressed.Add(resource.Key);
                }
                catch (Exception rollbackFailure) { failures.Add(rollbackFailure); }
            }
            throw new WatchSetupFailure(resource.Key, watch, failures);
        }
    }

    // A partially started monitor may need either gate to finish its callbacks.
    private async Task<Exception> DrainFailedWatchSetupAsync(WatchSetupFailure failure)
    {
        try { await DrainRetiringWatchAsync(failure.Key, failure.Watch).ConfigureAwait(false); }
        catch (Exception cleanupFailure) { failure.Failures.Add(cleanupFailure); }
        return failure.Failures.Count == 1 ? failure.Failures[0]
            : new AggregateException("Watch setup failed and cleanup or session rollback also failed.", failure.Failures);
    }

    private async Task AdmitDiscoveryAsync(Watch parent, IThread thread, ProfileAdmissionToken? admission, CancellationToken cancellationToken)
    {
        AdmissionResult? result = null;
        try
        {
            using var gate = await _gate.EnterAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (_stopping || parent.Stopping) return;
            ResourceKey boardKey = Key(parent.Board!);
            ResourceKey threadKey = Key(thread);
            lock (_state)
            {
                if (!_watches.TryGetValue(boardKey, out Watch? current) || !ReferenceEquals(current, parent) || _watches.ContainsKey(threadKey)) return;
            }
            Resource resource = new Resource(threadKey, thread.ThreadUri.AbsoluteUri, thread, null);
            string outputRoot = _outputDirectory;
            // A cleanup reservation ends later; report this thread again on the next unchanged catalog.
            if (ArchiveCleanupWait(resource, outputRoot) != null) { InvalidateDiscovery(); return; }
            if (!AllowsBoardDiscovery(parent.Board!, thread)) return;
            if (_suppressed.Contains(threadKey)) return;
            if (_workResources.TryGetValue(threadKey, out WorkResource? prior)
                && (prior.ArchiveOnce || prior.Intent is WorkIntent.Completed or WorkIntent.Repairing or WorkIntent.Suppressed)) return;
            result = await AdmitAsync(resource, outputRoot, persist: true, discovered: true, admission: admission).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Exception failure = exception is WatchSetupFailure setup
                ? await DrainFailedWatchSetupAsync(setup).ConfigureAwait(false) : exception;
            if (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                InvalidateDiscovery();
                Warn($"Session change failed: {failure.Message}");
            }
            if (!ReferenceEquals(failure, exception)) ExceptionDispatchInfo.Throw(failure);
            throw;
        }
        if (result != null) SignalChanged();
    }

    private async Task CommitSourceEndAsync(ResourceKey key, IThread thread, ThreadSourceState state, DateTimeOffset observed,
        CapturedThreadSnapshot? finalSnapshot, ProfileAdmissionToken? admission, CancellationToken cancellationToken)
    {
        if (_workStore == null) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_watches.TryGetValue(key, out Watch? watch) || !ReferenceEquals(watch.Thread, thread) || watch.Stopping
                || !_workResources.TryGetValue(key, out WorkResource? current)) return;
            WorkResource? committed = CommitWorkEnd(current.Url, current.Generation,
                state == ThreadSourceState.Archived ? ThreadSourceStateValue.Archived : ThreadSourceStateValue.NotFound,
                observed, finalSnapshot == null ? null : JsonSerializer.Serialize(finalSnapshot), admission);
            if (committed == null) return;
            _workResources[key] = committed.RuntimeCopy();
            _queue.UpdateWorkOwner(thread, committed);
        }
        finally { _gate.Release(); }
        SignalChanged();
    }

    private async Task CommitCaptureSettledAsync(ResourceKey key, IThread thread, ProfileAdmissionToken? admission)
    {
        if (_workStore == null) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_watches.TryGetValue(key, out Watch? watch) || !ReferenceEquals(watch.Thread, thread) || watch.Stopping
                || !_workResources.TryGetValue(key, out WorkResource? current) || !current.CapturePending) return;
            WorkResource? committed = CommitWorkState(current with { CapturePending = false }, admission);
            if (committed != null) { _workResources[key] = committed.RuntimeCopy(); _queue.UpdateWorkOwner(thread, committed); }
        }
        finally { _gate.Release(); }
        SignalChanged();
    }

    public CheckRequestStatus RequestCheck(IThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        return RequestCheck(Key(thread), thread, null);
    }

    /// <summary>One explicit outer media attempt; it never starts a new source watch or end window.</summary>
    public int RetryMissingMedia(IThread thread, string? mediaIdentifier = null)
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        return RetryMissingMediaAdmitted(thread, mediaIdentifier, admission);
    }

    internal int RetryMissingMediaAdmitted(IThread thread, string? mediaIdentifier, ProfileAdmissionToken? admission,
        IReadOnlyDictionary<MediaWork, string>? confirmedTargets = null, MediaWork? selectedFile = null)
    {
        ValidateRegistryAdmission(admission);
        ArgumentNullException.ThrowIfNull(thread);
        lock (_state)
        {
            if (_stopping || !_watches.TryGetValue(Key(thread), out Watch? watch) || !ReferenceEquals(watch.Thread, thread)
                || watch.Stopping || !watch.Ready) return 0;
        }
        BeforeLiveMediaRetry?.Invoke();
        return _queue.RequestMediaRetryAdmitted(thread, mediaIdentifier, admission, confirmedTargets, liveOnly: true, selectedFile: selectedFile);
    }

    /// <summary>Repairs a completed thread from saved retrieval metadata without polling its endpoint.</summary>
    /// <remarks>If a previous watch is retiring, waits for its stop before rechecking eligibility.</remarks>
    public async Task<int> RetryCompletedMediaAsync(string threadUrl, string? mediaIdentifier = null)
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        return await RetryCompletedMediaAdmittedAsync(threadUrl, mediaIdentifier, admission).ConfigureAwait(false);
    }

    internal async Task<int> RetryCompletedMediaAdmittedAsync(string threadUrl, string? mediaIdentifier, ProfileAdmissionToken? admission,
        IReadOnlyDictionary<MediaWork, string>? confirmedTargets = null)
    {
        while (true)
        {
            ValidateRegistryAdmission(admission);
            if (_workStore == null) return 0;
            Task stopping;
            (ResourceKey Key, Watch Watch)? retiring = null;
            try
            {
                using var gate = await _gate.EnterAsync(CancellationToken.None).ConfigureAwait(false);
                ObjectDisposedException.ThrowIf(_stopping, this);
                if (Resolve(threadUrl, out Resource? resource) != AdmissionStatus.Added || resource?.Thread == null) return 0;
                if (_archiveCleanupReservations.ContainsKey(resource.Key)) return 0;
                Watch? existing;
                lock (_state) _watches.TryGetValue(resource.Key, out existing);
                if (existing == null)
                {
                    if (!_workResources.TryGetValue(resource.Key, out WorkResource? state))
                    {
                        state = WorkStateAccess.For(_workStore).FindResource(resource.Url);
                        if (state == null) return 0;
                        state = state.RuntimeCopy();
                        _workResources[resource.Key] = state;
                    }
                    if (state.Intent != WorkIntent.Completed || ArchiveCleanupWait(resource, state.OutputRoot) != null) return 0;
                    bool admitted = false;
                    try
                    {
                        // Bind the still-completed authority first: an empty/rejected selection is only a passive
                        // eligibility probe and must not persist a Repairing watch that no accepted attempt owns.
                        await AdmitAsync(resource, state.OutputRoot, persist: false, admission: admission).ConfigureAwait(false);
                        admitted = true;
                        int accepted = _queue.RequestMediaRetryAdmitted(resource.Thread, mediaIdentifier, admission, confirmedTargets);
                        if (accepted == 0) return 0;
                        WorkResource? repairing = CommitWorkState(state with { Intent = WorkIntent.Repairing }, admission);
                        if (repairing == null) return 0;
                        _workResources[resource.Key] = repairing;
                        _queue.UpdateWorkOwner(resource.Thread, repairing);
                        return accepted;
                    }
                    finally
                    {
                        // Without durable Repairing authority, retire the temporary watch and any tentatively accepted rows.
                        if (admitted && (!_workResources.TryGetValue(resource.Key, out WorkResource? current)
                                || current.Intent != WorkIntent.Repairing))
                        {
                            Watch watch;
                            lock (_state)
                            {
                                watch = _watches[resource.Key];
                                watch.StopAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
                            }
                            retiring = (resource.Key, watch);
                            DetachObservers(watch);
                        }
                    }
                }
                if (existing.StopAttempt is not { } stop) return 0;
                stopping = stop.Task;
            }
            catch (WatchSetupFailure failure)
            {
                ExceptionDispatchInfo.Throw(await DrainFailedWatchSetupAsync(failure).ConfigureAwait(false));
                throw;
            }
            finally
            {
                // Terminal monitor callbacks can need _gate even on an already completed thread.
                if (retiring is { } rollback) await DrainRetiringWatchAsync(rollback.Key, rollback.Watch).ConfigureAwait(false);
            }
            // A different media selection may still be eligible once the old watch has drained.
            await stopping.ConfigureAwait(false);
        }
    }

    public CheckRequestStatus RequestCheck(IBoard board)
    {
        ArgumentNullException.ThrowIfNull(board);
        return RequestCheck(Key(board), null, board);
    }

    private CheckRequestStatus RequestCheck(ResourceKey key, IThread? thread, IBoard? board)
    {
        lock (_state)
        {
            if (_stopping) return CheckRequestStatus.Stopping;
            if (!_watches.TryGetValue(key, out Watch? watch) || !watch.Ready || watch.Stopping
                || !ReferenceEquals(watch.Thread, thread) || !ReferenceEquals(watch.Board, board)) return CheckRequestStatus.Stale;
            if (_queue.IsPaused || !ProducersMayRun
                || _standaloneStartup != null && !_standaloneStartupSucceeded) return CheckRequestStatus.Paused;
            // Optional contract only signals a lifetime; no provider work runs under this lock.
            ICheckRequestSource? checks = (object?)thread as ICheckRequestSource ?? board as ICheckRequestSource;
            return checks?.RequestCheck() ?? CheckRequestStatus.Unsupported;
        }
    }

    public async Task RemoveThreadAsync(IThread thread)
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        await RemoveThreadAdmittedAsync(thread, admission).ConfigureAwait(false);
    }
    internal Task RemoveThreadAdmittedAsync(IThread thread, ProfileAdmissionToken? admission)
    {
        ValidateRegistryAdmission(admission);
        ArgumentNullException.ThrowIfNull(thread);
        return RemoveAsync(Key(thread), thread, null, admission: admission);
    }
    public async Task RemoveBoardAsync(IBoard board)
    {
        using ProfileAdmissionToken? admission = EnterRegistryWriter();
        await RemoveBoardAdmittedAsync(board, admission).ConfigureAwait(false);
    }
    internal Task RemoveBoardAdmittedAsync(IBoard board, ProfileAdmissionToken? admission)
    {
        ValidateRegistryAdmission(admission);
        ArgumentNullException.ThrowIfNull(board);
        return RemoveAsync(Key(board), null, board, admission: admission);
    }

    private async Task RemoveAsync(ResourceKey key, IThread? thread, IBoard? board, bool shutdown = false,
        ProfileAdmissionToken? admission = null, bool retryFailedStop = false)
    {
        Watch? watch;
        Task? alreadyStopping = null;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping && !shutdown, this);
            lock (_state)
            {
                if (!_watches.TryGetValue(key, out watch) || !ReferenceEquals(watch.Thread, thread) || !ReferenceEquals(watch.Board, board)) return;
                alreadyStopping = watch.StopAttempt?.Task;
            }
            if (alreadyStopping == null)
            {
                if (!shutdown)
                {
                    string url = thread?.ThreadUri.AbsoluteUri ?? board!.BoardUri.AbsoluteUri;
                    SessionSnapshot next = RemovalSnapshot(url, thread != null);
                    if (!_durableWork) await SaveSessionAsync(next, admission).ConfigureAwait(false);
                    if (_workStore != null && _workResources.TryGetValue(key, out WorkResource? previous))
                    {
                        if (thread != null) _queue.RetireWorkOwner(thread);
                        try
                        {
                            WorkResource suppressed = CommitWorkIntent(previous with
                            { Generation = previous.Generation + 1, Intent = WorkIntent.Suppressed }, admission);
                            _workResources[key] = suppressed;
                        }
                        catch
                        {
                            // A failed removal has not committed new authority and keeps its watch.
                            if (thread != null) _queue.RestoreWorkOwner(thread);
                            throw;
                        }
                    }
                    if (_durableWork)
                    {
                        try { await SaveSessionAsync(next, admission).ConfigureAwait(false); }
                        catch (Exception exception) { Warn($"Session projection could not be saved: {exception.Message}"); }
                    }
                    _session = next;
                    _hasMutations = true;
                    if (thread != null) _suppressed.Add(key);
                }
                lock (_state)
                {
                    if (watch.CatalogPages is not null) PublishBoardEndgame(watch, null);
                    watch.StopAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                DetachObservers(watch);
            }
        }
        finally { _gate.Release(); }
        if (alreadyStopping != null)
        {
            try { await alreadyStopping.ConfigureAwait(false); return; }
            catch when (retryFailedStop)
            {
                // Only StopCore retries a failed retirement, once, after joining the previous attempt.
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    lock (_state) watch!.StopAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                finally { _gate.Release(); }
            }
        }
        await DrainRetiringWatchAsync(key, watch!).ConfigureAwait(false);
    }

    private async Task DrainRetiringWatchAsync(ResourceKey key, Watch watch)
    {
        TaskCompletionSource attempt = watch.StopAttempt!;
        try
        {
            await StopWatchAsync(watch).ConfigureAwait(false);
            watch.OwnerRegistration?.Dispose();
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_state) { _watches.Remove(key); }
                InvalidateDiscovery();
                attempt.SetResult();
            }
            finally { _gate.Release(); }
        }
        catch (Exception exception) { attempt.SetException(exception); }
        SignalChanged();
        await attempt.Task.ConfigureAwait(false);
    }

    private Task StopWatchAsync(Watch watch)
    {
        if (watch.Thread == null) return StopWatchProducerAsync(watch);
        Task cancelled = _queue.CancelDownloadsForThreadAsync(watch.Thread);
        Task stopped;
        try { stopped = StopWatchProducerAsync(watch); }
        catch (Exception exception) { stopped = Task.FromException(exception); }
        return Task.WhenAll(cancelled, stopped);
    }

    private SessionSnapshot AdmissionSnapshot(Resource resource, string root, bool discovered)
    {
        SessionSnapshot next = CopySnapshot(_session);
        if (resource.Thread != null)
        {
            next.ThreadUrls = next.ThreadUrls.Append(resource.Url).Distinct(StringComparer.Ordinal).ToArray();
            if (discovered) next.DiscoveredThreadUrls = next.DiscoveredThreadUrls.Append(resource.Url).Distinct(StringComparer.Ordinal).ToArray();
            next.SuppressedThreadUrls = next.SuppressedThreadUrls.Where(url => url != resource.Url).ToArray();
        }
        else next.BoardUrls = next.BoardUrls.Append(resource.Url).Distinct(StringComparer.Ordinal).ToArray();
        next.DownloadDirectories[resource.Url] = root;
        return next;
    }

    private SessionSnapshot RemovalSnapshot(string url, bool thread)
    {
        SessionSnapshot next = CopySnapshot(_session);
        if (thread)
        {
            next.ThreadUrls = next.ThreadUrls.Where(value => value != url).ToArray();
            next.DiscoveredThreadUrls = next.DiscoveredThreadUrls.Where(value => value != url).ToArray();
            next.SuppressedThreadUrls = next.SuppressedThreadUrls.Append(url).Distinct(StringComparer.Ordinal).ToArray();
        }
        else next.BoardUrls = next.BoardUrls.Where(value => value != url).ToArray();
        next.DownloadDirectories.Remove(url);
        return next;
    }

    private Task SaveSessionAsync(SessionSnapshot snapshot, ProfileAdmissionToken? admission)
        => _persistSession && _sessionStore != null ? SaveStoreSessionAsync(CopySnapshot(snapshot), admission) : Task.CompletedTask;

    private Task SaveStoreSessionAsync(SessionSnapshot snapshot, ProfileAdmissionToken? admission)
        => _sessionStore is IAdmittedSessionStore admitted && admission != null
            ? admitted.SaveAdmittedAsync(snapshot, admission) : _sessionStore!.SaveAsync(snapshot);

    private void EnsureRestoredForPersistence()
    {
        if (_persistSession && _restoreRequired && !_restored)
            throw new InvalidOperationException("Call RestoreAsync before adding persistent session watches.");
    }

    private static SessionSnapshot CopySnapshot(SessionSnapshot snapshot) => new SessionSnapshot
    {
        SchemaVersion = snapshot.SchemaVersion,
        ThreadUrls = snapshot.ThreadUrls.ToArray(), BoardUrls = snapshot.BoardUrls.ToArray(),
        DiscoveredThreadUrls = snapshot.DiscoveredThreadUrls.ToArray(),
        SuppressedThreadUrls = snapshot.SuppressedThreadUrls.ToArray(),
        DownloadDirectories = new Dictionary<string, string>(snapshot.DownloadDirectories, StringComparer.Ordinal)
    };

    private HashSet<string> NormalizeRestoredUrls(IEnumerable<string> urls, bool threads,
        Dictionary<ResourceKey, Resource> resources, Dictionary<string, string> canonicalUrls, List<string> warnings)
    {
        HashSet<string> normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (string url in urls)
        {
            try
            {
                AdmissionStatus status = Resolve(url, out Resource? resource);
                if (resource != null && (resource.Thread != null) == threads)
                {
                    normalized.Add(resource.Url);
                    canonicalUrls[url] = resource.Url;
                    resources.TryAdd(resource.Key, resource);
                }
                else { normalized.Add(url); warnings.Add($"Could not restore watch '{url}' ({status}); its saved entry was retained."); }
            }
            catch (Exception exception) { normalized.Add(url); warnings.Add($"Could not resolve watch '{url}': {exception.Message}. Its saved entry was retained."); }
        }
        return normalized;
    }

    private AdmissionStatus Resolve(string url, out Resource? resource) => Resolve(url, out resource, out _);

    private AdmissionStatus Resolve(string url, out Resource? resource, out bool isArchiveThread)
    {
        resource = null;
        isArchiveThread = false;
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || !string.IsNullOrEmpty(uri.UserInfo))
            return AdmissionStatus.Invalid;
        IImageBoard? provider = _providers.FirstOrDefault(p => p.CanHandle(uri));
        if (provider == null) return AdmissionStatus.Unsupported;
        if (provider.IsThreadUri(uri))
        {
            isArchiveThread = provider is BaseImageBoard imageBoard && imageBoard.IsArchiveThreadUri(uri);
            IThread thread = provider.GetThread(uri);
            resource = new Resource(Key(thread), thread.ThreadUri.AbsoluteUri, thread, null);
        }
        else if (provider.IsBoardUri(uri))
        {
            IBoard board = provider.GetBoard(uri);
            resource = new Resource(Key(board), board.BoardUri.AbsoluteUri, null, board);
        }
        else return AdmissionStatus.Invalid;
        return AdmissionStatus.Added;
    }

    private static void DetachObservers(Watch watch)
    {
        if (watch.Board is BaseBoard board) board.CatalogPagesChanged = null;
        if (watch.StateHandler != null)
        {
            if (watch.Thread != null) watch.Thread.PropertyChanged -= watch.StateHandler;
            if (watch.Board != null) watch.Board.PropertyChanged -= watch.StateHandler;
        }
    }

    public Task StopAsync()
    {
        CloseProducerIngress();
        RequestStandaloneStartupStop();
        lock (_shutdownLock) { return _shutdown ??= StopCoreAsync(); }
    }

    private async Task StopCoreAsync()
    {
        await WaitForStandaloneStartupWorkAsync().ConfigureAwait(false);
        Watch[] watches;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_state) { _stopping = true; watches = _watches.Values.ToArray(); }
        }
        finally { _gate.Release(); }
        Task queueStopped = _queue.StopAllAsync();
        Task[] removals = watches.Select(w => w.Thread != null
            ? RemoveAsync(Key(w.Thread), w.Thread, null, shutdown: true, retryFailedStop: true)
            : RemoveAsync(Key(w.Board!), null, w.Board, shutdown: true, retryFailedStop: true)).ToArray();
        await Task.WhenAll(removals.Append(queueStopped)).ConfigureAwait(false);
        Task[] background;
        lock (_state) { background = _backgroundTasks.ToArray(); }
        await Task.WhenAll(background).ConfigureAwait(false);
        await ReleaseStoppedEpochAsync().ConfigureAwait(false);
    }

    private bool Track(Func<ProfileAdmissionToken?, Task> operation, ProfileProducerEpoch? expectedEpoch = null,
        TaskCompletionSource? completion = null)
    {
        lock (_state)
        {
            if (!_producerIngress || _stopping || BoundProfileLease != null && _producerEpoch == null || expectedEpoch != null && !ReferenceEquals(expectedEpoch, _producerEpoch)) return false;
            completion ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            _backgroundTasks.Add(completion.Task); // Registration precedes dispatch and close.
            _ = RunTrackedAsync(_producerEpoch, operation, completion);
            return true;
        }
    }

    private async Task RunTrackedAsync(ProfileProducerEpoch? epoch, Func<ProfileAdmissionToken?, Task> operation,
        TaskCompletionSource completion)
    {
        try
        {
            // Acquire synchronously while Track still holds _state, then retain the use through the callback.
            using ProfileProducerEpoch.Use? use = epoch?.Enter();
            await Task.Run(() => operation(use?.Admission)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Session callback failed");
            Warn($"Session change failed: {exception.Message}", scheduleCompletion: false);
        }
        finally
        {
            lock (_state) _backgroundTasks.Remove(completion.Task);
            completion.TrySetResult();
        }
    }

    internal void SetCompletionWindowVisible(bool visible) => _completionWindowVisible = visible;

    internal void SetCompletionScanSpacing(int visibleMilliseconds, int trayMilliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(visibleMilliseconds, CompletionScanVisibleMillisecondsMinimum);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(visibleMilliseconds, CompletionScanVisibleMillisecondsMaximum);
        ArgumentOutOfRangeException.ThrowIfLessThan(trayMilliseconds, CompletionScanTrayMillisecondsMinimum);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trayMilliseconds, CompletionScanTrayMillisecondsMaximum);
        _completionScanVisibleMilliseconds = visibleMilliseconds;
        _completionScanTrayMilliseconds = trayMilliseconds;
    }

    private void SignalChanged()
    {
        if (_workStore == null || _stopping)
        {
            _stateChanges.Signal();
            return;
        }
        Interlocked.Increment(ref _completionScanVersion);
        if (Interlocked.Exchange(ref _completionScanQueued, 1) == 0)
            if (!Track(async admission =>
            {
                int scanned = 0;
                try
                {
                    do
                    {
                        if (_lastCompletionScanEnd is long last)
                        {
                            // Sample the current policy for this wait. Changes do not cancel or postpone an
                            // already scheduled wakeup, and signals during the wait coalesce into that scan.
                            int spacing = _completionWindowVisible ? _completionScanVisibleMilliseconds : _completionScanTrayMilliseconds;
                            TimeSpan remaining = TimeSpan.FromMilliseconds(spacing) - CompletionScanClock.GetElapsedTime(last);
                            if (remaining > TimeSpan.Zero)
                                await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)),
                                    CompletionScanClock, _queue.StoppingToken).ConfigureAwait(false);
                        }
                        scanned = Volatile.Read(ref _completionScanVersion);
                        await TryCompleteAsync(admission).ConfigureAwait(false);
                        _lastCompletionScanEnd = CompletionScanClock.GetTimestamp();
                    } while (!_stopping && scanned != Volatile.Read(ref _completionScanVersion));
                }
                catch (OperationCanceledException) when (_queue.StoppingToken.IsCancellationRequested)
                {
                    scanned = Volatile.Read(ref _completionScanVersion);
                }
                catch (Exception exception)
                {
                    // A failed durable completion is blocked work, not a self-triggering retry loop.
                    scanned = Volatile.Read(ref _completionScanVersion);
                    Warn($"Completion could not be committed: {exception.Message}", scheduleCompletion: false);
                }
                finally
                {
                    Volatile.Write(ref _completionScanQueued, 0);
                    // A completion arriving during the scan must not lose its only wakeup.
                    if (!_stopping && scanned != Volatile.Read(ref _completionScanVersion)) SignalChanged();
                }
            })) Volatile.Write(ref _completionScanQueued, 0);
    }

    private async Task TryCompleteAsync(ProfileAdmissionToken? admission)
    {
        if (BeforeCompletionScan is { } beforeScan) await beforeScan().ConfigureAwait(false);
        List<(ResourceKey Key, Watch Watch)> completed = new();
        bool refreshed = false;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_stopping || _workStore == null) return;
            RefreshWorkCache();
            refreshed = true;
            List<(ResourceKey Key, WorkResource State, Watch Watch)> candidates = new();
            foreach (KeyValuePair<ResourceKey, WorkResource> entry in _workResources)
            {
                WorkResource state = entry.Value;
                if (state.Intent is not (WorkIntent.Watching or WorkIntent.Repairing)
                    || state.Source == ThreadSourceStateValue.Active && !state.ArchiveOnce
                    || state.CapturePending || state.ArchiveOnceFailure != null) continue;
                if (!_watches.TryGetValue(entry.Key, out Watch? watch) || watch.Thread == null || watch.Stopping) continue;
                candidates.Add((entry.Key, state, watch));
            }
            if (candidates.Count == 0) return;
            IReadOnlyDictionary<IThread, DownloadCounts> countsByThread =
                _queue.GetThreadCounts(candidates.Select(candidate => candidate.Watch.Thread!).ToArray());
            foreach ((ResourceKey key, WorkResource state, Watch watch) in candidates)
            {
                DownloadCounts counts = countsByThread[watch.Thread!];
                if (counts.Active != 0 || counts.Queued != 0) continue;
                if (!TryCommitCompletion(WorkStateAccess.For(_workStore), key, state, watch.Thread!, admission)) continue;
                // Mark the retiring watch Stopping under _gate before releasing it so live retries and
                // storage confirmations cannot target a watch whose durable authority is already Completed.
                lock (_state) watch.StopAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
                completed.Add((key, watch));
                DetachObservers(watch);
                SessionSnapshot next = RemovalSnapshot(state.Url, true);
                next.SuppressedThreadUrls = next.SuppressedThreadUrls.Where(url => url != state.Url).ToArray();
                try { await SaveSessionAsync(next, admission).ConfigureAwait(false); }
                catch (Exception exception) { Warn($"Session projection could not be saved: {exception.Message}"); }
                _session = next;
            }
        }
        finally
        {
            try
            {
                try { if (completed.Count > 0) PublishWorkCache(); }
                finally { _gate.Release(); }
                // Invalidate event-only consumers without scheduling another completion scan.
                if (refreshed) _stateChanges.Signal();
            }
            finally
            {
                // Even if a later commit in this scan failed, retire every watch already marked.
                if (completed.Count > 0)
                    await Task.WhenAll(completed.Select(item => DrainRetiringWatchAsync(item.Key, item.Watch))).ConfigureAwait(false);
            }
        }
    }

    private bool TryCommitCompletion(WorkStateAccess work, ResourceKey key, WorkResource state, IThread thread, ProfileAdmissionToken? admission)
    {
        // Enter transfers the lease to this method. Release it before the caller saves the session.
        using IDisposable resourceFence = work.Enter(state.Url);
        // A different watch's session save may have awaited I/O since the batch count.
        // Recheck this watch under the same resource fence used for queue admission.
        if (_queue.HasOutstandingDownloads(thread) || work.IsDirty(state.Url)
            || !_workCacheEntries.TryGetValue(state.Url, out WorkCacheEntry? cached)
            || cached.Generation != state.Generation) return false;
        if (!cached.Counts.CanComplete(state.Intent, state.EndObservedAt, _queue.UtcNow)) return false;
        WorkResource? committed = work.CommitStateUnderFence(state with { Intent = WorkIntent.Completed }, admission,
            expected: state, projectionVersion: _workProjectionVersion);
        if (committed == null)
        {
            if (_workStore is WorkStateStore sqlite && sqlite.ReadProjectionVersion() != _workProjectionVersion)
            {
                work.InvalidateAll();
                SignalChanged();
            }
            return false;
        }
        _workResources[key] = committed.RuntimeCopy();
        _workCacheEntries[state.Url] = CreateWorkCacheEntry(committed, cached.Snapshot.Media, cached.Counts);
        work.ClearDirty(state.Url);
        return true;
    }

    private void Warn(string warning) => Warn(warning, scheduleCompletion: true);

    private void Warn(string warning, bool scheduleCompletion)
    {
        lock (_state)
        {
            if (_warnings.Count == 32) _warnings.Dequeue();
            _warnings.Enqueue(warning);
        }
        _logger.Warning("{SessionWarning}", warning);
        if (scheduleCompletion) SignalChanged(); else _stateChanges.Signal();
    }
    private static ResourceKey Key(IThread thread) => new ResourceKey(thread.Board.ImageBoard.Name, thread.Board.BoardCode, thread.ThreadId);
    private static ResourceKey Key(IBoard board) => new ResourceKey(board.ImageBoard.Name, board.BoardCode);
    public async ValueTask DisposeAsync()
    {
        try { await StopAsync().ConfigureAwait(false); }
        finally
        {
            CancellationTokenSource? startupCancellation;
            lock (_state)
            {
                startupCancellation = _standaloneStartupCancellation;
                _standaloneStartupCancellation = null;
            }
            startupCancellation?.Dispose();
            _queue.StateChanged -= SignalChanged;
            _queue.PersistenceFailed -= Warn;
            _stateChanges.Dispose();
            _producerTransitions.Dispose();
            _pauseTransitions.Dispose();
            _chanMediaAdmission.Dispose();
            _gate.Dispose();
        }
    }
}
