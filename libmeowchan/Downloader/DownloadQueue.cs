namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Boards.Base;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Notifications;
using MeowChan.Storage;
using MeowChan.Persistence;
using MeowChan.Diagnostics;
using System.Net;
using System.Net.Http;
using Serilog;
using Microsoft.Data.Sqlite;

public enum DownloadPriority { Manual, BoardDiscovery }

/// <summary>Identifies the queue's closed source gate without classifying unrelated provider cancellation as shutdown.</summary>
internal sealed class QueueStoppingException(CancellationToken cancellationToken)
    : OperationCanceledException("The queue is stopping.", cancellationToken);


/// <summary>
/// Owns the session's media jobs and shared worker limit. Thread owners explicitly
/// cancel their jobs when their watch ends; the queue does not subscribe to events.
/// </summary>
public partial class DownloadQueue : IAsyncDisposable
{
    private readonly object _stateLock = new object();
    // Resource fences are shared with Registry and span final manifest adoption. Never acquire
    // a fence, call the store or invoke an external callback while holding _stateLock.
    private int _durableTransitions;
    private TaskCompletionSource _durableDrained = CreateCompletedSource();
    private readonly MetadataAdmission _metadataAdmission = new();
    private readonly CancellationTokenSource _lifetime = new();
    internal CancellationToken StoppingToken { get; }
    private readonly DownloadTargetGate _targets;
    private Task? _targetPolling;
    private int _targetPollingFailures;
    private TaskCompletionSource _targetChanged = CreateCompletionSource();
    private int _activeFilteredDownloads;
    private readonly SemaphoreSlim _pauseTransitions = new(1, 1);
    private CancellationTokenSource _transferEpoch = new();
    private TaskCompletionSource _workersDrained = CreateCompletedSource();
    // Interrupted, target-blocked and worker-budget reservations stay outside bounded pending capacity.
    private readonly LinkedList<QueuedDownload> _interruptedDownloads = new();
    private readonly LinkedList<QueuedDownload> _pendingDownloads = new LinkedList<QueuedDownload>();
    private readonly ConditionalWeakTable<IThread, PriorityState> _priorities = new ConditionalWeakTable<IThread, PriorityState>();
    private readonly LinkedList<AdmissionWaiter> _admissionWaiters = new LinkedList<AdmissionWaiter>();
    private TaskCompletionSource _capacityChanged = CreateCompletionSource();
    private readonly int _maxPendingDownloads;
    private int _reservedSuccessors;
    private int _reservedExternalAdmissions;
    private bool _preferManualAdmission = true;
    private bool _preferManualDispatch = true;
    private long _dispatchSequence;
    private readonly Dictionary<JobIdentity, QueuedDownload> _jobs = new Dictionary<JobIdentity, QueuedDownload>();
    private readonly Dictionary<ThreadIdentity, ThreadState> _threads = new Dictionary<ThreadIdentity, ThreadState>();
    private readonly ConditionalWeakTable<IThread, object> _retiringThreads = new();
    private readonly ConditionalWeakTable<IThread, object> _cancelledThreads = new ConditionalWeakTable<IThread, object>();
    private readonly BandwidthLimiter _bandwidthLimiter;
    private readonly MediaStore _mediaStore;
    private readonly DateTime _orphanCutoffUtc = DateTime.UtcNow.AddHours(-1);
    internal void SetWriterManifestCacheMiB(int mebibytes) => _mediaStore.SetWriterManifestCacheMiB(mebibytes);
    internal void SetVerificationHistoryLimit(int limit) => _mediaStore.SetVerificationHistoryLimit(limit);
    internal void ReleaseWriterManifests() => _mediaStore.ReleaseWriterManifests();
    internal int TagReconciledThreadCount => _tagReconciledThreads.Count;

    /// <summary>
    /// Drops cached writer manifests, prunes expired file-verification memos and trims excess capacity from
    /// wave-sized internal dictionaries/sets without discarding live queued, scheduled or partial state.
    /// </summary>
    internal void TrimIdleMemory()
    {
        _mediaStore.ReleaseWriterManifests();
        lock (_stateLock)
        {
            _jobs.TrimExcess();
            _scheduled.TrimExcess();
            _threads.TrimExcess();
            _workOwners.TrimExcess();
            _downloadPartials.TrimExcess();
            _quarantined.TrimExcess();
            _activeDownloadsBySource.TrimExcess();
            _cleanupTransits.TrimExcess();
            _transitionItems.TrimExcess();
            _hostBackoffs.TrimExcess();
        }
    }
    private readonly TimeSpan? _bodyIdleTimeout;
    private readonly TimeProvider _timeProvider;
    // Start of the session for the background recheck start delay.
    private readonly long _createdAt;
    private readonly ILogger _logger;
    private readonly CoalescedEvent<Action> _changes;
    private readonly Dictionary<IThread, WorkResource> _workOwners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<JobIdentity, ScheduledWork> _scheduled = new();
    // The journal owns the receipt. This cache supplies the queued owner's transfer demand.
    private readonly Dictionary<JobIdentity, MediaDownloadPartial> _downloadPartials = new();
    private readonly HashSet<JobIdentity> _quarantined = new();
    private IWorkStateStore? _workStore;
    private TaskCompletionSource _scheduleChanged = CreateCompletionSource();
    private Task? _scheduleTask;
    // Consecutive unexpected loop faults without a completed pass; the loop is not restarted at the limit.
    private int _scheduleFailures;
    private const int MaxLoopFailures = 3;
    private TaskCompletionSource _idleCompletion = CreateCompletedSource();
    private TaskCompletionSource? _stopCompletion;
    private int _maxParallelDownloads;
    private int _activeDownloads;
    private int _activeDownloadJobs;
    private int _publishedActiveDownloadJobs;
    private int _publishedActiveDownloads;
    private long _finishedDownloadJobs;
    private long _receivedMediaBytes;
    private bool _stopping;
    private bool _paused;
    // Internal owner suspension is distinct from the user pause preference.
    // It parks logical work without retiring owners or descriptors.
    
    private TaskCompletionSource _resumed = CreateCompletedSource();

    /// <summary>Coalesced asynchronous invalidation; read a fresh snapshot when notified.</summary>
    public event Action? StateChanged
    {
        add => _changes.Add(value);
        remove => _changes.Remove(value);
    }
    public event Action<string>? PersistenceFailed;

    /// <summary>
    /// Raised after the queue itself changed the profile's private media tags (a carry-over to a new revision
    /// key). The tag file is always written read-modify-write under the profile lease, so no update is lost;
    /// the event lets a host refresh the tag view it published earlier.
    /// </summary>
    internal event Action? MediaTagsCarriedOver;
    internal event Action? MediaManifestPublished
    {
        add => _mediaStore.ManifestPublished += value;
        remove => _mediaStore.ManifestPublished -= value;
    }

    public int MaxParallelDownloads
    {
        get
        {
            lock (_stateLock)
            {
                return _maxParallelDownloads;
            }
        }
    }

    /// <summary>True once <see cref="StopAllAsync"/> has permanently closed admission.</summary>
    internal bool IsStopping { get { lock (_stateLock) { return _stopping; } } }

    /// <summary>True while dispatch and provider checks are halted.</summary>
    public bool IsPaused { get { lock (_stateLock) { return _paused; } } }

    public void SetPaused(bool paused) => SetPausedAsync(paused).GetAwaiter().GetResult();

    /// <summary>Cancels transfer reservations and waits for their physical workers before confirming pause.</summary>
    public async Task SetPausedAsync(bool paused)
    {
        Transition pause;
        lock (_stateLock)
        {
            if (_stopping) throw new InvalidOperationException("The queue is stopping.");
            pause = BeginTransition(executing: false);
        }
        using Transition pauseLifetime = pause;
        await _pauseTransitions.WaitAsync().ConfigureAwait(false);
        try
        {
            CancellationTokenSource? cancel = null;
            Task drained = Task.CompletedTask;
            List<QueuedDownload> ready;
            lock (_stateLock)
            {
                if (_stopping) throw new InvalidOperationException("The queue is stopping.");
                if (_paused == paused) return;
                _paused = paused;
                _wakeStorageLane.TrySetResult();
                _metadataAdmission.SetPaused(paused);
                if (paused)
                {
                    _resumed = CreateCompletionSource();
                    cancel = _transferEpoch;
                    drained = _workersDrained.Task;
                }
                else
                {
                    _transferEpoch = new CancellationTokenSource();
                    _resumed.TrySetResult();
                }
                ready = ReserveWorkersLocked();
            }
            StartWorkers(ready);
            _changes.Signal();
            if (cancel != null)
            {
                try { await cancel.CancelAsync().ConfigureAwait(false); }
                finally { await drained.ConfigureAwait(false); cancel.Dispose(); }
            }
        }
        finally { _pauseTransitions.Release(); }
    }

    /// <summary>Shared gate for automatic provider checks. Cancellation still ends a paused watch.</summary>
    public async Task WaitUntilResumedAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            Task resumed;
            lock (_stateLock)
            {
                if (_stopping) throw new QueueStoppingException(cancellationToken);
                if (!_paused && !_producerSuspended) break;
                resumed = _producerSuspended ? _producerResumed.Task : _resumed.Task;
            }
            await resumed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal Func<IBoard, TimeSpan?>? BoardWatcherInterval { get; set; }

    /// <summary>Acquires one of four session metadata slots, at most one per source. Release before cooldown waits.</summary>
    public async Task<IDisposable> AcquireMetadataAsync(string sourceId, DownloadPriority priority,
        CancellationToken cancellationToken = default)
    {
        await WaitUntilResumedAsync(cancellationToken).ConfigureAwait(false);
        return await _metadataAdmission.AcquireAsync(sourceId, priority, cancellationToken).ConfigureAwait(false);
    }

    public (int Active, int Waiting) GetMetadataCapacitySnapshot() => _metadataAdmission.Snapshot;
    internal DownloadPriority GetThreadPriority(IThread thread) { lock (_stateLock) return GetPriorityLocked(thread); }

    public long MinimumFreeSpaceBytes => _targets.Reserve;
    public IReadOnlyList<DownloadTargetWaitState> TargetWaitStates => _targets.Snapshot();
    public void UpdateMinimumFreeSpaceBytes(long bytes) => _targets.UpdateReserve(bytes);

    /// <summary>The profile's configured private tag write limits, used when a commit carries media tags over.</summary>
    internal Tags.PrivateTagLimits PrivateTagLimits { get; set; } = new();
    public async Task CheckTargetsAsync(CancellationToken cancellationToken = default)
    {
        try { await RecheckBlockedTargetsAsync(true, cancellationToken).ConfigureAwait(false); }
        catch (ProducerSuspendedException) { }
    }
    internal DownloadTargetGate TargetGate => _targets;
    internal void UpdateTargetGateLimits(TimeSpan recheckInterval, int maximumTargets) => _targets.UpdateLimits(recheckInterval, maximumTargets);

    // Probe the same filesystem as the file-write fence, including mounts below the watch root.
    private static string TargetPath(DownloadItem item) => Path.GetDirectoryName(item.DestinationPath)!;

    private bool IsTargetBlocked(DownloadItem item, long? fullTransferDemand = null)
    {
        if (item.QueueProfileFailure != null) return false;
        MediaDownloadPartial? partial = fullTransferDemand == null && item.Filter == null && item.ExpectedMimeType == null
            ? FindDownloadPartial(item) : null;
        return _targets.IsBlocked(TargetPath(item), fullTransferDemand ?? partial?.Remaining ?? item.ExpectedSize,
            item.ExpectedTargetVolume, allowSmallerReserveProbe: partial != null, profile: partial?.Item.ContentProfileLease);
    }

    private void ReviseBlockedDemandLocked(DownloadItem previous, DownloadItem replacement)
    {
        if (JournalFor(replacement) != null && previous.QueueProfileFailure == null && previous.ExpectedSize != replacement.ExpectedSize
            && previous.ExpectedTargetVolume == replacement.ExpectedTargetVolume
            && _targets.ReviseBlockedDemand(TargetPath(replacement), replacement.ExpectedTargetVolume, replacement.ExpectedSize))
            SignalTargetPollLocked();
    }

    private void SignalTargetPollLocked()
    {
        TaskCompletionSource old = _targetChanged;
        _targetChanged = CreateCompletionSource();
        old.TrySetResult();
    }

    private async Task RecheckBlockedTargetsAsync(bool force, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_targets.NextCheckAt == null) return;
        using Transition execution = BeginTransition();
        await _targets.CheckBlockedAsync(force, cancellationToken, profile =>
            GetQueueProfileError(null, execution.Admission, out _, requireToken: true, targetProfile: profile) == null)
            .ConfigureAwait(false);
    }

    internal void NotifyAdmissionTargetsChanged()
    {
        // Every waiter rechecks its own admission target, not only the next selected one.
        lock (_stateLock) PulseCapacityLocked(everyWaiter: true);
    }

    private static void RequireCurrentAdmissionTarget(DownloadItem item)
    {
        if (item.IsAdmissionTargetCurrent?.Invoke() == false) throw new DownloadAdmissionTargetChangedException();
    }

    private void OnTargetsChanged()
    {
        List<QueuedDownload> ready;
        lock (_stateLock)
        {
            if (_stopping) return;
            SignalTargetPollLocked();
            if (_targetPolling == null && !_producerSuspended && _targetPollingFailures < MaxLoopFailures && _targets.NextCheckAt != null)
                _targetPolling = Task.Run(() => SuperviseLoopAsync(PollTargetsAsync, schedule: false));
            if (_workStore != null) SignalScheduleLocked();
            ready = ReserveWorkersLocked();
        }
        StartWorkers(ready);
        _changes.Signal();
    }

    private async Task PollTargetsAsync()
    {
        try
        {
            while (true)
            {
                Task changed;
                TimeSpan delay;
                lock (_stateLock)
                {
                    if (_stopping) return;
                    DateTimeOffset? next = _targets.NextCheckAt;
                    if (next == null) { _targetPolling = null; return; }
                    changed = _targetChanged.Task;
                    delay = next.Value - _timeProvider.GetUtcNow();
                }
                await WaitUntilResumedAsync(StoppingToken).ConfigureAwait(false);
                if (delay > TimeSpan.Zero)
                {
                    try { await changed.WaitAsync(delay > MaxTimerWait ? MaxTimerWait : delay, _timeProvider, StoppingToken).ConfigureAwait(false); }
                    catch (TimeoutException) { }
                }
                else
                {
                    try
                    {
                        await RecheckBlockedTargetsAsync(false, StoppingToken).ConfigureAwait(false);
                    }
                    catch (ProducerSuspendedException)
                    {
                        // Suspension can win between the resume wait and acquiring a Use.
                        await Task.Delay(_targets.EffectiveRecheckInterval, _timeProvider, StoppingToken).ConfigureAwait(false);
                    }
                }
                lock (_stateLock) _targetPollingFailures = 0;
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    /// <summary>
    /// Reports an unexpected background loop fault and clears its task so the next signal restarts it.
    /// Repeated faults without a completed pass stop the loop visibly instead of restarting it in a circle.
    /// </summary>
    private async Task SuperviseLoopAsync(Func<Task> loop, bool schedule)
    {
        try { await loop().ConfigureAwait(false); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested || _stopping) { }
        catch (Exception failure)
        {
            bool stopped;
            lock (_stateLock)
            {
                if (schedule) { _scheduleTask = null; stopped = ++_scheduleFailures >= MaxLoopFailures; }
                else { _targetPolling = null; stopped = ++_targetPollingFailures >= MaxLoopFailures; }
            }
            string name = schedule ? "Automatic media retry scheduling" : "Storage target rechecking";
            string warning = stopped
                ? $"{name} stopped after {MaxLoopFailures} consecutive failures: {failure.Message}"
                : $"{name} failed and restarts with the next change: {failure.Message}";
            _logger.Error(failure, "{Warning}", warning);
            RaisePersistenceFailed(warning);
            _changes.Signal();
        }
    }

    private async Task<DownloadItem?> WaitForTargetAsync(DownloadItem item, CancellationToken cancellationToken, bool parkBlocked,
        MediaWork? expected)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, StoppingToken);
        while (true)
        {
            Task changed;
            lock (_stateLock)
            {
                if (_stopping || _cancelledThreads.TryGetValue(item.Thread, out _)) return null;
                changed = _capacityChanged.Task;
            }
            await WaitForProducerAsync(linked.Token).ConfigureAwait(false);
            Task targetChanged = _targets.ChangeTask;
            try
            {
                DownloadTargetGate.ProbeResult target;
                using (Transition execution = BeginTransition(item))
                {
                    if (!PrepareQueueProfile(ref item, execution.Admission, out ProfileLease? profile, scheduled: expected != null)) return null;
                    if (item.QueueProfileFailure != null) return item;
                    RequireCurrentAdmissionTarget(item);
                    MediaDownloadPartial? partial = ValidateDownloadPartial(item, profile);
                    target = await _targets.ProbeTargetAsync(TargetPath(item), partial?.Remaining ?? item.ExpectedSize, linked.Token,
                        volume: item.ExpectedTargetVolume, captureVolume: item.IsAdmissionTargetCurrent != null,
                        profile: profile, allowSmallerReserveProbe: partial != null || expected == null
                            && (profile == null || execution.Admission != null)).ConfigureAwait(false);
                }
                if (target.Ready)
                    return item.IsAdmissionTargetCurrent != null ? item.WithTargetVolume(target.Volume!) : item;
                if (parkBlocked)
                {
                    return TryParkBlockedAdmission(ref item, expected) ? null : item;
                }
            }
            catch (ProducerSuspendedException) { continue; }
            await Task.WhenAny(changed, targetChanged).WaitAsync(linked.Token).ConfigureAwait(false);
        }
    }

    private bool TryParkBlockedAdmission(ref DownloadItem item, MediaWork? expected)
    {
        using Transition transition = EnterDurable(item);
        if (!PrepareQueueProfile(ref item, transition.Admission, out _, scheduled: expected != null)) return true;
        if (item.QueueProfileFailure != null) return false;
        IWorkStateStore store = JournalFor(item)!;
        WorkResource owner;
        lock (_stateLock)
        {
            if (!_workOwners.TryGetValue(item.Thread, out WorkResource? found) || !ItemOwnerCurrentLocked(item, found)) return true;
            owner = found;
        }
        MediaWork? work = FindMedia(store, owner, item);
        if (work != null && (expected == null || WorkStateComparison.Equal(work, expected)) && SameRetrieval(work, item))
            lock (_stateLock) ScheduleBlockedWorkLocked(item, work);
        return true;
    }

    private void OnFilterCapacityChanged()
    {
        List<QueuedDownload> ready;
        lock (_stateLock) { ready = ReserveWorkersLocked(); }
        StartWorkers(ready);
        _changes.Signal();
    }

    private void AttachFilter(QueuedDownload job)
    {
        job.SubscribedFilter = job.Item.Filter;
        if (job.SubscribedFilter != null) job.SubscribedFilter.CapacityChanged += OnFilterCapacityChanged;
    }
    private void DetachFilter(QueuedDownload job)
    {
        if (job.SubscribedFilter != null) job.SubscribedFilter.CapacityChanged -= OnFilterCapacityChanged;
        job.SubscribedFilter = null;
    }

    public long MaxBandwidthBytesPerSecond => _bandwidthLimiter.MaxBytesPerSecond;
    /// <summary>Cumulative media response-body bytes read by this queue, including failed attempts; excludes local restoration.</summary>
    public long ReceivedMediaBytes => Interlocked.Read(ref _receivedMediaBytes);
    public DateTimeOffset UtcNow => _timeProvider.GetUtcNow();
    internal TimeProvider Clock => _timeProvider;

    /// <summary>
    /// Copies counts for the requested watch instances under one queue lock.
    /// Active includes jobs holding a worker slot, including network admission or storage work.
    /// A replacement watch with the same URL never receives its predecessor's counts.
    /// </summary>
    public IReadOnlyDictionary<IThread, DownloadCounts> GetThreadCounts(IReadOnlyList<IThread> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        Dictionary<IThread, DownloadCounts> counts = new Dictionary<IThread, DownloadCounts>(ReferenceEqualityComparer.Instance);
        foreach (IThread thread in threads)
        {
            ArgumentNullException.ThrowIfNull(thread);
            counts.TryAdd(thread, new DownloadCounts(0, 0));
        }

        lock (_stateLock)
        {
            foreach (QueuedDownload job in _jobs.Values)
            {
                IThread thread = job.Item.Thread;
                if (counts.TryGetValue(thread, out DownloadCounts previous))
                {
                    if (job.Verification != null)
                    {
                        if (job.Replacement != null)
                            counts[thread] = previous with { Queued = previous.Queued + 1 };
                        continue;
                    }
                    counts[thread] = job.IsActive
                        ? previous with { Active = previous.Active + 1 }
                        : previous with { Queued = previous.Queued + 1 };
                    if (job.Replacement != null)
                        counts[thread] = counts[thread] with { Queued = counts[thread].Queued + 1 };
                }
            }
        }

        return new ReadOnlyDictionary<IThread, DownloadCounts>(counts);
    }

    internal bool HasOutstandingDownloads(IThread thread)
    {
        ThreadIdentity identity = GetThreadIdentity(thread);
        lock (_stateLock) return _threads.TryGetValue(identity, out ThreadState? state)
            && ReferenceEquals(state.Thread, thread) && state.OutstandingJobs != 0;
    }

    public DownloadQueue(int maxParallelDownloads, long maxBandwidthBytesPerSecond, MediaStore? mediaStore = null,
        TimeSpan? bodyIdleTimeout = null, TimeProvider? timeProvider = null, ILogger? logger = null)
        : this(maxParallelDownloads, maxBandwidthBytesPerSecond, 256, mediaStore, bodyIdleTimeout, timeProvider, logger) { }

    /// <summary>Configures bounded pending admission while retaining the original constructor signature.</summary>
    public DownloadQueue(int maxParallelDownloads, long maxBandwidthBytesPerSecond, int maxPendingDownloads,
        MediaStore? mediaStore = null, TimeSpan? bodyIdleTimeout = null, TimeProvider? timeProvider = null, ILogger? logger = null)
    {
        if (maxParallelDownloads <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxParallelDownloads), "Max parallel downloads must be greater than zero.");
        }

        if (maxBandwidthBytesPerSecond < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBandwidthBytesPerSecond), "Max bandwidth must be nonnegative; zero means unlimited.");
        }

        if (maxPendingDownloads <= 0) throw new ArgumentOutOfRangeException(nameof(maxPendingDownloads));
        _maxPendingDownloads = maxPendingDownloads;
        // An explicit caller override is fixed; otherwise each new worker reads the current profile setting.
        if (bodyIdleTimeout is { } idle) IdleTimeoutReadStream.ValidateTimeout(idle, nameof(bodyIdleTimeout));
        _bodyIdleTimeout = bodyIdleTimeout;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _createdAt = _timeProvider.GetTimestamp();
        StoppingToken = _lifetime.Token;
        _targets = new DownloadTargetGate(_timeProvider, StoppingToken);
        _targets.Changed += OnTargetsChanged;
        _logger = logger ?? Serilog.Core.Logger.None;
        _changes = new CoalescedEvent<Action>(handler => handler(),
            exception => _logger.Error(exception, "Download queue observer failed"));
        _bandwidthLimiter = new BandwidthLimiter(maxBandwidthBytesPerSecond, _timeProvider, _logger);
        _mediaStore = mediaStore ?? new MediaStore();
        _verificationReadLimit = new(VerificationBytesPerSecond(_completedMediaVerificationReadMiBPerMinute), _timeProvider, _logger);
        _maxParallelDownloads = maxParallelDownloads;
    }

    /// <summary>
    /// Diagnostic lookup including active jobs. Admission uses the complete job
    /// identity because one URL may have several legitimate destinations.
    /// </summary>
    public bool IsInQueue(string url)
    {
        lock (_stateLock)
        {
            foreach (QueuedDownload job in _jobs.Values)
            {
                if (string.Equals(job.Url, url, StringComparison.Ordinal)
                    || string.Equals(job.Replacement?.DownloadUri.ToString(), url, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public bool IsDownloading(string url)
    {
        lock (_stateLock)
        {
            foreach (QueuedDownload job in _jobs.Values)
            {
                if (job.IsActive && string.Equals(job.Url, url, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public void EnqueueDownload(DownloadItem item)
    {
        PreparedDownload prepared = Prepare(item);
        lock (_stateLock)
        {
            if (CleanupWaitLocked(item) != null)
                throw new InvalidOperationException("The target is reserved for archive cleanup; use EnqueueAsync to wait.");
        }
        using (Transition transition = EnterDurable(item))
        {
            if (!PrepareDurableAdmission(ref item, prepared, admission: transition.Admission)) return;
            TryEnqueuePrepared(item, prepared, out bool full, fromWaiter: false, admission: transition.Admission);
            if (full) throw new InvalidOperationException("Download capacity is full; use EnqueueAsync to wait without losing work.");
        }
    }

    public int MaxPendingDownloads => _maxPendingDownloads;

    /// <summary>Explicit durable mode. A library caller that does not configure it remains volatile.</summary>
    public void ConfigureWorkState(IWorkStateStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        lock (_stateLock)
        {
            if (_workStore != null && !ReferenceEquals(_workStore, store)) throw new InvalidOperationException("The work store is already configured.");
            if (_boundProfileLease != null && store is WorkStateStore sqlite && !ReferenceEquals(sqlite.ProfileLease, _boundProfileLease))
                throw new InvalidOperationException("The queue work store belongs to a different profile lease.");
            _workStore = store;
        }
    }

    /// <summary>Restores work before a provider lifetime starts; no endpoint request is required.</summary>
    public void BindWork(IThread thread, WorkResource resource) => BindWork(thread, resource, preloadedMedia: null);

    internal void BindWork(IThread thread, WorkResource resource, IReadOnlyList<MediaWork>? preloadedMedia)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(resource);
        IWorkStateStore store = _workStore ?? throw new InvalidOperationException("Configure durable work before binding watches.");
        using IDisposable transition = BeginTransition(executing: false);
        IReadOnlyList<MediaWork> saved;
        bool restoreVerification;
        int legacyRestarts = 0;
        WorkStateAccess access = WorkStateAccess.For(store);
        using (IDisposable fence = access.Enter(resource.Url))
        {
            lock (_stateLock)
                if (_stopping || _cancelledThreads.TryGetValue(thread, out _)) return;
            // Read scalar owner facts in place so finished threads never materialize FinalSnapshotJson only to drop it.
            WorkResourceSummary? current = access.FindOwnerSummary(resource.Url);
            if (current == null || current.Value.Generation != resource.Generation || current.Value.Intent == WorkIntent.Suppressed) return;
            WorkResource owner = resource.WithoutFinalSnapshot() with
            {
                Intent = current.Value.Intent,
                Source = current.Value.Source,
                EndObservedAt = current.Value.EndObservedAt,
                CapturePending = current.Value.CapturePending,
                ArchiveOnce = current.Value.ArchiveOnce
            };
            saved = preloadedMedia ?? store.LoadMedia(resource.Url, resource.Generation);
            // Filter binding and receipt validation can perform I/O outside the queue state lock.
            List<ScheduledWork> restored = new();
            List<MediaDownloadPartial> partials = new();
            foreach (MediaWork media in saved)
            {
                bool mayRetry = !media.RequiresTargetConfirmation && media.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting;
                if (!mayRetry && media.ResumeReceipt == null) continue;
                DownloadItem item = RestoreItem(thread, media);
                if (mayRetry) restored.Add(new ScheduledWork(item, media));
                if (media.ResumeReceipt is not { } receipt) continue;
                using Transition receiptUse = BeginTransition(item, executing: false);
                lock (_stateLock)
                {
                    if (_stopping || _cancelledThreads.TryGetValue(thread, out _)) return;
                    if (CleanupWaitLocked(item) != null || _jobs.TryGetValue(Prepare(item).Job, out QueuedDownload? job) && job.IsActive)
                        continue;
                }
                if (_mediaStore.RestoreDownloadPartial(item, receipt, mayRetry) is { } partial) partials.Add(partial);
                else if (mayRetry && item.ContentProfileLease != null && receipt.ProfileIdentity == null) legacyRestarts++;
            }
            if (restored.Count != 0 && store is WorkStateStore)
                _mediaStore.CleanupOrphanedParts(restored.Select(work => work.Item), saved, _orphanCutoffUtc);
            lock (_stateLock)
            {
                if (_stopping || _cancelledThreads.TryGetValue(thread, out _)) return;
                restoreVerification = !_workOwners.TryGetValue(thread, out WorkResource? old);
                if (old != null && old.Generation != resource.Generation)
                    throw new InvalidOperationException("A bound watch instance cannot change generation.");
                if (_cleanupReservations.Any(reservation => reservation.Matches(thread)
                    || saved.Any(media => reservation.MatchesPath(media.DestinationPath)
                        || media.LegacyPath != null && reservation.MatchesPath(media.LegacyPath))))
                    throw new InvalidOperationException("The archived resource is reserved for cleanup.");
                // Only generation, intent and source are read from an owner; the final snapshot text stays with
                // the work store and the watch, never as a second copy per queued thread.
                _workOwners[thread] = owner;
                foreach (ScheduledWork work in restored) _scheduled[Prepare(work.Item).Job] = work;
                foreach (MediaDownloadPartial partial in partials)
                    _downloadPartials[Prepare(partial.Item).Job] = partial;
            }
        }
        if (legacyRestarts > 0)
            _logger.Warning("Restored {LegacyResumeCount} media jobs without resuming older partial downloads: "
                + "their receipts lack a profile identity. Existing partial files are left untouched; retries may download from the beginning.",
                legacyRestarts);
        // Provider notifications run outside the resource fence and queue lock.
        if (thread is BaseThread baseThread) baseThread.RestoreDurableMedia(saved, restoreVerification);
        lock (_stateLock) if (OwnerStillCurrentLocked(thread, resource)) SignalScheduleLocked();
    }

    public int RequestMediaRetry(IThread thread, string? mediaIdentifier = null)
        => RequestMediaRetryAdmitted(thread, mediaIdentifier, null);

    internal int RequestMediaRetryAdmitted(IThread thread, string? mediaIdentifier, ProfileAdmissionToken? admission,
        IReadOnlyDictionary<MediaWork, string>? confirmedTargets = null, bool liveOnly = false, MediaWork? selectedFile = null)
    {
        ArgumentNullException.ThrowIfNull(thread);
        IWorkStateStore? store = _workStore;
        if (store == null) return 0;
        using Transition retryTransition = BeginTransition(admission: admission);
        admission = retryTransition.Admission;
        if (GetQueueProfileError(null, admission, out _, requireToken: true) != null) return 0;
        WorkResource owner;
        lock (_stateLock)
        {
            if (!_workOwners.TryGetValue(thread, out WorkResource? found) || _stopping) return 0;
            owner = found;
        }
        List<(MediaWork Media, string? ConfirmedVolume)> candidates = new();
        foreach (MediaWork media in store.LoadMedia(owner.Url, owner.Generation))
        {
            if (selectedFile != null && !WorkStateComparison.Equal(selectedFile, media)) continue;
            if (mediaIdentifier != null)
            {
                if (media.MediaIdentifier != mediaIdentifier) continue;
                DownloadItem selected = RestoreItem(thread, media);
                if (GetQueueProfileError(selected, admission, out ProfileLease? lease, requireToken: true) != null) continue;
                if (_mediaStore.ReservedDownloadPath(lease?.ProfileDirectory, selected) is { } reserved)
                    throw new LegacyTrashMediaUnavailableException(reserved);
            }
            if (!media.CanRequestRetry) continue;
            string? confirmedVolume = confirmedTargets?.GetValueOrDefault(media);
            if (media.RequiresTargetConfirmation && string.IsNullOrWhiteSpace(confirmedVolume)) continue;
            candidates.Add((media, confirmedVolume));
        }
        if (candidates.Count == 0) return 0;
        int count = store is WorkStateStore
            ? RequestMediaRetryBatch(thread, owner, store, candidates, admission, liveOnly)
            : RequestMediaRetryFallback(thread, owner, store, candidates, admission, liveOnly);
        if (count > 0) _changes.Signal();
        return count;
    }

    private int RequestMediaRetryBatch(IThread thread, WorkResource owner, IWorkStateStore store,
        List<(MediaWork Media, string? ConfirmedVolume)> candidates, ProfileAdmissionToken? admission, bool liveOnly)
    {
        List<Transition> itemTransitions = new(candidates.Count);
        try
        {
            using IDisposable resourceFence = WorkStateAccess.For(store).Enter(owner.Url);
            if (liveOnly && !HasLiveRetryOwner(store, owner)) return 0;
            Dictionary<MediaWorkKey, MediaWork> currentRows = new(candidates.Count);
            foreach (MediaWork row in store.LoadMedia(owner.Url, owner.Generation))
                currentRows[MediaWorkKey.Of(row)] = row;
            Dictionary<string, string?> probedVolumes = new(
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            List<(MediaWork Expected, MediaWork Manual, DownloadItem Item, PreparedDownload Prepared)> ready = new(candidates.Count);
            DateTimeOffset now = _timeProvider.GetUtcNow();
            foreach (var (media, confirmedVolume) in candidates)
            {
                if (!currentRows.TryGetValue(MediaWorkKey.Of(media), out MediaWork? current)
                    || !WorkStateComparison.Equal(current, media) || !current.CanRequestRetry) continue;
                DownloadItem item = RestoreItem(thread, current, explicitRetry: true);
                if (GetQueueProfileError(item, admission, out ProfileLease? lease, requireToken: true) != null
                    || _mediaStore.ReservedDownloadPath(lease?.ProfileDirectory, item) != null) continue;
                itemTransitions.Add(BeginTransition(item, admission));
                PreparedDownload prepared = Prepare(item);
                if (current.RequiresTargetConfirmation)
                {
                    // Confirm the exact saved row and the volume seen before consent; never bind a different
                    // volume if the mount changed while the prompt was open.
                    string target = TargetPath(item);
                    if (!probedVolumes.TryGetValue(target, out string? observedVolume))
                        probedVolumes[target] = observedVolume = _targets.ReadVolume(target);
                    if (string.IsNullOrWhiteSpace(confirmedVolume) || observedVolume != confirmedVolume) continue;
                    item = item.WithTargetVolume(confirmedVolume);
                }
                DateTimeOffset? dueAt = current.LastAttemptAt is { } last && last > now ? null : now;
                MediaWork manual = current with { TargetVolume = item.ExpectedTargetVolume,
                    ManualAttempt = true, DueAt = dueAt, Status = MediaWorkStatus.Ready };
                if (current.RequiresTargetConfirmation)
                    manual = manual with { VerificationReceipt = null, LocalOriginal = null, ResumeReceipt = null, LegacyTarget = null };
                ready.Add((current, manual, item, prepared));
            }
            if (ready.Count == 0) return 0;

            List<(MediaWork Expected, MediaWork Manual, DownloadItem Item, PreparedDownload Prepared)> eligible = new(ready.Count);
            lock (_stateLock)
            {
                foreach (var entry in ready)
                {
                    if (!ItemOwnerCurrentLocked(entry.Item, owner) || CleanupWaitLocked(entry.Item) != null
                        || _jobs.ContainsKey(entry.Prepared.Job)) continue;
                    eligible.Add(entry);
                }
            }
            if (eligible.Count == 0) return 0;

            var updates = new (MediaWork Next, MediaWork Expected)[eligible.Count];
            for (int index = 0; index < eligible.Count; index++)
                updates[index] = (eligible[index].Manual, eligible[index].Expected);
            List<MediaWork> committed = WorkStateAccess.For(store).TryCommitMediaBatch(
                owner.Url, owner.Generation, updates, admission);
            if (committed.Count == 0) return 0;

            HashSet<MediaWorkKey> committedKeys = committed.Select(MediaWorkKey.Of).ToHashSet();
            int count = 0;
            lock (_stateLock)
            {
                foreach (var entry in eligible)
                {
                    if (!committedKeys.Contains(MediaWorkKey.Of(entry.Manual)) || !ItemOwnerCurrentLocked(entry.Item, owner))
                        continue;
                    _quarantined.Remove(entry.Prepared.Job);
                    _scheduled[entry.Prepared.Job] = new ScheduledWork(entry.Item, entry.Manual);
                    count++;
                }
                if (count > 0) SignalScheduleLocked();
            }
            return count;
        }
        finally
        {
            foreach (Transition transition in itemTransitions) transition.Dispose();
        }
    }

    private int RequestMediaRetryFallback(IThread thread, WorkResource owner, IWorkStateStore store,
        List<(MediaWork Media, string? ConfirmedVolume)> candidates, ProfileAdmissionToken? admission, bool liveOnly)
    {
        int count = 0;
        foreach (var (media, confirmedVolume) in candidates)
            if (RequestMediaRetryItem(thread, owner, store, media, admission, confirmedVolume, liveOnly)) count++;
        if (count > 0)
        {
            lock (_stateLock) SignalScheduleLocked();
        }
        return count;
    }

    private bool RequestMediaRetryItem(IThread thread, WorkResource owner, IWorkStateStore store, MediaWork media,
        ProfileAdmissionToken? admission, string? confirmedVolume, bool liveOnly)
    {
        using IDisposable resourceFence = WorkStateAccess.For(store).Enter(owner.Url);
        if (liveOnly && !HasLiveRetryOwner(store, owner)) return false;
        MediaWork? current = WorkStateAccess.For(store).FindMedia(MediaWorkKey.Of(media));
        if (current == null || !WorkStateComparison.Equal(current, media) || !current.CanRequestRetry) return false;
        DownloadItem item = RestoreItem(thread, current, explicitRetry: true);
        if (GetQueueProfileError(item, admission, out ProfileLease? lease, requireToken: true) != null
            || _mediaStore.ReservedDownloadPath(lease?.ProfileDirectory, item) != null)
            return false;
        using Transition retryItemTransition = BeginTransition(item, admission);
        PreparedDownload prepared = Prepare(item);
        lock (_stateLock)
        {
            if (!ItemOwnerCurrentLocked(item, owner) || CleanupWaitLocked(item) != null || _jobs.ContainsKey(prepared.Job)) return false;
        }
        if (current.RequiresTargetConfirmation)
        {
            // Confirm the exact saved row and the volume seen before consent; never bind a different
            // volume if the mount changed while the prompt was open.
            if (string.IsNullOrWhiteSpace(confirmedVolume) || _targets.ReadVolume(TargetPath(item)) != confirmedVolume) return false;
            item = item.WithTargetVolume(confirmedVolume);
        }
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset? dueAt = current.LastAttemptAt is { } last && last > now ? null : now;
        MediaWork manual = current with { TargetVolume = item.ExpectedTargetVolume,
            ManualAttempt = true, DueAt = dueAt, Status = MediaWorkStatus.Ready };
        if (current.RequiresTargetConfirmation)
            manual = manual with { VerificationReceipt = null, LocalOriginal = null, ResumeReceipt = null, LegacyTarget = null };
        if (!WorkStateAccess.For(store).TryCommitMedia(manual, current, admission)) return false;
        lock (_stateLock)
        {
            if (!ItemOwnerCurrentLocked(item, owner)) return false;
            _quarantined.Remove(prepared.Job);
            _scheduled[prepared.Job] = new ScheduledWork(item, manual);
        }
        return true;
    }

    // Checked under the same resource fence as completion and retry publication. The registry's
    // in-memory Stopping check alone cannot distinguish a completion committed in the meantime.
    private static bool HasLiveRetryOwner(IWorkStateStore store, WorkResource owner) =>
        WorkStateAccess.For(store).FindOwnerSummary(owner.Url) is { } current
        && current.Generation == owner.Generation && current.Intent is WorkIntent.Watching or WorkIntent.Repairing;

    private DownloadItem RestoreItem(IThread thread, MediaWork media, bool explicitRetry = false)
    {
        DownloadItem item = new(new Uri(media.DownloadUrl), media.DestinationPath, thread.Board.ImageBoard, thread, media.MediaIdentifier,
            media.ExpectedSize, media.ExpectedMd5, media.OriginalFileName, media.LegacyPath, media.Variant)
        {
            ExpectedSha256 = media.ExpectedSha256, ExpectedSha1 = media.ExpectedSha1, ProviderSizeHint = media.ProviderSizeHint, AcquisitionRevisionKey = media.AcquisitionRevisionKey,
            ThumbnailUri = Uri.TryCreate(media.ThumbnailUrl, UriKind.Absolute, out Uri? thumb) ? thumb : null,
            PreviewOnly = media.PreviewOnly || ArchivePreviewMedia.IsPreviewVariant(media.Variant),
            PreviewForRevisionKeys = media.PreviewForRevisionKeys,
            AttachmentReferences = media.AttachmentReferences,
            ContentProfileLease = _boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease
        };
        if (thread is Boards.Base.BaseThread baseThread) item = baseThread.BindRestoredMediaFilter(item, explicitRetry);
        return item.WithWorkAuthority(media.ResourceUrl, media.Generation).WithTargetVolume(media.TargetVolume);
    }

    private void SignalScheduleLocked()
    {
        TaskCompletionSource old = _scheduleChanged;
        _scheduleChanged = CreateCompletionSource();
        old.TrySetResult();
        if (_scheduleTask == null && !_stopping && !_producerSuspended && _scheduleFailures < MaxLoopFailures)
            _scheduleTask = Task.Run(() => SuperviseLoopAsync(RunScheduleAsync, schedule: true));
    }

    // Deterministic schedule interleavings for tests; never invoked under the queue state lock.
    internal Action? BeforeSchedulePass { get; set; }
    internal Func<DownloadItem, Task>? BeforeScheduledAdmission { get; set; }

    private async Task RunScheduleAsync()
    {
        while (true)
        {
            try { await WaitForProducerAsync(StoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested || _stopping) { return; }
            BeforeSchedulePass?.Invoke();
            Transition? pass = null;
            KeyValuePair<JobIdentity, ScheduledWork>[] due;
            Task changed;
            Task? capacityChanged = null;
            TimeSpan? delay = null;
            List<ScheduledWork> expired = new();
            bool profileBlocked = false;
            try
            {
                lock (_stateLock)
                {
                    if (_stopping) return;
                    if (_producerSuspended) continue;
                    pass = BeginTransition();
                    DateTimeOffset now = _timeProvider.GetUtcNow();
                    DownloadRetryPolicy retryPolicy = Volatile.Read(ref _downloadRetryPolicy);
                    bool? canStartRenewal = null, canStartMigration = null;
                    TimeSpan? verificationWait = null;
                    KeyValuePair<JobIdentity, ScheduledWork>? verificationDue = null;
                    // The heap keeps the least urgent of the retained entries at its root. Keep
                    // at most one dispatch batch, even if thousands of retries have become due.
                    PriorityQueue<KeyValuePair<JobIdentity, ScheduledWork>, ScheduledPriority>? dueBatch = null;
                    int dueOrder = 0;

                    // True once one current recheck entry has decided this pass for all of its kind: none can start, they
                    // wait for the shared rate slot, or this one starts. The others repeat that outcome, so they are
                    // passed without their owner, cancellation and quarantine lookups. Migrations differ from renewals
                    // only in the opt-in tray profile, which holds renewals alone.
                    bool renewalSettled = false, migrationSettled = false;
                    foreach (KeyValuePair<JobIdentity, ScheduledWork> entry in _scheduled)
                    {
                        ScheduledWork candidate = entry.Value;
                        if (candidate.VerifyCompleted && (candidate.Migration ? migrationSettled : renewalSettled)) continue;
                        if (IsLegacyTargetDeferredLocked(candidate.Work) || _quarantined.Contains(entry.Key)) continue;
                        if (_cancelledThreads.TryGetValue(candidate.Item.Thread, out _) || !_workOwners.TryGetValue(candidate.Item.Thread, out WorkResource? owner)
                            || owner.Generation != candidate.Work.Generation) continue;
                        if (candidate.VerifyCompleted)
                        {
                            bool canStart;
                            if (candidate.Migration) canStart = canStartMigration ??= CanStartBackgroundLaneLocked(migration: true);
                            else canStart = canStartRenewal ??= CanStartBackgroundLaneLocked(migration: false);
                            if (!canStart)
                            {
                                capacityChanged = _capacityChanged.Task;
                                if (candidate.Migration) migrationSettled = true;
                                else renewalSettled = true;
                                continue;
                            }
                            verificationWait ??= CompletedMediaVerificationDelayLocked();
                            TimeSpan wait = verificationWait.Value;
                            if (wait > TimeSpan.Zero)
                            {
                                if (delay == null || wait < delay) delay = wait;
                                renewalSettled = migrationSettled = true;
                            }
                            else if (!IsTargetBlocked(candidate.Item))
                            {
                                verificationDue = entry;
                                renewalSettled = migrationSettled = true;
                            }
                            continue;
                        }
                        DateTimeOffset at = candidate.Work.DueAt ?? now;
                        if (MissingRetryBudgetReached(candidate.Work, retryPolicy))
                        {
                            expired.Add(candidate);
                            continue;
                        }
                        if (HasPendingMissingResponse(candidate.Work) && owner.EndObservedAt is DateTimeOffset end)
                        {
                            DateTimeOffset deadline = end.AddHours(12);
                            if (now >= deadline) { expired.Add(candidate); continue; }
                            TimeSpan untilDeadline = deadline - now;
                            if (delay == null || untilDeadline < delay) delay = untilDeadline;
                            if (at >= deadline) continue;
                        }
                        // A blocked volume parks only its own entries; other targets stay due.
                        if (IsTargetBlocked(candidate.Item)) continue;
                        if (at <= now)
                        {
                            // Missing due dates sort before dated work. Within the same priority and
                            // date retain scan order, including at the boundary between batches.
                            ScheduledPriority priority = new(candidate.Work.ManualAttempt, candidate.Work.DueAt, dueOrder++);
                            dueBatch ??= new();
                            if (dueBatch.Count < MaxScheduledBatch) dueBatch.Enqueue(entry, priority);
                            else dueBatch.EnqueueDequeue(entry, priority);
                        }
                        else if (delay == null || at - now < delay) delay = at - now;
                    }
                    foreach (ScheduledWork item in expired) _cleanupTransits.Add(item.Item);
                    // Reverse the worst-first heap order: manual retries first, then earliest due.
                    // Every entry is revalidated just before its own admission (see TryClaimDueLocked).
                    if (dueBatch != null)
                    {
                        due = new KeyValuePair<JobIdentity, ScheduledWork>[dueBatch.Count];
                        for (int index = due.Length - 1; index >= 0; index--) due[index] = dueBatch.Dequeue();
                    }
                    else due = verificationDue is { } verification ? [verification] : [];
                    changed = _scheduleChanged.Task;
                }
                foreach (ScheduledWork item in expired)
                {
                    try
                    {
                        if (ExpireScheduledWork(item, pass.Admission)) ReleaseScheduledWork(item);
                        else changed = Task.CompletedTask;
                    }
                    catch (ScheduledProfileAdmissionException) { profileBlocked = true; }
                    catch (Exception error) { Quarantine(item.Item, error, item); }
                    finally { lock (_stateLock) _cleanupTransits.Remove(item.Item); }
                }
                if (expired.Count > 0) _changes.Signal();
                if (due.Length > 0)
                {
                    pass.Dispose();
                    pass = null;
                    foreach ((JobIdentity key, ScheduledWork work) in due)
                    {
                        lock (_stateLock)
                        {
                            if (_stopping) return;
                            // A suspended producer or newer schedule state is handled by the next scan.
                            if (_producerSuspended) break;
                            if (!TryClaimDueLocked(key, work, _timeProvider.GetUtcNow())) continue;
                        }
                        try
                        {
                            if (BeforeScheduledAdmission is { } beforeAdmission)
                                await beforeAdmission(work.Item).ConfigureAwait(false);
                            if (work.VerifyCompleted) await TryStartCompletedMediaVerificationAsync(work).ConfigureAwait(false);
                            else
                            {
                                // Admission rechecks the exact scheduled row under its own resource fence.
                                await EnqueueCoreAsync(work.Item, StoppingToken, work.Work, parkBlocked: true).ConfigureAwait(false);
                                ReleaseScheduledWork(work);
                            }
                        }
                        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
                        catch (ProducerSuspendedException) { break; }
                        catch (ScheduledProfileAdmissionException) { profileBlocked = true; }
                        catch (Exception error) { Quarantine(work.Item, error, work); }
                        finally { lock (_stateLock) _cleanupTransits.Remove(work.Item); }
                        // The profile gate applies to the whole batch; wait for a change as before.
                        if (profileBlocked) break;
                    }
                    if (!profileBlocked) continue;
                }
                pass?.Dispose();
                pass = null;
                lock (_stateLock) _scheduleFailures = 0;
                if (capacityChanged != null && !profileBlocked) changed = Task.WhenAny(changed, capacityChanged);
                // A profile rejection is not a storage failure. Leave the exact
                // entry in place and wait for a change (including epoch replacement).
                if (profileBlocked || delay == null) await changed.ConfigureAwait(false);
                else
                {
                    using CancellationTokenSource timer = new();
                    TimeSpan wait = delay.Value > MaxTimerWait ? MaxTimerWait : delay.Value;
                    Task elapsed = Task.Delay(wait, _timeProvider, timer.Token);
                    if (await Task.WhenAny(changed, elapsed).ConfigureAwait(false) == changed) timer.Cancel();
                }
            }
            finally { pass?.Dispose(); }
        }
    }

    // Well under .NET's uint.MaxValue - 1 ms (~49.7 day) timer ceiling so backward clock jumps cannot fault wait loops.
    private static readonly TimeSpan MaxTimerWait = TimeSpan.FromDays(7);

    // Upper bound per scan so new manual retries and changed schedule state are seen promptly.
    private const int MaxScheduledBatch = 64;

    // PriorityQueue is a min-heap; compare in reverse dispatch order so overflow discards the worst entry.
    private readonly record struct ScheduledPriority(bool Manual, DateTimeOffset? DueAt, int ScanOrder)
        : IComparable<ScheduledPriority>
    {
        public int CompareTo(ScheduledPriority other)
        {
            int manual = Manual.CompareTo(other.Manual);
            if (manual != 0) return manual;
            int due = Nullable.Compare(other.DueAt, DueAt);
            return due != 0 ? due : other.ScanOrder.CompareTo(ScanOrder);
        }
    }

    // Revalidates one batched due entry under the state lock, exactly like the scan that selected it:
    // replaced (manual retry/new revision), quarantined, cancelled, generation swap, terminal 404
    // deadline and a target blocked since the scan all leave the entry to the next scan.
    private bool TryClaimDueLocked(JobIdentity key, ScheduledWork candidate, DateTimeOffset now)
    {
        if (!ReferenceEquals(_scheduled.GetValueOrDefault(key), candidate) || _quarantined.Contains(key) || IsLegacyTargetDeferredLocked(candidate.Work)) return false;
        if (_cancelledThreads.TryGetValue(candidate.Item.Thread, out _) || !_workOwners.TryGetValue(candidate.Item.Thread, out WorkResource? owner)
            || owner.Generation != candidate.Work.Generation) return false;
        if (MissingRetryBudgetReached(candidate.Work, Volatile.Read(ref _downloadRetryPolicy))) return false;
        if (HasPendingMissingResponse(candidate.Work) && owner.EndObservedAt is DateTimeOffset end)
        {
            DateTimeOffset deadline = end.AddHours(12);
            if (now >= deadline || (candidate.Work.DueAt ?? now) >= deadline) return false;
        }
        if (IsTargetBlocked(candidate.Item)) return false;
        if (candidate.VerifyCompleted && (!CanStartBackgroundLaneLocked(candidate.Migration)
            || CompletedMediaVerificationDelayLocked() > TimeSpan.Zero)) return false;
        _cleanupTransits.Add(candidate.Item);
        return true;
    }

    private void ReleaseScheduledWork(ScheduledWork scheduled)
    {
        JobIdentity key = Prepare(scheduled.Item).Job;
        lock (_stateLock)
            if (ReferenceEquals(_scheduled.GetValueOrDefault(key), scheduled)) _scheduled.Remove(key);
    }

    private bool ExpireScheduledWork(ScheduledWork item, ProfileAdmissionToken? admission)
    {
        Cleanup cleanup = new();
        using (EnterDurable(item.Item, admission, continuation: true))
        {
            if (GetQueueProfileError(item.Item, admission, out _, requireToken: true) != null)
                throw new ScheduledProfileAdmissionException();
            WorkResource owner;
            lock (_stateLock)
            {
                if (!_workOwners.TryGetValue(item.Item.Thread, out WorkResource? found)
                    || !ItemOwnerCurrentLocked(item.Item, found)) return true;
                owner = found;
            }
            MediaWork? current = _workStore == null ? null : WorkStateAccess.For(_workStore).FindMedia(MediaWorkKey.Of(item.Work));
            if (_workStore == null || !WorkStateComparison.Equal(current, item.Work)) return true;
            DownloadRetryPolicy retryPolicy = Volatile.Read(ref _downloadRetryPolicy);
            MediaWork? expired = PendingMissingExpiration(item.Work, owner.EndObservedAt, _timeProvider.GetUtcNow(), retryPolicy);
            if (expired == null) return false;
            if (WorkStateAccess.For(_workStore).TryCommitMedia(expired, current, admission))
            {
                LogMediaFailureTransition(item.Item, expired, retryPolicy, worker: null);
                lock (_stateLock)
                {
                    JobIdentity identity = Prepare(item.Item).Job;
                    if (_jobs.TryGetValue(identity, out QueuedDownload? job) && !job.IsActive && job.Item.QueueProfileFailure == null
                        && ReferenceEquals(job.Item.Thread, item.Item.Thread) && SameRetrieval(job.Item, item.Item))
                    {
                        _pendingDownloads.Remove(job);
                        _interruptedDownloads.Remove(job);
                        _jobs.Remove(identity);
                        DetachFilter(job);
                        job.ThreadState.OutstandingJobs--;
                        RetireThreadIfIdleLocked(job.ThreadState, cleanup);
                        SignalIdleIfNeededLocked(cleanup);
                        PulseCapacityLocked();
                    }
                }
            }
        }
        RunCleanup(cleanup);
        return true;
    }

    /// <summary>Changes scheduling priority without changing HTTP policy or job identity.</summary>
    public void SetThreadPriority(IThread thread, DownloadPriority priority)
    {
        ArgumentNullException.ThrowIfNull(thread);
        if (!Enum.IsDefined(priority)) throw new ArgumentOutOfRangeException(nameof(priority));
        lock (_stateLock)
        {
            _priorities.GetValue(thread, static _ => new PriorityState()).Priority = priority;
            PulseCapacityLocked();
        }
    }

    /// <summary>
    /// Pending includes reserved successors of active media revisions, never exceeding the configured cap.
    /// Interrupted workers and blocked targets remain admitted separately; GetThreadCounts includes them as queued.
    /// </summary>
    public (int Active, int Pending, int WaitingAdmission) GetCapacitySnapshot()
    {
        lock (_stateLock) return (_activeDownloads, PendingReservationsLocked, _admissionWaiters.Count);
    }

    internal int PublishedActiveDownloads => Volatile.Read(ref _publishedActiveDownloads);

    internal (int Active, long Finished) GetMemoryTrimProgress()
        => (Volatile.Read(ref _publishedActiveDownloadJobs), Interlocked.Read(ref _finishedDownloadJobs));

    /// <summary>
    /// Atomically reserves a job. Returns false for a duplicate, a stopped queue,
    /// a cancelled instance, unavailable capacity or a still-active older instance of the same thread.
    /// Use EnqueueAsync to wait for capacity instead of retrying or discarding work.
    /// Completed reservations are released and can be submitted again.
    /// </summary>
    public bool TryEnqueue(DownloadItem item)
    {
        PreparedDownload prepared = Prepare(item);
        lock (_stateLock)
        {
            if (CleanupWaitLocked(item) != null) return false;
        }
        try
        {
            using Transition transition = EnterDurable(item);
            if (!PrepareDurableAdmission(ref item, prepared, admission: transition.Admission)) return false;
            return TryEnqueuePrepared(item, prepared, out _, fromWaiter: false, admission: transition.Admission);
        }
        catch (ProducerSuspendedException) { return false; }
    }

    /// <summary>
    /// Waits for fair admission when capacity is full. False means duplicate or closed ownership,
    /// not a discarded job due to backpressure. Caller cancellation ends only this admission wait.
    /// </summary>
    public Task<bool> EnqueueAsync(DownloadItem item, CancellationToken cancellationToken = default)
        => EnqueueCoreAsync(item, cancellationToken);

    // A watch must be free to observe other media while a durable destination is
    // blocked. The scheduler retains this admission and wakes on target recovery.
    internal Task<bool> EnqueueObservedMediaAsync(DownloadItem item, CancellationToken cancellationToken, BaseThread? route = null)
        => EnqueueCoreAsync(item, cancellationToken, parkBlocked: JournalFor(item) != null, route: route);

    private async Task<bool> EnqueueCoreAsync(DownloadItem item, CancellationToken cancellationToken, MediaWork? expected = null,
        bool parkBlocked = false, BaseThread? route = null)
    {
        using IDisposable admissionTransition = BeginTransition(item, executing: false);
        PreparedDownload prepared = Prepare(item);
        AdmissionWaiter waiter;
        LinkedListNode<AdmissionWaiter> node;
        while (true)
        {
            Task? cleanup;
            lock (_stateLock)
            {
                if (_stopping || _cancelledThreads.TryGetValue(item.Thread, out _)) return false;
                cleanup = route == null ? CleanupWaitLocked(item) : null;
            }
            if (cleanup == null)
            {
                try
                {
                    if (!await WaitForProducerAsync(cancellationToken, item.Thread).ConfigureAwait(false)) return false;
                }
                catch (QueueStoppingException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Stop can win before this caller has published an AdmissionWaiter.
                    // A closed queue still completes admission with false; it must not leak
                    // the internal stop sentinel to a caller that did not cancel its request.
                    return false;
                }
                bool admitted = false;
                AdmissionWaiter? created = null;
                LinkedListNode<AdmissionWaiter>? createdNode = null;
                try
                {
                    // Catalog-free Chan watches bind at the journal. Capacity and target
                    // waits below never hold the settings gate.
                    using IDisposable? routing = route == null ? null
                        : await route.EnterChanMediaAdmissionAsync(cancellationToken).ConfigureAwait(false);
                    if (route != null)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        item = route.RouteObservedMedia(item, route.MediaOutputRoot).WithConfirmedChanRoot(route.ConfirmedChanRoot);
                        prepared = Prepare(item);
                        lock (_stateLock) cleanup = CleanupWaitLocked(item);
                    }
                    if (cleanup == null)
                    {
                        using Transition transition = await EnterDurableAsync(item, cancellationToken: cancellationToken).ConfigureAwait(false);
                        // Store I/O happens outside the state lock; ownership is re-validated before publication.
                        if (!PrepareDurableAdmission(ref item, prepared, expected, transition.Admission, route,
                            allowVerifiedReceipt: parkBlocked && expected == null, cancellationToken: cancellationToken)) return false;
                        lock (_stateLock)
                        {
                            if (_stopping || _cancelledThreads.TryGetValue(item.Thread, out _)) return false;
                            cleanup = CleanupWaitLocked(item);
                            if (cleanup == null)
                            {
                                created = new AdmissionWaiter(item, prepared.Job, parkBlocked);
                                createdNode = _admissionWaiters.AddLast(created);
                                PulseCapacityLocked();
                                admitted = true;
                            }
                        }
                    }
                }
                catch (ProducerSuspendedException) { continue; }
                if (admitted)
                {
                    waiter = created!;
                    node = createdNode!;
                    break;
                }
            }
            using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, StoppingToken);
            try { await cleanup!.WaitAsync(waiting.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _lifetime.IsCancellationRequested)
            {
                return false;
            }
        }
        try
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiter.Closed.Token);
            DownloadItem? ready = await WaitForTargetAsync(item, linked.Token, parkBlocked, expected).ConfigureAwait(false);
            if (ready == null) return false;
            item = ready;
            if (BeforeFinalAdmission != null) await BeforeFinalAdmission(item).ConfigureAwait(false);
            lock (_stateLock) { waiter.Item = item; waiter.TargetReady = true; PulseCapacityLocked(); }
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WaitForProducerAsync(linked.Token).ConfigureAwait(false);
                Task changed;
                bool selected;
                bool blocked;
                lock (_stateLock)
                {
                    if (_stopping || _cancelledThreads.TryGetValue(item.Thread, out _)) return false;
                    blocked = parkBlocked && IsTargetBlocked(item);
                    selected = !blocked && ReferenceEquals(NextWaiterLocked(), waiter);
                    changed = waiter.Woken;
                }
                if (item.QueueProfileFailure == null) RequireCurrentAdmissionTarget(item);
                if (blocked)
                {
                    try
                    {
                        if (TryParkBlockedAdmission(ref item, expected)) return false;
                        lock (_stateLock) { waiter.Item = item; PulseCapacityLocked(); }
                        continue;
                    }
                    catch (ProducerSuspendedException) { continue; }
                }
                if (selected)
                {
                    // The final boundary is resource fence -> store -> short state lock. An old
                    // waiter cannot overwrite a newer admitted descriptor while awaiting target/capacity.
                    try
                    {
                        (bool accepted, bool full, item, changed) = await TryAdmitWaiterAsync(item, prepared, waiter, expected, changed, linked.Token).ConfigureAwait(false);
                        if (!full) return accepted;
                    }
                    catch (ProducerSuspendedException) { continue; }
                }
                await changed.WaitAsync(linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
            (waiter.Closed.IsCancellationRequested || _lifetime.IsCancellationRequested)) { return false; }
        finally
        {
            lock (_stateLock) { _admissionWaiters.Remove(node); PulseCapacityLocked(); }
            waiter.Closed.Dispose();
        }
    }

    private async ValueTask<(bool Accepted, bool Full, DownloadItem Item, Task Changed)> TryAdmitWaiterAsync(
        DownloadItem item, PreparedDownload prepared, AdmissionWaiter waiter, MediaWork? expected,
        Task changed, CancellationToken cancellationToken)
    {
        using Transition transition = await EnterDurableAsync(item, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!PrepareQueueProfile(ref item, transition.Admission, out _, scheduled: expected != null))
            return (false, false, item, changed);
        if (item.QueueProfileFailure == null && !CanRunDurableLocked(item, transition.Admission, expected))
            return (false, false, item, changed);
        lock (_stateLock)
        {
            if (!ReferenceEquals(waiter.Item, item)) { waiter.Item = item; PulseCapacityLocked(); }
            changed = waiter.Woken;
        }
        // A target change may have completed the previous signal. Recheck before a full queue can send us to sleep.
        if (item.QueueProfileFailure == null) RequireCurrentAdmissionTarget(item);
        bool accepted = TryEnqueuePrepared(item, prepared, out bool full, fromWaiter: true, expectedWaiter: waiter, admission: transition.Admission);
        if (!full)
        {
            lock (_stateLock) _preferManualAdmission = GetPriorityLocked(waiter.Thread) != DownloadPriority.Manual;
        }
        return (accepted, full, item, changed);
    }

    private static PreparedDownload Prepare(DownloadItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Prepare(item.Thread, item.MediaIdentifier, item.Variant, item.DestinationPath);
    }

    private static PreparedDownload Prepare(IThread thread, string mediaIdentifier, string variant, string path)
    {
        ThreadIdentity threadIdentity = GetThreadIdentity(thread);
        string destinationPath = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) destinationPath = destinationPath.ToUpperInvariant();
        return new PreparedDownload(threadIdentity, new JobIdentity(threadIdentity, mediaIdentifier, variant, destinationPath));
    }

    /// <summary>Caller holds the resource fence, never _stateLock during I/O.</summary>
    private bool PrepareDurableAdmission(ref DownloadItem item, PreparedDownload prepared, MediaWork? expected = null,
        ProfileAdmissionToken? admission = null, BaseThread? route = null, bool allowVerifiedReceipt = false, CancellationToken cancellationToken = default)
    {
        if (!PrepareQueueProfile(ref item, admission, out ProfileLease? lease, scheduled: expected != null)) return false;
        // Keep a profile mismatch as a deferred failure, without consulting the
        // recycle bin, binding a volume or letting the descriptor own a journal row.
        if (item.QueueProfileFailure != null) return true;
        if (_mediaStore.ReservedDownloadPath(lease?.ProfileDirectory, item) != null)
            return false;
        IWorkStateStore? store = JournalFor(item);
        if (store == null) return true;
        WorkResource owner;
        lock (_stateLock)
        {
            if (_quarantined.Contains(prepared.Job) || CleanupWaitLocked(item) != null) return false;
            if (!_workOwners.TryGetValue(item.Thread, out WorkResource? found) || _cancelledThreads.TryGetValue(item.Thread, out _)) return false;
            owner = found;
            if (!ItemOwnerCurrentLocked(item, owner)) return false;
        }
        item = item.WithWorkAuthority(owner.Url, owner.Generation);
        MediaWork? previous = FindMedia(store, owner, item);
        // A scheduler retry owns an exact journal row. It may settle it locally before
        // waiting for target/capacity, but cannot admit a descriptor that superseded it.
        if (expected != null && !WorkStateComparison.Equal(previous, expected)) return false;
        // Reobservations inherit existing bindings. A completed legacy row may recover
        // a missing binding from its confirmed root and an existing original.
        string? volume = previous == null ? FirstChanVolume(item) : previous.TargetVolume;
        item = item.WithTargetVolume(volume);
        // A pre-revision journal row may acquire host revision evidence on its
        // next observation. The same provider retrieval keeps its retry budget.
        bool legacyEvidenceUpgrade = previous != null && previous.AcquisitionRevisionKey == null
            && item.AcquisitionRevisionKey != null && SameProviderRetrieval(previous, item);
        // A completed row keeps its journal payload until a worker has bound the new references (see below).
        bool completedEvidenceUpgrade = legacyEvidenceUpgrade && previous!.Status == MediaWorkStatus.Succeeded;
        bool newRevision = previous != null && !SameRetrieval(previous, item) && !legacyEvidenceUpgrade;
        if (!newRevision && previous is { Status: MediaWorkStatus.Succeeded, NeedsStorageCheck: false })
        {
            lock (_stateLock) if (IsLegacyTargetDeferredLocked(previous)) return false;
        }
        if (previous is { NeedsStorageCheck: true } && !newRevision)
        {
            // A startup measurement already owns this row unless the original can be decided without a read.
            if (!ReleaseDeferredLegacyTargetForCheck(previous)) return false;
            bool inFlight;
            lock (_stateLock) inFlight = _jobs.ContainsKey(prepared.Job);
            if (!inFlight && ReconcileObservedTarget(item, owner, previous, prepared.Job, admission,
                cancellationToken.CanBeCanceled ? cancellationToken : StoppingToken))
            {
                route?.RememberJournalDestination(item);
                return false;
            }
        }
        if (expected != null) return true;
        if (previous is { CanRecoverLegacyTarget: true }) return false;
        DateTimeOffset now = _timeProvider.GetUtcNow();
        // A missing or replaced original of a confirmed legacy completion is a repair, not a renewal (see below).
        bool repairNow = false;
        if (previous is { Status: MediaWorkStatus.Succeeded, LegacyTarget: { } legacy } && !newRevision)
        {
            // A reobservation may carry revision references the historical manifest never had.
            // Verify the saved acquisition locally; those new references do not authorize a transfer.
            if (!CanRenewCompletedMedia(item.Thread, owner)) return false;
            RegularProfileFileIdentity? current = RegularProfileFile.TryGetIdentity(item.DestinationPath);
            if (legacy.File is { } measured && current != measured)
            {
                // The measured file is gone or was replaced since its confirmation. It takes the download path at once,
                // like a missing original of any completed row: the worker restores it with one hash when the bytes
                // still match, or transfers it again, and binds it in the manifest. The throttled background lane
                // (start delay, read budget, idle downloads only) is for renewals of unchanged files.
                repairNow = true;
            }
            else
            {
                TimeSpan? age = now - legacy.CheckedAt;
                if (age >= TimeSpan.Zero && age < TimeSpan.FromHours(CompletedMediaVerificationHours)
                    && legacy.File != null && _targets.ReadVolume(TargetPath(item)) == previous.TargetVolume) return false;
                ScheduleCompletedMediaVerification(legacyEvidenceUpgrade ? RestoreItem(item.Thread, previous) : item,
                    owner, previous, prepared.Job);
                return false;
            }
        }
        // The first receipt of a completed row under new evidence is measured by the background lane at its file rate
        // and read budget while downloads are idle, not by a download slot next to real transfers. Its migration job
        // restores the saved original under the new evidence (one hash, which also yields the receipt) and commits
        // keys, references and result together, after the manifest binding is written and the original verified
        // (RecordDurableResultLocked). Until then the journal keeps the pre-revision row, so a job that is interrupted,
        // dropped or lost at exit leaves nothing half-upgraded and the next observation proposes it again. Migration
        // jobs also run for watches that no longer poll and in the opt-in tray profile, at the lane's rate and budget.
        // A missing or differently sized original, and observations that take no receipts, use the repair path.
        if (completedEvidenceUpgrade && allowVerifiedReceipt && previous is { LegacyTarget: null, ManualAttempt: false, DueAt: null })
        {
            // A historical conflict publication may live at another filename or have an accepted provider size mismatch.
            // Keep its historical references until the due hash can publish the new binding atomically.
            if (previous.VerificationReceipt?.ProvisionalUntil != null && HasVerifiedMediaReceipt(item, owner, previous, now, out _))
            {
                route?.RememberJournalDestination(item);
                return false;
            }
            if (RegularProfileFile.TryGetIdentity(item.DestinationPath) is { } original
                && (previous.ExpectedSize is not long expectedSize || original.Size == expectedSize))
            {
                route?.RememberJournalDestination(item);
                ScheduleCompletedMediaVerification(item, owner, previous, prepared.Job, migration: true);
                return false;
            }
        }
        MediaWork next = previous == null || newRevision ? new MediaWork
        {
            ResourceUrl = owner.Url, Generation = owner.Generation, MediaIdentifier = item.MediaIdentifier, Variant = item.Variant,
            DestinationPath = item.DestinationPath, TargetVolume = volume, DownloadUrl = item.DownloadUri.AbsoluteUri,
            ExpectedSize = item.ExpectedSize, ExpectedMd5 = item.ExpectedMd5, ExpectedSha256 = item.ExpectedSha256, ExpectedSha1 = item.ExpectedSha1, ProviderSizeHint = item.ProviderSizeHint,
            ThumbnailUrl = item.ThumbnailUri?.AbsoluteUri, PreviewOnly = item.PreviewOnly, PreviewForRevisionKeys = item.PreviewForRevisionKeys,
            AcquisitionRevisionKey = item.AcquisitionRevisionKey, AttachmentReferences = item.AttachmentReferences,
            OriginalFileName = item.OriginalFileName, LegacyPath = item.LegacyPath,
            Status = MediaWorkStatus.Ready
        } : previous with
        {
            TargetVolume = volume,
            DownloadUrl = item.DownloadUri.AbsoluteUri,
            OriginalFileName = item.OriginalFileName,
            LegacyPath = item.LegacyPath,
            ThumbnailUrl = item.ThumbnailUri?.AbsoluteUri ?? previous.ThumbnailUrl,
            PreviewOnly = item.PreviewOnly || previous.PreviewOnly,
            PreviewForRevisionKeys = item.PreviewForRevisionKeys ?? previous.PreviewForRevisionKeys,
            AcquisitionRevisionKey = item.AcquisitionRevisionKey,
            AttachmentReferences = item.AttachmentReferences,
            Status = completedEvidenceUpgrade ? MediaWorkStatus.Ready : previous.Status,
            CommittedAssetId = legacyEvidenceUpgrade ? null : previous.CommittedAssetId,
            ResumeReceipt = legacyEvidenceUpgrade ? null : previous.ResumeReceipt,
            VerificationReceipt = !legacyEvidenceUpgrade && previous.TargetVolume == volume
                && Equals(previous.AttachmentReferences, item.AttachmentReferences)
                ? previous.VerificationReceipt : null
        };
        if (repairNow) next = next with { Status = MediaWorkStatus.Ready };
        if (next.RequiresTargetConfirmation)
        {
            // Do not rewrite an unresolved historical retry on passive observations.
            if (previous == null || !previous.RequiresTargetConfirmation)
            {
                if (WorkStateAccess.For(store).TryCommitMedia(next with { Status = MediaWorkStatus.NeedsIntervention }, previous, admission))
                {
                    route?.RememberJournalDestination(item);
                    _changes.Signal();
                }
            }
            return false;
        }
        if (next.Status is MediaWorkStatus.NeedsIntervention or MediaWorkStatus.Expired or MediaWorkStatus.Excluded) return false;
        if (HasPendingMissingResponse(next) && owner.EndObservedAt is DateTimeOffset end && now >= end.AddHours(12)) return false;
        WorkStateAccess work = WorkStateAccess.For(store);
        bool unchanged = WorkStateComparison.Equal(next, previous);
        if (unchanged)
        {
            // Generation and intent only: the full row of a finished thread carries its final snapshot text.
            WorkOwner? current = work.FindOwner(owner.Url);
            if (current == null || current.Value.Generation != owner.Generation || current.Value.Intent == WorkIntent.Suppressed)
                return false;
        }
        else if (!work.TryCommitMedia(next, previous, admission)) return false;
        if ((newRevision || legacyEvidenceUpgrade) && TakeDownloadPartial(prepared.Job) is { } superseded)
            _mediaStore.DiscardDownloadPartial(superseded);
        route?.RememberJournalDestination(item);
        if (allowVerifiedReceipt && !repairNow && next is { Status: MediaWorkStatus.Succeeded, ManualAttempt: false, DueAt: null })
        {
            // Inactive originals belong to the sparse read-only inventory, not the repair queue.
            if (!CanRenewCompletedMedia(item.Thread, owner)) return false;
            if (HasVerifiedMediaReceipt(item, owner, next, now, out bool repairNeeded)) return false;
            if (!repairNeeded)
            {
                // Optional: without a durable proof, a file measured in this session may wait for its next full read.
                if (HasSessionVerifiedOriginal(item, owner, next, prepared.Job, now))
                {
                    if (item.Thread is BaseThread verifiedThread && verifiedThread.IsMediaDownloaded(item.MediaIdentifier, item.Variant, item.DestinationPath))
                        verifiedThread.MarkMediaAsDownloaded(item.MediaIdentifier, item.DestinationPath, item.Variant);
                    return false;
                }
                ScheduleCompletedMediaVerification(item, owner, next, prepared.Job);
                if (item.Thread is BaseThread scheduledThread && scheduledThread.IsMediaDownloaded(item.MediaIdentifier, item.Variant, item.DestinationPath))
                    scheduledThread.MarkMediaAsDownloaded(item.MediaIdentifier, item.DestinationPath, item.Variant);
                return false;
            }
        }
        if (next.DueAt is DateTimeOffset due && due > now)
        {
            lock (_stateLock)
            {
                if (!OwnerStillCurrentLocked(item.Thread, owner)) return false;
                if (!_scheduled.TryGetValue(prepared.Job, out ScheduledWork? scheduled)
                    || scheduled.Work != next || scheduled.Item.DownloadUri != item.DownloadUri)
                {
                    _scheduled[prepared.Job] = new ScheduledWork(item, next);
                    SignalScheduleLocked();
                }
            }
            return false;
        }
        lock (_stateLock)
        {
            if (!ItemOwnerCurrentLocked(item, owner)) return false;
            _scheduled.Remove(prepared.Job);
        }
        return true;
    }

    private string? FirstChanVolume(DownloadItem item)
    {
        string directory = TargetPath(item);
        if (item.ConfirmedChanRoot is not { } root) return _targets.ReadVolume(directory);
        // An older catalog decision can still supply its own path. A different configured
        // root cannot authorize that path, even if it is an ancestor on the same filesystem.
        if (!ProfileSnapshot.PathComparer.Equals(StorageLayout.FindThreadRoot(directory, item.Thread), root.Path)) return null;
        string? observed = _targets.ReadVolume(directory);
        if (observed != null && observed != root.Volume && _targets.ReadVolume(root.Path) == root.Volume)
            return null; // A separate child mount needs its own explicit confirmation.
        // A missing root can expose its writable parent. Park work on the confirmed
        // volume so it resumes only when the target directory resolves there again.
        return root.Volume;
    }

    /// <summary>True while the thread still owns the same durable resource generation and is not being cancelled.</summary>
    private bool OwnerStillCurrentLocked(IThread thread, WorkResource owner)
        => _workOwners.TryGetValue(thread, out WorkResource? current)
            && current.Generation == owner.Generation && string.Equals(current.Url, owner.Url, StringComparison.Ordinal)
            && !_stopping && current.Intent != WorkIntent.Suppressed
            && !_retiringThreads.TryGetValue(thread, out _) && !_cancelledThreads.TryGetValue(thread, out _);

    public void UpdateWorkOwner(IThread thread, WorkResource resource)
    {
        lock (_stateLock)
        {
            if (_workOwners.ContainsKey(thread))
            {
                _workOwners[thread] = resource.WithoutFinalSnapshot();
                SignalScheduleLocked();
            }
        }
    }

    private bool TryEnqueuePrepared(DownloadItem item, PreparedDownload prepared, out bool full, bool fromWaiter,
        AdmissionWaiter? expectedWaiter = null, ProfileAdmissionToken? admission = null, ScheduledWork? verification = null)
    {
        if (item.Thread is IExternalMediaWorkOwner external)
            return TryEnqueueExternalPrepared(item, prepared, external, out full, fromWaiter, expectedWaiter, admission);
        full = false;
        ThreadIdentity threadIdentity = prepared.Thread;
        JobIdentity jobIdentity = prepared.Job;
        string url = item.DownloadUri.ToString();
        List<QueuedDownload> ready;
        lock (_stateLock)
        {
            if (expectedWaiter != null && !ReferenceEquals(NextWaiterLocked(), expectedWaiter)) { full = true; return false; }
            if (CleanupWaitLocked(item) != null) { full = verification == null; return false; }
            if (_stopping || _cancelledThreads.TryGetValue(item.Thread, out _)
                || JournalFor(item) != null && (!_workOwners.TryGetValue(item.Thread, out WorkResource? itemOwner) || !ItemOwnerCurrentLocked(item, itemOwner)))
            {
                return false;
            }
            if (verification != null)
            {
                if (!ReferenceEquals(_scheduled.GetValueOrDefault(jobIdentity), verification)) return false;
                if (!CanStartBackgroundLaneLocked(verification.Migration))
                { full = true; return false; }
            }

            if (_jobs.TryGetValue(jobIdentity, out QueuedDownload? existing))
            {
                if (!ReferenceEquals(existing.Item.Thread, item.Thread)) return false;
                if (item.QueueProfileFailure != null) return false;
                DownloadItem latest = existing.Replacement ?? existing.Item;
                if (latest.QueueProfileFailure == null && SameRetrieval(latest, item)) return false;
                // Active bytes and accepted failure notices cannot be overwritten.
                // Only their executable successor can coalesce with a later observation.
                if (existing.IsActive || existing.Item.QueueProfileFailure != null)
                {
                    bool needsSuccessor = existing.Item.QueueProfileFailure != null || !SameRetrieval(existing.Item, item);
                    if (needsSuccessor && existing.Replacement == null)
                    {
                        if (!HasPendingSlotLocked(threadIdentity.Source))
                        { full = true; return false; }
                        _reservedSuccessors++;
                        if (expectedWaiter != null) RecordUserAdmissionLocked(expectedWaiter.Thread);
                    }
                    bool releasedSuccessor = !needsSuccessor && existing.Replacement != null;
                    if (releasedSuccessor) _reservedSuccessors--;
                    existing.Replacement = needsSuccessor ? item : null;
                    if (releasedSuccessor) PulseCapacityLocked();
                }
                else
                {
                    ReviseBlockedDemandLocked(existing.Item, item);
                    DetachFilter(existing);
                    existing.Item = item;
                    existing.Verification = null;
                    AttachFilter(existing);
                }
                ready = new List<QueuedDownload>();
            }
            else
            {
                bool workerSlot = !HasPendingSlotLocked(threadIdentity.Source);
                if (IsTargetBlocked(item) || (!fromWaiter && NextWaiterLocked() != null)
                    || !HasTotalAdmissionSpaceLocked()
                    || workerSlot && !HasWorkerAdmissionSlotLocked(item, threadIdentity.Source))
                { full = true; return false; }

                if (_threads.TryGetValue(threadIdentity, out ThreadState? threadState))
                {
                    if (!ReferenceEquals(threadState.Thread, item.Thread))
                    {
                        return false;
                    }
                }
                else
                {
                    // Join the current service round rather than starting at epoch zero: a stream
                // of new watches must not continually overtake an older waiting watch.
                threadState = new ThreadState(threadIdentity, item.Thread) { LastDispatch = _dispatchSequence - 1 };
                    _threads.Add(threadIdentity, threadState);
                }

                if (_jobs.Count == 0)
                {
                    _idleCompletion = CreateCompletionSource();
                }

                QueuedDownload job = new QueuedDownload(jobIdentity, url, item, threadState) { Verification = verification };
                if (verification != null) _scheduled.Remove(jobIdentity);
                _jobs.Add(jobIdentity, job);
                AttachFilter(job);
                (workerSlot ? _interruptedDownloads : _pendingDownloads).AddLast(job);
                if (expectedWaiter != null) RecordUserAdmissionLocked(expectedWaiter.Thread);
                threadState.OutstandingJobs++;
                ready = ReserveWorkersLocked();
            }
        }

        StartWorkers(ready);
        _changes.Signal();
        return true;
    }

    // Three-phase handover for external owners: reserve capacity under _stateLock (no I/O),
    // commit durable admission outside _stateLock under the caller's profile admission token,
    // then publish the job and start workers (or release the reservation fail-closed).
    private bool TryEnqueueExternalPrepared(DownloadItem item, PreparedDownload prepared, IExternalMediaWorkOwner external,
        out bool full, bool fromWaiter, AdmissionWaiter? expectedWaiter, ProfileAdmissionToken? admission)
    {
        full = false;
        ThreadIdentity threadIdentity = prepared.Thread;
        JobIdentity jobIdentity = prepared.Job;
        string url = item.DownloadUri.ToString();
        bool addedTransit = false;
        bool workerSlot;
        lock (_stateLock)
        {
            if (expectedWaiter != null && !ReferenceEquals(NextWaiterLocked(), expectedWaiter)) { full = true; return false; }
            if (CleanupWaitLocked(item) != null) { full = true; return false; }
            if (_stopping || _cancelledThreads.TryGetValue(item.Thread, out _)) return false;
            if (_jobs.ContainsKey(jobIdentity)) return false;
            workerSlot = !HasPendingSlotLocked(threadIdentity.Source);
            if (IsTargetBlocked(item) || (!fromWaiter && NextWaiterLocked() != null)
                || !HasTotalAdmissionSpaceLocked()
                || workerSlot && !HasWorkerAdmissionSlotLocked(item, threadIdentity.Source))
            { full = true; return false; }
            if (_threads.TryGetValue(threadIdentity, out ThreadState? existingThread)
                && !ReferenceEquals(existingThread.Thread, item.Thread))
                return false;
            ReserveExternalAdmissionLocked(threadIdentity.Source, workerSlot);
            addedTransit = _cleanupTransits.Add(item);
            if (expectedWaiter != null) expectedWaiter.TargetReady = false;
            PulseCapacityLocked();
        }

        bool committed;
        try
        {
            RequireCurrentAdmissionTarget(item);
            committed = external.TryCommitAdmission(item, admission);
        }
        catch
        {
            lock (_stateLock)
            {
                ReleaseExternalAdmissionLocked(threadIdentity.Source, workerSlot);
                if (addedTransit) _cleanupTransits.Remove(item);
                PulseCapacityLocked();
            }
            throw;
        }

        List<QueuedDownload> ready;
        bool stoppedAfterCommit = false;
        lock (_stateLock)
        {
            ReleaseExternalAdmissionLocked(threadIdentity.Source, workerSlot);
            if (addedTransit) _cleanupTransits.Remove(item);
            if (!committed || _cancelledThreads.TryGetValue(item.Thread, out _))
            {
                PulseCapacityLocked();
                return false;
            }
            if (_stopping)
            {
                PulseCapacityLocked();
                stoppedAfterCommit = true;
                ready = new List<QueuedDownload>();
            }
            else if (_jobs.ContainsKey(jobIdentity)
                || (_threads.TryGetValue(threadIdentity, out ThreadState? existing) && !ReferenceEquals(existing.Thread, item.Thread)))
            {
                PulseCapacityLocked();
                return false;
            }
            else
            {
                if (!_threads.TryGetValue(threadIdentity, out ThreadState? threadState))
                {
                    threadState = new ThreadState(threadIdentity, item.Thread) { LastDispatch = _dispatchSequence - 1 };
                    _threads.Add(threadIdentity, threadState);
                }
                if (_jobs.Count == 0) _idleCompletion = CreateCompletionSource();
                QueuedDownload job = new QueuedDownload(jobIdentity, url, item, threadState);
                _jobs.Add(jobIdentity, job);
                AttachFilter(job);
                // A worker-budget reservation keeps its admission if pause, target or limits
                // change during the durable commit, just like work interrupted after dispatch.
                (workerSlot ? _interruptedDownloads : _pendingDownloads).AddLast(job);
                if (expectedWaiter != null) RecordUserAdmissionLocked(expectedWaiter.Thread);
                threadState.OutstandingJobs++;
                ready = ReserveWorkersLocked();
            }
        }

        if (stoppedAfterCommit)
        {
            NotifyExternalCancelled(item, ExternalMediaCancellation.Stopped);
            return true;
        }

        StartWorkers(ready);
        _changes.Signal();
        return true;
    }

    /// <summary>
    /// Waits for the current busy period to end without closing admission. A later
    /// submission can start another busy period after this task completes.
    /// </summary>
    public Task WaitForIdleAsync()
    {
        lock (_stateLock)
        {
            return _idleCompletion.Task;
        }
    }

    public void CancelDownloadsForThread(IThread thread)
    {
        _ = CancelDownloadsForThreadAsync(thread);
    }

    /// <summary>
    /// Closes admission for this instance, removes waiting jobs and waits for its
    /// active workers. New instances of its identity may start after those finish.
    /// </summary>
    public Task CancelDownloadsForThreadAsync(IThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ThreadIdentity identity = GetThreadIdentity(thread);
        _tagReconciledThreads.TryRemove(new ResourceId(thread.Board.ImageBoard.Name, thread.Board.BoardCode, thread.ThreadId), out _);
        Cleanup cleanup = new Cleanup();
        ThreadState? threadState;
        List<QueuedDownload> ready;
        AdmissionWaiter[] waiters;
        List<DownloadItem> cancelledExternal = new();
        List<MediaDownloadPartial> partials = new();
        lock (_stateLock)
        {
            _cancelledThreads.GetValue(thread, static (IThread _) => new object());
            waiters = _admissionWaiters.Where(waiter => ReferenceEquals(waiter.Thread, thread)).ToArray();
            _workOwners.Remove(thread);
            foreach (JobIdentity key in _scheduled.Where(entry => ReferenceEquals(entry.Value.Item.Thread, thread))
                .Select(entry => entry.Key).ToArray()) _scheduled.Remove(key);
            foreach (JobIdentity key in _downloadPartials.Where(entry => ReferenceEquals(entry.Value.Item.Thread, thread))
                .Select(entry => entry.Key).ToArray())
            {
                partials.Add(_downloadPartials[key]);
                _downloadPartials.Remove(key);
            }
            if (_workStore != null) SignalScheduleLocked();
            if (!_threads.TryGetValue(identity, out threadState) || !ReferenceEquals(threadState.Thread, thread))
            {
                PulseCapacityLocked();
                threadState = null;
                ready = new();
            }
            else
            {
                // Keep the CTS alive while cancellation callbacks execute outside the
                // lock, even if the final worker finishes at the same time.
                threadState.CancellationLeases++;
                cancelledExternal = RemovePendingJobsLocked(threadState);
                RetireThreadIfIdleLocked(threadState, cleanup);
                SignalIdleIfNeededLocked(cleanup);
                ready = ReserveWorkersLocked();
            }
        }

        foreach (MediaDownloadPartial partial in partials) _mediaStore.DiscardDownloadPartial(partial);
        // External owners have no chan notification path: notify them outside the state lock.
        foreach (DownloadItem item in cancelledExternal) NotifyExternalCancelled(item, ExternalMediaCancellation.Cancelled);
        RunCleanup(cleanup);
        Task waiterCancellation = CancelWaitersAsync(waiters);
        Task cancellation = threadState == null ? Task.CompletedTask : CancelThreadStateAsync(threadState);
        StartWorkers(ready);
        _changes.Signal();
        return Task.WhenAll(cancellation, waiterCancellation);
    }

    public void StopAll()
    {
        _ = StopAllAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAllAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Permanently closes admission, cancels jobs and waits for all workers.
    /// Repeated calls return the same stop operation.
    /// </summary>
    public Task StopAllAsync()
    {
        Cleanup cleanup = new Cleanup();
        List<ThreadState> threads;
        TaskCompletionSource stopCompletion;
        AdmissionWaiter[] waiters;
        List<DownloadItem> stoppedExternal = new();
        lock (_stateLock)
        {
            if (_stopCompletion != null)
            {
                return _stopCompletion.Task;
            }

            _stopping = true;
            _downloadPartials.Clear();
            _tagReconciledThreads.Clear();
            _producerClosed = true;
            _metadataAdmission.Close();
            waiters = _admissionWaiters.ToArray();
            _scheduleChanged.TrySetResult();
            _resumed.TrySetResult();
            _producerResumed.TrySetResult();
            stopCompletion = CreateCompletionSource();
            _stopCompletion = stopCompletion;
            threads = new List<ThreadState>(_threads.Values);
            foreach (ThreadState threadState in threads)
            {
                threadState.CancellationLeases++;
            }

            while (_interruptedDownloads.First is LinkedListNode<QueuedDownload> interrupted)
            {
                _interruptedDownloads.RemoveFirst();
                _jobs.Remove(interrupted.Value.Identity);
                if (interrupted.Value.Replacement != null) _reservedSuccessors--;
                DetachFilter(interrupted.Value);
                interrupted.Value.ThreadState.OutstandingJobs--;
                if (interrupted.Value.Item.Thread is IExternalMediaWorkOwner) stoppedExternal.Add(interrupted.Value.Item);
            }

            while (_pendingDownloads.First is LinkedListNode<QueuedDownload> node)
            {
                QueuedDownload job = node.Value;
                _pendingDownloads.RemoveFirst();
                _jobs.Remove(job.Identity);
                if (job.Replacement != null) _reservedSuccessors--;
                DetachFilter(job);
                job.ThreadState.OutstandingJobs--;
                if (job.Item.Thread is IExternalMediaWorkOwner) stoppedExternal.Add(job.Item);
            }

            foreach (ThreadState threadState in threads)
            {
                RetireThreadIfIdleLocked(threadState, cleanup);
            }

            SignalIdleIfNeededLocked(cleanup);
            PulseCapacityLocked();
        }

        Task waiterCancellation = CancelWaitersAsync(waiters);
        _lifetime.Cancel();
        // Queued and interrupted external jobs never reach a worker again. A stop is not an owner
        // decision, so they are told Stopped and keep their own durable request for recovery.
        foreach (DownloadItem item in stoppedExternal) NotifyExternalCancelled(item, ExternalMediaCancellation.Stopped);
        RunCleanup(cleanup);
        _changes.Signal();
        _ = CompleteStopAsync(threads, stopCompletion, waiterCancellation);
        return stopCompletion.Task;
    }

    public void UpdateMaxParallelDownloads(int newMax)
    {
        if (newMax <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(newMax), "Max parallel downloads must be greater than zero.");
        }

        List<QueuedDownload> ready;
        lock (_stateLock)
        {
            _maxParallelDownloads = newMax;
            ready = ReserveWorkersLocked();
        }

        StartWorkers(ready);
        _changes.Signal();
    }

    public void UpdateMaxBandwidth(long newMaxBytesPerSecond)
    {
        _bandwidthLimiter.UpdateMaxBytesPerSecond(newMaxBytesPerSecond);
    }

    private DownloadPriority GetPriorityLocked(IThread thread) =>
        _priorities.TryGetValue(thread, out PriorityState? state) ? state.Priority : DownloadPriority.Manual;

    private AdmissionWaiter? NextWaiterLocked()
    {
        if (_admissionWaiters.Count == 0) return null;
        DownloadPriority preferred = _preferManualAdmission ? DownloadPriority.Manual : DownloadPriority.BoardDiscovery;
        bool hasSpace = HasTotalAdmissionSpaceLocked();
        bool sourceLimitBinds = SourceLimitBindsLocked;
        bool preferWorker = false;
        Dictionary<string, bool>? pendingBySource = null;
        AdmissionWaiter? high = null, normal = null;
        foreach (AdmissionWaiter waiter in _admissionWaiters)
        {
            if (!waiter.TargetReady || CleanupWaitLocked(waiter.Item) != null || IsTargetBlocked(waiter.Item)) continue;
            bool worker = false;
            string source = waiter.Identity.Thread.Source;
            if (_jobs.TryGetValue(waiter.Identity, out QueuedDownload? job))
            {
                // Duplicates and revisions that coalesce in place can leave even a full queue.
                if (ReferenceEquals(job.Item.Thread, waiter.Thread) && waiter.Thread is not IExternalMediaWorkOwner
                    && waiter.Item.QueueProfileFailure == null && (job.IsActive || job.Item.QueueProfileFailure != null)
                    && job.Replacement == null && !CanReservePending(source)
                    && (job.Item.QueueProfileFailure != null || !SameRetrieval(job.Item, waiter.Item)))
                    continue;
            }
            else
            {
                if (!hasSpace) continue;
                worker = HasWorkerAdmissionSlotLocked(waiter.Item, source);
                if (!worker && !CanReservePending(source)) continue;
            }

            if (sourceLimitBinds && worker && !preferWorker)
            {
                high = normal = null;
                preferWorker = true;
            }
            if (preferWorker && !worker) continue;
            if (GetUserPriorityLocked(waiter.Thread) == UserDownloadPriority.High)
            {
                if (high == null || GetPriorityLocked(high.Thread) != preferred && GetPriorityLocked(waiter.Thread) == preferred)
                    high = waiter;
            }
            else if (normal == null || GetPriorityLocked(normal.Thread) != preferred && GetPriorityLocked(waiter.Thread) == preferred)
                normal = waiter;
            if ((!sourceLimitBinds || preferWorker) && high != null && normal != null
                && GetPriorityLocked(high.Thread) == preferred && GetPriorityLocked(normal.Thread) == preferred)
                break;
        }
        return PreferredUserGroupLocked(high != null, normal != null, admission: true) == UserDownloadPriority.High ? high : normal;

        bool CanReservePending(string source)
        {
            if (PendingReservationsLocked >= _maxPendingDownloads) return false;
            if (!sourceLimitBinds) return true;
            pendingBySource ??= new(StringComparer.Ordinal);
            if (pendingBySource.TryGetValue(source, out bool available)) return available;
            return pendingBySource[source] = HasPendingSlotLocked(source);
        }
    }

    /// <summary>
    /// Wakes target probes and parked producers, but only the admission waiter that would be selected now,
    /// plus parking waiters whose target is blocked. Every selection change pulses again, so the next
    /// waiter is woken when its predecessor is admitted, leaves or sleeps on a full queue.
    /// </summary>
    private void PulseCapacityLocked(bool everyWaiter = false)
    {
        TaskCompletionSource previous = _capacityChanged;
        _capacityChanged = CreateCompletionSource();
        previous.TrySetResult();
        AdmissionWaiter? selected = everyWaiter ? null : NextWaiterLocked();
        long woken = 0;
        if (selected != null) { selected.Wake(); woken++; }
        foreach (AdmissionWaiter waiter in _admissionWaiters)
        {
            if (ReferenceEquals(waiter, selected)) continue;
            if (everyWaiter || waiter.ParkBlocked && waiter.TargetReady && IsTargetBlocked(waiter.Item)) { waiter.Wake(); woken++; }
        }
        Interlocked.Add(ref _admissionWakeups, woken);
    }

    /// <summary>Total admission-waiter wakeups; a pulse wakes the selected waiter, not every waiter.</summary>
    internal long AdmissionWakeupsForTests => Interlocked.Read(ref _admissionWakeups);
    private long _admissionWakeups;

    private List<QueuedDownload> ReserveWorkersLocked()
    {
        // A failed target can also own jobs already accepted into the pending queue.
        // Keep their identities and owners for recovery while releasing their pending slots.
        for (LinkedListNode<QueuedDownload>? node = _pendingDownloads.First; node != null;)
        {
            LinkedListNode<QueuedDownload>? next = node.Next;
            if (IsTargetBlocked(node.Value.Item, node.Value.FullTransferDemand))
            {
                _pendingDownloads.Remove(node);
                _interruptedDownloads.AddLast(node);
            }
            node = next;
        }
        List<QueuedDownload> ready = new List<QueuedDownload>();
        DateTimeOffset dispatchNow = _timeProvider.GetUtcNow();
        while (!_stopping && !_paused && !_producerSuspended && _activeDownloads < EffectiveParallelDownloadsLocked && (_pendingDownloads.Count > 0 || _interruptedDownloads.Count > 0))
        {
            DownloadPriority preferred = _preferManualDispatch ? DownloadPriority.Manual : DownloadPriority.BoardDiscovery;
            // One pass per slot keeps the best candidate of each user group; no list of all eligible jobs.
            // Ties keep the first candidate in list order (interrupted before pending), as before.
            LinkedListNode<QueuedDownload>? bestHigh = null, bestNormal = null;
            LinkedListNode<QueuedDownload>? verification = null;
            int filterLimit = FilterWorkerLimitLocked;
            for (int list = 0; list < 2; list++)
            for (LinkedListNode<QueuedDownload>? node = (list == 0 ? _interruptedDownloads : _pendingDownloads).First;
                node != null; node = node.Next)
            {
                QueuedDownload candidate = node.Value;
                if (_activeDownloadsBySource.GetValueOrDefault(candidate.Identity.Thread.Source) >= _parallelDownloadsPerSource) continue;
                if (candidate.Verification == null && IsHostBackedOffLocked(candidate.Item.DownloadUri, dispatchNow)) continue;
                // Filter quota first: it is a field read, the target/cleanup checks are not.
                if (candidate.Item.Filter != null && (_activeFilteredDownloads >= filterLimit || !candidate.Item.Filter.CanStart)) continue;
                if (CleanupWaitLocked(candidate.Item) != null || IsTargetBlocked(candidate.Item, candidate.FullTransferDemand)) continue;
                if (candidate.Verification != null)
                {
                    // The opt-in tray profile keeps receipt renewals for later: no full-file re-read in the tray.
                    // Migrations (first binding of new evidence) continue at the lane's rate and budget.
                    if (_activeDownloads == 0 && _admissionWaiters.Count == 0
                        && (!_deferCompletedMediaVerification || candidate.Verification.Migration))
                        verification ??= node;
                    continue;
                }
                if (GetDispatchPriorityLocked(candidate.Item.Thread) == UserDownloadPriority.High)
                {
                    if (IsBetterDispatchLocked(node, bestHigh, UserDownloadPriority.High, preferred)) bestHigh = node;
                }
                else if (IsBetterDispatchLocked(node, bestNormal, UserDownloadPriority.Normal, preferred)) bestNormal = node;
            }
            UserDownloadPriority? group = PreferredUserGroupLocked(bestHigh != null, bestNormal != null, admission: false);
            LinkedListNode<QueuedDownload>? chosen = (group == UserDownloadPriority.High ? bestHigh : bestNormal) ?? verification;
            if (chosen == null) break;
            QueuedDownload job = chosen.Value;
            // Admission can refuse (e.g. a standalone queue's first execution).
            // Acquire before altering logical reservations or active accounting.
            ProfileProducerEpoch.Use? producerUse = EnterProducerLocked();
            chosen.List!.Remove(chosen);
            if (job.Verification == null)
            {
                _activeDownloadJobs++;
                _userHighDispatchStreak = UserPriorityPolicy.Advance(_userHighDispatchStreak, group!.Value);
                _preferManualDispatch = GetPriorityLocked(job.Item.Thread) != DownloadPriority.Manual;
            }
            if (job.Item.Filter != null) _activeFilteredDownloads++;
            job.ThreadState.LastDispatch = ++_dispatchSequence;
            job.IsActive = true;
            job.EpochToken = _transferEpoch.Token;
            job.ProducerUse = producerUse;
            if (_activeDownloads == 0) _workersDrained = CreateCompletionSource();
            _activeDownloads++;
            string source = job.Identity.Thread.Source;
            _activeDownloadsBySource[source] = _activeDownloadsBySource.GetValueOrDefault(source) + 1;
            ready.Add(job);
        }
        // Publish after dispatch so a replacement worker does not appear as a momentary idle period.
        Volatile.Write(ref _publishedActiveDownloadJobs, _activeDownloadJobs);
        Volatile.Write(ref _publishedActiveDownloads, _activeDownloads);
        PulseCapacityLocked();
        return ready;
    }

    private bool IsBetterDispatchLocked(LinkedListNode<QueuedDownload> node, LinkedListNode<QueuedDownload>? chosen,
        UserDownloadPriority group, DownloadPriority preferred)
    {
        if (chosen == null) return true;
        bool matches = GetPriorityLocked(node.Value.Item.Thread) == preferred;
        bool chosenMatches = GetPriorityLocked(chosen.Value.Item.Thread) == preferred;
        // Preserve the existing acquisition-origin alternation for Normal work.
        // High watches share their boosted group by least-recent dispatch.
        bool explicitHigh = GetUserPriorityLocked(node.Value.Item.Thread) == UserDownloadPriority.High;
        bool chosenExplicitHigh = GetUserPriorityLocked(chosen.Value.Item.Thread) == UserDownloadPriority.High;
        if (SourceLimitBindsLocked && explicitHigh == chosenExplicitHigh && matches == chosenMatches)
        {
            int active = _activeDownloadsBySource.GetValueOrDefault(node.Value.Identity.Thread.Source);
            int chosenActive = _activeDownloadsBySource.GetValueOrDefault(chosen.Value.Identity.Thread.Source);
            if (active != chosenActive) return active < chosenActive;
        }
        return explicitHigh != chosenExplicitHigh ? explicitHigh
            : group == UserDownloadPriority.High
                ? UserPriorityPolicy.Better(node.Value.ThreadState.LastDispatch, matches,
                    chosen.Value.ThreadState.LastDispatch, chosenMatches)
                : matches != chosenMatches ? matches
                    : node.Value.ThreadState.LastDispatch < chosen.Value.ThreadState.LastDispatch;
    }

    private void StartWorkers(List<QueuedDownload> ready)
    {
        foreach (QueuedDownload job in ready)
        {
            _ = Task.Run(() => ProcessDownloadItemAsync(job));
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<ResourceId, byte> _tagReconciledThreads = new();

    /// <summary>
    /// A re-check can give an attachment a new revision key (changed provider metadata). Once its new binding is
    /// committed, the private media tags of the earlier key for the same attachment and bytes carry over.
    /// This never fails or delays the download: a problem is logged and the tags simply stay where they were.
    /// Hands the media tags over to the keys this commit newly bound (from the manifest the commit already held),
    /// and once per thread and session completes any hand-over a stop between an earlier commit and its tag write
    /// may have lost. A failed write is retried by reconciliation on the next completion.
    /// </summary>
    private async Task CarryMediaTagsAsync(DownloadItem item, MediaCommitResult? committed, ProfileAdmissionToken? admission)
    {
        if (admission == null || item.AttachmentReferences.Count == 0) return;
        ResourceId thread = item.AttachmentReferences[0].Resource;
        // P-037: nothing to hand over and the thread was already reconciled this session → no store, no read.
        bool hasHandovers = committed != null && committed.TagHandovers.Count > 0;
        if (!hasHandovers && _tagReconciledThreads.ContainsKey(thread)) return;
        ProfileLease? lease;
        try { lease = ResolveExecutionProfileLease(item); }
        catch (Exception failure)
        {
            _logger.Warning(failure, "Could not open the profile for media assignment carry-over.");
            return;
        }
        if (lease == null) return;
        bool reconcile = _tagReconciledThreads.TryAdd(thread, 0);
        bool completed = await CarryAsync(persons: false).ConfigureAwait(false);
        completed &= await CarryAsync(persons: true).ConfigureAwait(false);
        // A failed hand-over stays restartable: the next completion of this thread reconciles again (the chain
        // reconcile also recovers lost commit-time hand-overs). A process stop reconciles at the next start.
        if (!completed) _tagReconciledThreads.TryRemove(thread, out _);

        async Task<bool> CarryAsync(bool persons)
        {
            try
            {
                bool Apply(IReadOnlyCollection<Tags.MediaTagKeyHandover> changes) => changes.Count > 0 && (persons
                    ? new Tags.MediaPersonStore(lease.ProfileDirectory, lease).CarryAssignments(changes, admission, CancellationToken.None)
                    : Tags.MediaTagKeyCarryOver.Apply(lease, admission, changes, CancellationToken.None, PrivateTagLimits));
                if (hasHandovers && Apply(committed!.TagHandovers)) RaiseMediaTagsCarriedOver();
                if (!reconcile) return true;
                // One validated profile-wide read per document state, shared by every thread (P-037).
                IReadOnlySet<string> keys = Tags.MediaTagKeyCarryOver.TaggedKeysOfThread(lease,
                    persons ? Tags.MediaTagKeyCarryOver.TaggedKeyKind.Persons : Tags.MediaTagKeyCarryOver.TaggedKeyKind.Tags, thread);
                if (keys.Count == 0) return true;
                string directory = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath))!;
                var pending = await Tags.MediaTagKeyCarryOver.FindPendingForThreadAsync(thread, keys,
                    (_, _) => Task.FromResult<IReadOnlyList<string>>([directory]), CancellationToken.None).ConfigureAwait(false);
                if (Apply(pending)) RaiseMediaTagsCarriedOver();
                return true;
            }
            catch (Exception failure)
            {
                _logger.Warning(failure, "Could not carry private media assignments to the new revision of {MediaId}", item.MediaIdentifier);
                return false;
            }
        }
    }

    private async Task ProcessDownloadItemAsync(QueuedDownload job)
    {
        using ProfileProducerEpoch.Use? producerUse = job.ProducerUse;
        ProfileAdmissionToken? producerAdmission = producerUse?.Admission;
        using var measurement = PerformanceDiagnostics.Enabled
            ? PerformanceDiagnostics.Measure("queue.worker", request: job.Item.WorkOperationId,
                watch: job.Item.Thread.ThreadUri.AbsoluteUri, asset: job.Item.AcquisitionRevisionKey ?? job.Item.MediaIdentifier + ":" + job.Item.Variant,
                epoch: job.Item.WorkGeneration ?? 0)
            : PerformanceDiagnostics.Measure("queue.worker");
        bool succeeded = false;
        bool downloadFailed = false;
        MediaCommitResult? committed = null;
        bool interrupted = false;
        bool targetBlocked = false;
        // A recheck charges the bytes its integrity hashes actually read to the lane's read budget, not the size of a
        // download that repaired the file or of whatever sits at the nominal path afterwards.
        long verificationStartedAt = job.Verification == null ? 0 : _timeProvider.GetTimestamp();
        using IntegrityReadMeter.Scope? verificationReads = job.Verification is { } measuredVerification
            ? MeasureCompletedMediaReads(measuredVerification.Migration)
            : null;
        // An external owner has no journal: every job end that is neither a commit nor a reported
        // failure must reach it as a cancellation, or its completion would never terminate.
        bool externalReported = false;
        ProfileLease? expectedLease = null;
        DownloadWorker? worker = null;
        MediaDownloadPartial? initialPartial = null;
        using AsyncCancellationLink cancellation = new(job.ThreadState.Token, job.EpochToken);
        try
        {
            job.EpochToken.ThrowIfCancellationRequested();
            cancellation.Token.ThrowIfCancellationRequested();
            // Freeze the consumer identity alongside the already-owned job Use,
            // before durable eligibility can itself finalize expired work.
            if ((job.Item.QueueProfileFailure ??
                GetQueueProfileError(job.Item, producerAdmission, out expectedLease, requireToken: true)) is { } failure)
            {
                externalReported = true;
                downloadFailed = true;
                InvalidOperationException error = new(failure);
                ReportDownloadFailure(job.Item, error);
                _logger.Error(error, "Error downloading {DownloadUri}", job.Item.DownloadUri);
                return;
            }
            if (expectedLease != null)
                job.Item.WithProfileWriteAdmission(producerAdmission!, expectedLease)
                    .RequireProfileWriteAdmission(expectedLease);
            (MediaWork Work, string Root)? returned;
            using (await EnterDurableAsync(job.Item, producerAdmission, continuation: true, cancellationToken: cancellation.Token).ConfigureAwait(false))
            {
                if (!TryBeginDurableJobLocked(job.Item, producerAdmission, job.Verification?.Work, out returned)) return;
            }
            if (returned is { } returnedTarget)
            {
                var thread = job.Item.Thread as BaseThread;
                var root = job.Item.ConfirmedChanRoot ?? thread?.ConfirmedChanRoot;
                string path = thread?.MediaOutputRoot ?? returnedTarget.Root;
                var measured = await MeasureStorageTargetAsync(returnedTarget.Work, root, path, cancellation.Token).ConfigureAwait(false);
                using var transition = await EnterDurableAsync(job.Item, producerAdmission, continuation: true,
                    cancellationToken: cancellation.Token).ConfigureAwait(false);
                if (!CanRunDurableLocked(job.Item, producerAdmission, returnedTarget.Work)) return;
                if (measured.Next != returnedTarget.Work && CanPublishStorageCheck(measured.Next, path, root)
                    && PublishObservedTarget(job.Item, returnedTarget.Work, measured.Next, job.Identity, producerAdmission)) return;
            }
            // The source may retire or become unavailable after the renewal was scheduled. A migration job binds new
            // evidence once and also runs for a watch that no longer polls.
            if (job.Verification is { Migration: false } && !CanRenewCompletedMedia(job.Item.Thread)) return;
            if (job.Verification?.Work is { LegacyTarget: not null } legacyCompletion)
            {
                RecheckBoundLegacyTarget(job.Item, legacyCompletion, producerAdmission, cancellation.Token);
                return;
            }
            string target = TargetPath(job.Item);
            initialPartial = ValidateDownloadPartial(job.Item, expectedLease) == null
                ? null : TakeDownloadPartial(job.Identity);
            worker = new DownloadWorker(job.Item, _bandwidthLimiter, _mediaStore, _bodyIdleTimeout, _timeProvider,
                _logger, notifyThread: _workStore == null && job.Item.Thread is not IExternalMediaWorkOwner)
            {
                BytesReceived = bytes => Interlocked.Add(ref _receivedMediaBytes, bytes),
                EnableResume = JournalFor(job.Item) != null,
                PartialDownload = initialPartial,
                FullTransferDemand = job.FullTransferDemand,
                // Falling back to a full transfer re-reads the target itself, never an older overlapping probe.
                CheckFullTransferSpace = (size, token) => _targets.CheckAsync(target, size, token,
                    volume: job.Item.ExpectedTargetVolume, profile: expectedLease, freshMeasurement: true),
                LocalOriginalWorkStore = JournalFor(job.Item) as WorkStateStore,
                AcquirePublicationFence = token => AcquirePublicationAsync(job.Item, token, producerAdmission)
            };
            // Directly before the transfer: a remount or volume change after admission must not inherit its permit.
            targetBlocked = !(await _targets.ProbeTargetAsync(target, job.FullTransferDemand ?? initialPartial?.Remaining ?? job.Item.ExpectedSize,
                cancellation.Token, volume: job.Item.ExpectedTargetVolume, profile: expectedLease,
                allowSmallerReserveProbe: initialPartial != null, freshMeasurement: true).ConfigureAwait(false)).Ready;
            if (targetBlocked) return;
            if (initialPartial is { PrefixSha256: null } legacy)
            {
                // Older profiles have exact file evidence but no digest for the confirmed
                // prefix. Upgrade that receipt before an append can invalidate its stamp.
                using var input = RegularProfileFile.OpenRead(legacy.Path);
                if (RegularProfileFile.TryGetIdentity(input) != legacy.Identity) throw new StaleMediaWorkException();
                long start = input.Position;
                string sha;
                try
                {
                    sha = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(input,
                        cancellation.Token).ConfigureAwait(false));
                }
                finally
                {
                    long read = input.Position - start;
                    if (read > 0) Interlocked.Add(ref TransferMeter.For(job.Item.ImageBoard.Name).DiskRead, read);
                }
                if (RegularProfileFile.TryGetIdentity(input) != legacy.Identity) throw new StaleMediaWorkException();
                var upgraded = legacy with { PrefixSha256 = sha };
                using var transition = await EnterDurableAsync(job.Item, producerAdmission, continuation: true, cancellationToken: cancellation.Token).ConfigureAwait(false);
                var access = WorkStateAccess.For(JournalFor(job.Item)!);
                var saved = access.FindMedia(new(ResourceUrl(job.Item), legacy.Item.WorkGeneration!.Value,
                    job.Item.MediaIdentifier, job.Item.Variant, job.Item.DestinationPath));
                if (saved == null || saved.ResumeReceipt != legacy.ToReceipt()
                    || !access.TryCommitMedia(saved with { ResumeReceipt = upgraded.ToReceipt() }, saved, producerAdmission))
                    throw new StaleMediaWorkException();
                worker.PartialDownload = initialPartial = upgraded;
            }
            // Use only an actual consumer/runtime lease, never a token-self check
            // or a lookup of whichever producer epoch happens to be installed now.
            DateTimeOffset transferStarted = _timeProvider.GetUtcNow();
            await worker.ExecuteAdmittedAsync(expectedLease, producerAdmission, cancellation.Token).ConfigureAwait(false);
            if (worker.TargetBlocked)
            {
                targetBlocked = true;
                job.FullTransferDemand = worker.FullTransferDemand;
                return;
            }
            committed = worker.CompletedResult ?? throw new InvalidDataException("Media worker returned without a committed asset receipt.");
            committed.RequirePublishedFile();
            if (worker.DownloadedFromNetwork)
                RecordHostTransferSuccess(worker.TransferHost ?? job.Item.DownloadUri.IdnHost, transferStarted);
            succeeded = true;
        }
        catch (LegacyTrashMediaUnavailableException)
        {
            // A park after admission ends this job without spending a retry or changing the saved acquisition.
        }
        catch (StaleMediaWorkException)
        {
            if (PerformanceDiagnostics.Enabled)
                PerformanceDiagnostics.Record("queue.worker.result", "superseded", request: job.Item.WorkOperationId,
                    watch: job.Item.Thread.ThreadUri.AbsoluteUri, asset: job.Item.AcquisitionRevisionKey ?? job.Item.MediaIdentifier,
                    epoch: job.Item.WorkGeneration ?? 0);
            else if (PerformanceDiagnostics.HasPhaseObserver)
                PerformanceDiagnostics.Record("queue.worker.result");
            // A newer revision owns the slot. The old acquisition has no result authority.
        }
        catch (OperationCanceledException) when (job.ThreadState.Token.IsCancellationRequested || job.EpochToken.IsCancellationRequested)
        {
            interrupted = job.EpochToken.IsCancellationRequested;
            _logger.Debug("Download for {DownloadUri} was cancelled.", job.Item.DownloadUri);
            // An external owner is notified in finally, once it is known whether the job was re-queued.
        }
        catch (MediaFilterOmissionException omission)
        {
            externalReported = true;
            if (!omission.IsNoMatch) downloadFailed = true;
            try
            {
                if (await RecordFilterOmissionAsync(job.Item, omission, producerAdmission).ConfigureAwait(false))
                {
                    if (job.Item.Thread is Boards.Base.BaseThread thread)
                        thread.PublishMediaFilterOmission(job.Item.MediaIdentifier, job.Item.DestinationPath, omission.IsNoMatch, omission.ReasonCode, job.Item.Variant);
                    else if (!omission.IsNoMatch)
                        job.Item.Thread.ReportMediaFailure(job.Item.MediaIdentifier, omission, job.Item.DestinationPath);
                }
            }
            catch (Exception persistenceFailure) { Quarantine(job.Item, persistenceFailure); }
        }
        catch (Exception exception) when (DownloadTargetGate.IsTargetFailure(exception))
        {
            // Storage waits are not network attempts. Keep DueAt, 404 count and source-end deadline intact.
            targetBlocked = true;
            job.FullTransferDemand = worker?.FullTransferDemand ?? job.FullTransferDemand;
            _targets.Block(TargetPath(job.Item), exception, job.Item.ExpectedTargetVolume,
                job.FullTransferDemand ?? worker?.PartialDownload?.Remaining ?? job.Item.ExpectedSize, expectedLease);
        }
        catch (Exception exception)
        {
            // A challenged 429 is terminal for this job, but a positive Retry-After
            // still protects the host, even if the job no longer has a durable row.
            if (exception is MeowChan.Http.BrowserChallengeException { ObservedStatus: HttpStatusCode.TooManyRequests }
                && worker?.RetryAfterDelay is TimeSpan challengeDelay && challengeDelay > TimeSpan.Zero)
                RecordHostRateLimit(worker?.TransferHost ?? job.Item.DownloadUri.IdnHost, _timeProvider.GetUtcNow(), challengeDelay);
            bool standalone = JournalFor(job.Item) == null;
            _logger.Debug(exception, "Media download attempt failed for {MediaId} from {Host}",
                job.Item.MediaIdentifier, worker?.TransferHost ?? job.Item.DownloadUri.IdnHost);
            MediaWork? result = null;
            try { result = await RecordDurableResultAsync(job.Item, exception, admission: producerAdmission, worker: worker).ConfigureAwait(false); }
            catch (Exception persistenceFailure)
            {
                Quarantine(job.Item, persistenceFailure);
            }
            if (standalone && (exception as HttpRequestException)?.StatusCode == HttpStatusCode.TooManyRequests)
                RecordHostRateLimit(worker?.TransferHost ?? job.Item.DownloadUri.IdnHost, _timeProvider.GetUtcNow(), worker?.RetryAfterDelay);
            bool archivedPermanentMissing = result is { Status: MediaWorkStatus.Expired }
                && (result.FailureReason == MediaWorkFailureReason.ArchivedOriginalMissing
                    || (result.FailureReason == null && ArchivePreviewMedia.IsPreviewVariant(job.Item.Variant)
                        && IsMissingMediaStatus(result.HttpStatus)));
            externalReported |= standalone || result != null;
            if (archivedPermanentMissing)
            {
                if (result?.FailureReason == MediaWorkFailureReason.ArchivedOriginalMissing)
                    await TryEnqueueArchivePreviewFallbackAsync(job, producerAdmission).ConfigureAwait(false);
            }
            else if (externalReported)
            {
                downloadFailed = true;
                ReportDownloadFailure(job.Item, exception);
            }
            if (standalone)
                _logger.Warning("Media download failed for {MediaId} from {Host} ({FailureType}, HTTP {HttpStatus})",
                    job.Item.MediaIdentifier, worker?.TransferHost ?? job.Item.DownloadUri.IdnHost,
                    exception.GetType().Name, (int?)(exception as HttpRequestException)?.StatusCode);
        }
        finally
        {
            if (worker?.PartialDownload is { } partial && !(ReferenceEquals(initialPartial, partial)
                && KeepInterruptedPartial(job, partial, interrupted || targetBlocked)))
                _mediaStore.DiscardDownloadPartial(partial);
            if (succeeded && job.Item.Thread is IExternalMediaWorkOwner external)
            {
                // The external owner holds its own durable admission; it never becomes a journal row.
                try { external.OnMediaCommitted(job.Item, committed!, producerAdmission); }
                catch (Exception ownerFailure)
                {
                    _logger.Error(ownerFailure, "External media owner could not record committed {MediaId}", job.Item.MediaIdentifier);
                }
            }
            else if (succeeded)
            {
                try
                {
                    if (await RecordDurableResultAsync(job.Item, null, committed, admission: producerAdmission).ConfigureAwait(false) is { } recorded)
                    {
                        if (job.Item.Thread is Boards.Base.BaseThread thread)
                            thread.MarkMediaAsDownloaded(job.Item.MediaIdentifier, job.Item.DestinationPath, job.Item.Variant);
                        else job.Item.Thread.MarkMediaAsDownloaded(job.Item.MediaIdentifier, job.Item.DestinationPath);
                        LatestStorageConfirmation?.RecordSaved(recorded, worker!.DownloadedFromNetwork);
                        RememberSessionVerifiedOriginal(job.Identity, job.Item, recorded, committed!);
                    }
                }
                catch (Exception persistenceFailure)
                {
                    Quarantine(job.Item, persistenceFailure);
                }
                await CarryMediaTagsAsync(job.Item, committed, producerAdmission).ConfigureAwait(false);
            }
            if (job.Verification == null && PerformanceWorkCounters.IsSharedActive)
                PerformanceWorkCounters.Shared.AddDownload(succeeded, downloadFailed,
                    reused: committed?.Reused == true, bytes: committed is { Reused: false } ? committed.Length : 0);
            Cleanup cleanup = new Cleanup();
            List<QueuedDownload> ready;
            // Read the durable 404 deadline before taking the state lock; it is only applied if still needed.
            MediaWork? preservedDeadline = targetBlocked && job.Verification == null
                ? await LoadBlockedDeadlineAsync(job.Item, producerAdmission).ConfigureAwait(false) : null;
            ExternalMediaCancellation? externalEnd = null;
            long verificationBytes = verificationReads?.Bytes ?? 0;
            lock (_stateLock)
            {
                _activeDownloads--;
                if (job.Verification == null) _activeDownloadJobs--;
                string source = job.Identity.Thread.Source;
                int remainingForSource = _activeDownloadsBySource[source] - 1;
                if (remainingForSource == 0) _activeDownloadsBySource.Remove(source);
                else _activeDownloadsBySource[source] = remainingForSource;
                if (job.Verification is { } verification)
                {
                    RecordCompletedMediaVerificationLocked(verificationBytes, verificationStartedAt);
                    if (PerformanceWorkCounters.IsSharedActive) PerformanceWorkCounters.Shared.AddRecheck(verificationBytes);
                    if ((interrupted || targetBlocked) && !_stopping && job.Replacement == null
                        && !_cancelledThreads.TryGetValue(job.Item.Thread, out _))
                        _scheduled.TryAdd(job.Identity, verification);
                    SignalScheduleLocked();
                }
                if (job.Item.Filter != null) _activeFilteredDownloads--;
                if (_activeDownloads == 0) _workersDrained.TrySetResult();
                if (job.Verification == null && (interrupted || targetBlocked) && !_stopping && !job.ThreadState.Token.IsCancellationRequested
                    && !_cancelledThreads.TryGetValue(job.Item.Thread, out _))
                {
                    job.IsActive = false;
                    if (job.Replacement != null && job.Item.QueueProfileFailure == null)
                    {
                        ReviseBlockedDemandLocked(job.Item, job.Replacement);
                        DetachFilter(job);
                        job.Item = job.Replacement;
                        job.FullTransferDemand = null;
                        AttachFilter(job);
                        job.Replacement = null;
                        _reservedSuccessors--;
                    }
                    _interruptedDownloads.AddLast(job);
                    if (preservedDeadline != null) ScheduleBlockedWorkLocked(job.Item, preservedDeadline);
                    ready = ReserveWorkersLocked();
                }
                else
                {
                    if (job.Verification == null) Interlocked.Increment(ref _finishedDownloadJobs);
                    _jobs.Remove(job.Identity);
                    DetachFilter(job);
                    job.ThreadState.OutstandingJobs--;
                    if (job.Replacement != null) _reservedSuccessors--;
                    // The job is gone without a commit or reported failure (cancel, stop, a pause or target
                    // wait overtaken by a stop). Only an explicit owner cancel is terminal for its request.
                    if (!succeeded && !externalReported && job.Item.Thread is IExternalMediaWorkOwner)
                        externalEnd = _cancelledThreads.TryGetValue(job.Item.Thread, out _)
                            ? ExternalMediaCancellation.Cancelled
                            : ExternalMediaCancellation.Stopped;
                    if (job.Replacement is DownloadItem replacement && !_stopping && !job.ThreadState.Token.IsCancellationRequested
                        && !_cancelledThreads.TryGetValue(replacement.Thread, out _))
                    {
                        ReviseBlockedDemandLocked(job.Item, replacement);
                        QueuedDownload successor = new QueuedDownload(job.Identity, replacement.DownloadUri.ToString(), replacement, job.ThreadState);
                        _jobs.Add(job.Identity, successor);
                        AttachFilter(successor);
                        _pendingDownloads.AddLast(successor);
                        job.ThreadState.OutstandingJobs++;
                    }
                    RetireThreadIfIdleLocked(job.ThreadState, cleanup);
                    SignalIdleIfNeededLocked(cleanup);
                    ready = ReserveWorkersLocked();
                }
            }

            // Notify before thread retirement completes, so a finished cancel or stop implies a notified owner.
            if (externalEnd is ExternalMediaCancellation reason)
                NotifyExternalCancelled(job.Item, reason, producerAdmission);
            else if ((succeeded || externalReported) && job.Item.Thread is IExternalMediaWorkOwner released)
            {
                try { released.OnMediaReleased(job.Item); }
                catch (Exception ownerFailure)
                {
                    _logger.Error(ownerFailure, "External media owner could not release {MediaId}", job.Item.MediaIdentifier);
                }
            }
            RunCleanup(cleanup);
            StartWorkers(ready);
            _changes.Signal();
        }
    }

    private void ReportDownloadFailure(DownloadItem item, Exception failure)
    {
        try
        {
            if (item.Thread is BaseThread thread)
                thread.ReportMediaFailure(item.MediaIdentifier, failure, item.DestinationPath, item.Variant);
            else item.Thread.ReportMediaFailure(item.MediaIdentifier, failure, item.DestinationPath);
        }
        catch (Exception notificationException)
        {
            _logger.Error(notificationException, "Could not report media failure for {MediaId}", item.MediaIdentifier);
        }
    }

    private MediaDownloadPartial? TakeDownloadPartial(JobIdentity key)
    {
        lock (_stateLock) return _downloadPartials.Remove(key, out MediaDownloadPartial? partial) ? partial : null;
    }

    private MediaDownloadPartial? FindDownloadPartial(DownloadItem item)
    {
        lock (_stateLock)
        {
            if (_downloadPartials.Count == 0) return null;
            MediaDownloadPartial? partial = _downloadPartials.GetValueOrDefault(Prepare(item).Job);
            return partial != null && ReferenceEquals(partial.Item.Thread, item.Thread)
                && partial.Item.WorkGeneration == item.WorkGeneration && partial.Item.ExpectedTargetVolume == item.ExpectedTargetVolume
                && SameRetrieval(partial.Item, item) ? partial : null;
        }
    }

    private MediaDownloadPartial? ValidateDownloadPartial(DownloadItem item, ProfileLease? profile)
    {
        MediaDownloadPartial? partial = FindDownloadPartial(item);
        if (partial == null || item.Filter == null && item.ExpectedMimeType == null
            && _mediaStore.CanResumeDownload(item, partial, profile)) return partial;
        if (_targets.ReadVolume(TargetPath(item)) == item.ExpectedTargetVolume)
        {
            JobIdentity key = Prepare(item).Job;
            lock (_stateLock)
            {
                if (!ReferenceEquals(_downloadPartials.GetValueOrDefault(key), partial)) return null;
                _downloadPartials.Remove(key);
            }
            _mediaStore.DiscardDownloadPartial(partial);
        }
        return null;
    }

    private bool KeepInterruptedPartial(QueuedDownload job, MediaDownloadPartial partial, bool parked)
    {
        lock (_stateLock)
        {
            if (_stopping) return true;
            if (!parked || job.Replacement != null || !_workOwners.TryGetValue(job.Item.Thread, out WorkResource? owner)
                || !ItemOwnerCurrentLocked(job.Item, owner)) return false;
            _downloadPartials[job.Identity] = partial;
            return true;
        }
    }

    private static string FormatTransferBytes(long? length)
        => length switch
        {
            null => "unknown",
            >= 1024 * 1024 => FormattableString.Invariant($"{length.Value / (1024d * 1024d):0.##} MiB ({length.Value} bytes)"),
            _ => FormattableString.Invariant($"{length.Value / 1024d:0.##} KiB ({length.Value} bytes)")
        };

    private void NotifyExternalCancelled(DownloadItem item, ExternalMediaCancellation reason, ProfileAdmissionToken? admission = null)
    {
        if (item.Thread is not IExternalMediaWorkOwner external) return;
        try { external.OnMediaCancelled(item, reason, admission); }
        catch (Exception ownerFailure)
        {
            _logger.Error(ownerFailure, "External media owner could not record cancelled {MediaId}", item.MediaIdentifier);
        }
    }

    private async ValueTask<MediaWork?> LoadBlockedDeadlineAsync(DownloadItem item, ProfileAdmissionToken? admission = null)
    {
        IWorkStateStore? store = JournalFor(item);
        WorkResource owner;
        lock (_stateLock)
        {
            if (store == null || !_workOwners.TryGetValue(item.Thread, out WorkResource? found) || !ItemOwnerCurrentLocked(item, found)) return null;
            owner = found;
        }
        try
        {
            using (await EnterDurableAsync(item, admission, continuation: true).ConfigureAwait(false))
            {
                MediaWork? work = FindMedia(store, owner, item);
                return work != null && HasPendingMissingResponse(work) && SameRetrieval(work, item) ? work : null;
            }
        }
        catch (Exception failure) { Quarantine(item, failure); return null; }
    }

    private void ScheduleBlockedWorkLocked(DownloadItem item, MediaWork work)
    {
        if (!SameRetrieval(work, item) || !_workOwners.TryGetValue(item.Thread, out WorkResource? owner)
            || !ItemOwnerCurrentLocked(item, owner) || CleanupWaitLocked(item) != null) return;
        _scheduled[Prepare(item).Job] = new ScheduledWork(item, work);
        SignalScheduleLocked();
    }

    private async ValueTask<bool> RecordFilterOmissionAsync(DownloadItem item, MediaFilterOmissionException omission, ProfileAdmissionToken? admission = null)
    {
        using (await EnterDurableAsync(item, admission, continuation: true).ConfigureAwait(false))
        {
            IWorkStateStore? store = JournalFor(item);
            if (store == null) return true;
            WorkResource? owner;
            lock (_stateLock)
            {
                if (!_workOwners.TryGetValue(item.Thread, out owner) || !ItemOwnerCurrentLocked(item, owner)) return false;
            }
            MediaWork? previous = FindMedia(store, owner, item);
            if (previous == null || !SameRetrieval(previous, item)) return false;
            if (!WorkStateAccess.For(store).TryCommitMedia(previous with
            {
                Status = omission.IsNoMatch ? MediaWorkStatus.Excluded : MediaWorkStatus.NeedsIntervention,
                VerificationReceipt = null,
                Failure = omission.ReasonCode, FailureReason = null, ResumeReceipt = null, DueAt = null, ManualAttempt = false
            }, previous, admission)) return false;
            lock (_stateLock) if (!ItemOwnerCurrentLocked(item, owner)) return false;
        }
        _changes.Signal();
        return true;
    }

    private void Quarantine(DownloadItem item, Exception failure, ScheduledWork? scheduled = null)
    {
        MediaDownloadPartial? partial;
        lock (_stateLock)
        {
            if (JournalFor(item) != null && (!_workOwners.TryGetValue(item.Thread, out WorkResource? owner) || !ItemOwnerCurrentLocked(item, owner))) return;
            JobIdentity key = Prepare(item).Job;
            if (scheduled != null && !ReferenceEquals(_scheduled.GetValueOrDefault(key), scheduled)) return;
            if (_jobs.TryGetValue(key, out QueuedDownload? job) && job.Replacement != null && !SameRetrieval(job.Replacement, item)) return;
            _quarantined.Add(key); _scheduled.Remove(key);
            _downloadPartials.Remove(key, out partial);
        }
        if (partial != null) _mediaStore.DiscardDownloadPartial(partial);
        string warning = PersistenceWarning(item.MediaIdentifier, failure);
        _logger.Error(failure, "{Warning}", warning);
        RaisePersistenceFailed(warning);
        _changes.Signal();
    }

    internal static string PersistenceWarning(string mediaIdentifier, Exception failure)
    {
        if (failure is SqliteException { SqliteErrorCode: 10 } sqlite)
            return $"Media work for {mediaIdentifier} could not be committed because the work journal reported SQLite I/O error 10/{sqlite.SqliteExtendedErrorCode}. Automatic retries are suspended to protect retry state. Check free space, profile folder write access, and whether its filesystem is available and writable.";
        return $"Media work for {mediaIdentifier} could not be committed: {failure.Message}. Automatic retries are suspended.";
    }

    // A throwing subscriber must not abort the worker, schedule or quarantine path that reports the failure.
    private void RaiseMediaTagsCarriedOver()
    {
        try { MediaTagsCarriedOver?.Invoke(); }
        catch (Exception observer) { _logger.Error(observer, "Download queue media tag observer failed"); }
    }

    private void RaisePersistenceFailed(string warning)
    {
        try { PersistenceFailed?.Invoke(warning); }
        catch (Exception observer) { _logger.Error(observer, "Download queue failure observer failed"); }
    }

    // Both the guard and existing-file check run inside the worker's first URL fence.
    internal bool TryBeginDurableJobLocked(DownloadItem item, ProfileAdmissionToken? admission, MediaWork? expected,
        out (MediaWork Work, string Root)? returned)
    {
        returned = null;
        if (!CanRunDurableLocked(item, admission, expected, out MediaWork? checkedRow)) return false;
        if (expected != null || checkedRow == null || !File.Exists(item.DestinationPath)) return true;

        WorkResource? owner;
        lock (_stateLock) _workOwners.TryGetValue(item.Thread, out owner);
        if (owner == null) return true;
        // An owner can be rebound independently of this check. Use the existing lookup if its key differs.
        MediaWork? row = checkedRow.ResourceUrl == owner.Url && checkedRow.Generation == owner.Generation
            ? checkedRow : FindMedia(JournalFor(item)!, owner, item);
        if (row is { NeedsStorageCheck: true } && (row.IsStorageConfirmationCandidate || row.Attempts > 0))
            returned = (row, owner.OutputRoot);
        return true;
    }

    private bool CanRunDurableLocked(DownloadItem item, ProfileAdmissionToken? admission = null, MediaWork? expected = null)
        => CanRunDurableLocked(item, admission, expected, out _);

    private bool CanRunDurableLocked(DownloadItem item, ProfileAdmissionToken? admission, MediaWork? expected, out MediaWork? checkedRow)
    {
        checkedRow = null;
        if (_mediaStore.ReservedDownloadPath(ResolveExecutionProfileLease(item)?.ProfileDirectory, item) != null)
            return false;
        IWorkStateStore? store = JournalFor(item);
        if (store == null) return true;
        WorkResource owner;
        lock (_stateLock)
        {
            if (_quarantined.Contains(Prepare(item).Job)) return false;
            if (!_workOwners.TryGetValue(item.Thread, out WorkResource? found) || !ItemOwnerCurrentLocked(item, found)) return false;
            owner = found;
        }
        WorkResourceSummary? current = WorkStateAccess.For(store).FindOwnerSummary(owner.Url);
        if (current == null || current.Value.Generation != owner.Generation || current.Value.Intent == WorkIntent.Suppressed) return false;
        MediaWork? media = FindMedia(store, owner, item);
        if (media == null || string.IsNullOrWhiteSpace(media.TargetVolume)
            || !SameRetrieval(media, item) && !(expected != null && AwaitsEvidenceUpgrade(media, item))) return false;
        if (expected != null && !WorkStateComparison.Equal(media, expected)) return false;
        if (expected == null && media is { Status: MediaWorkStatus.Succeeded, LegacyTarget: { } legacy }
            && (legacy.File is not { } measured || RegularProfileFile.TryGetIdentity(item.DestinationPath) == measured))
            return false;
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DownloadRetryPolicy retryPolicy = Volatile.Read(ref _downloadRetryPolicy);
        if (PendingMissingExpiration(media, current.Value.EndObservedAt, now, retryPolicy) is { } expired)
        {
            if (WorkStateAccess.For(store).TryCommitMedia(expired, media, admission))
            {
                LogMediaFailureTransition(item, expired, retryPolicy, worker: null);
                _changes.Signal();
            }
            return false;
        }
        lock (_stateLock) if (!ItemOwnerCurrentLocked(item, owner)) return false;
        if (media.Status is MediaWorkStatus.NeedsIntervention or MediaWorkStatus.Expired or MediaWorkStatus.Excluded
            || media.DueAt > now) return false;
        checkedRow = media;
        return true;
    }

    private DownloadRetryPolicy _downloadRetryPolicy = DownloadRetryPolicy.Default;

    // Keep saved due times. A reduced missing-media budget may make a scheduled row terminal.
    internal void SetDownloadRetryPolicy(DownloadRetryPolicy policy)
    {
        DownloadRetryPolicy previous = Interlocked.Exchange(ref _downloadRetryPolicy, policy);
        if (previous.NotFoundRetries == policy.NotFoundRetries) return;
        lock (_stateLock) if (_scheduled.Count > 0) SignalScheduleLocked();
    }

    private static bool IsMissingMediaStatus(int? status) => status is 404 or 410;

    private static bool HasPendingMissingResponse(MediaWork work) =>
        work.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting
        && !work.ManualAttempt && IsMissingMediaStatus(work.HttpStatus);

    private static bool MissingRetryBudgetReached(MediaWork work, DownloadRetryPolicy policy) =>
        work.ConsecutiveNotFound > policy.NotFoundRetries && HasPendingMissingResponse(work);

    private static MediaWork? PendingMissingExpiration(MediaWork work, DateTimeOffset? end, DateTimeOffset now,
        DownloadRetryPolicy policy)
    {
        if (!HasPendingMissingResponse(work)) return null;
        if (work.ConsecutiveNotFound > policy.NotFoundRetries)
            return work with { Status = MediaWorkStatus.Expired, DueAt = null, Failure = null,
                FailureReason = MediaWorkFailureReason.SourceRemoved, ResumeReceipt = null };
        return end is { } observed && now >= observed.AddHours(12)
            ? work with { Status = MediaWorkStatus.Expired, DueAt = null } : null;
    }

    private MediaWork? RecordDurableResult(DownloadItem item, Exception? failure, MediaCommitResult? committed = null,
        ProfileAdmissionToken? admission = null, DownloadWorker? worker = null)
    {
        using (EnterDurable(item, admission, continuation: true)) return RecordDurableResultLocked(item, failure, committed, admission, worker);
    }

    private async ValueTask<MediaWork?> RecordDurableResultAsync(DownloadItem item, Exception? failure, MediaCommitResult? committed = null,
        ProfileAdmissionToken? admission = null, DownloadWorker? worker = null)
    {
        using (await EnterDurableAsync(item, admission, continuation: true).ConfigureAwait(false))
            return RecordDurableResultLocked(item, failure, committed, admission, worker);
    }

    private MediaWork? RecordDurableResultLocked(DownloadItem item, Exception? failure, MediaCommitResult? committed,
        ProfileAdmissionToken? admission, DownloadWorker? worker)
    {
        IWorkStateStore? store = JournalFor(item);
        if (store == null) return null;
        WorkResource owner;
        lock (_stateLock)
        {
            if (!_workOwners.TryGetValue(item.Thread, out WorkResource? found) || !ItemOwnerCurrentLocked(item, found)) return null;
            owner = found;
        }
        if (WorkStateAccess.For(store).FindOwnerSummary(owner.Url) is not { } resource
            || resource.Generation != owner.Generation || resource.Intent == WorkIntent.Suppressed) return null;
        MediaWork? previous = FindMedia(store, owner, item);
        if (previous == null) return null;
        // A migration job of a completed pre-revision row writes the new evidence only together with its result: on
        // success after the worker bound the references in the manifest and verified the original, on failure as a
        // retry without the old asset, like an upgrade through the repair path.
        MediaWork basis = previous;
        if (!SameRetrieval(previous, item))
        {
            if (!AwaitsEvidenceUpgrade(previous, item)) return null;
            basis = previous with
            {
                DownloadUrl = item.DownloadUri.AbsoluteUri, OriginalFileName = item.OriginalFileName, LegacyPath = item.LegacyPath,
                AcquisitionRevisionKey = item.AcquisitionRevisionKey, AttachmentReferences = item.AttachmentReferences,
                CommittedAssetId = failure == null ? previous.CommittedAssetId : null,
                ResumeReceipt = null, VerificationReceipt = null
            };
        }
        DateTimeOffset now = _timeProvider.GetUtcNow();
        var requestFailure = failure as HttpRequestException;
        int? status = (int?)requestFailure?.StatusCode;
        bool missingMedia = IsMissingMediaStatus(status) && requestFailure?.HttpRequestError != HttpRequestError.ProxyTunnelError;
        int missing = missingMedia ? previous.ConsecutiveNotFound + 1 : 0;
        MediaDownloadPartial? reusable = null;
        DownloadRetryPolicy retryPolicy = Volatile.Read(ref _downloadRetryPolicy);
        MediaWork next;
        if (failure == null)
        {
            if (committed?.AssetId == null || committed.AcquisitionRevisionKey != item.AcquisitionRevisionKey
                || !SameReferences(committed.AttachmentRevisionKeys, item.AttachmentReferences))
                throw new InvalidDataException("Media completion lacks the exact committed revision receipt.");
            committed.RequirePublishedFile();
            next = basis with { Status = MediaWorkStatus.Succeeded, Attempts = 0, ConsecutiveNotFound = 0,
                DueAt = null, Failure = null, HttpStatus = null, ManualAttempt = false,
                FailureReason = null, ResumeReceipt = null, LegacyTarget = null, CommittedAssetId = committed.AssetId,
                LocalOriginal = committed.LocalOriginal ?? RetainedLocalOriginal(previous, committed) };
            if (!WorkStateComparison.Equal(next, previous)) next = next with { LastAttemptAt = now };
            next = next with { VerificationReceipt = committed.Verification is { } stamp && previous.TargetVolume is { } volume
                ? new(stamp, volume, now) : null };
        }
        else
        {
            bool archivedMissing = missingMedia && resource.Source == ThreadSourceStateValue.Archived;
            if (missingMedia)
            {
                bool removed = previous.ManualAttempt || missing > retryPolicy.NotFoundRetries;
                bool deadlinePassed = resource.EndObservedAt is { } end && now >= end.AddHours(12);
                bool expired = archivedMissing || removed || deadlinePassed;
                MediaWorkFailureReason? reason = archivedMissing
                    ? (item.Variant == "original" && !item.PreviewOnly ? MediaWorkFailureReason.ArchivedOriginalMissing : null)
                    : removed ? MediaWorkFailureReason.SourceRemoved : null;
                next = basis with
                {
                    Status = expired ? MediaWorkStatus.Expired : MediaWorkStatus.Waiting,
                    Attempts = previous.Attempts + 1,
                    ConsecutiveNotFound = missing,
                    LastAttemptAt = now,
                    DueAt = expired ? null : now.AddMinutes(15 * (1 << Math.Min(4, missing - 1))),
                    Failure = archivedMissing || removed ? null : failure.Message,
                    FailureReason = reason,
                    ResumeReceipt = null,
                    HttpStatus = status,
                    ManualAttempt = false,
                    VerificationReceipt = null
                };
            }
            else
            {
                var challenge = failure as MeowChan.Http.BrowserChallengeException;
                bool transient = challenge == null && (status is 429 or >= 500 and <= 599
                    || failure is HttpRequestException { StatusCode: null } or HttpIOException or TimeoutException);
                if (transient && worker?.PartialDownload is { } partial
                    && _mediaStore.CanResumeDownload(item, partial, ResolveExecutionProfileLease(item))) reusable = partial;
                bool progressed = reusable != null && reusable.Offset > worker!.InitialPartialOffset;
                int attempt = progressed ? previous.Attempts : previous.Attempts + 1;
                bool intervention = !transient || !progressed && (attempt >= retryPolicy.Attempts || previous.ManualAttempt);
                TimeSpan wait = retryPolicy.DelayAfter(attempt);
                if (status == 429)
                {
                    string host = worker?.TransferHost ?? item.DownloadUri.IdnHost;
                    DateTimeOffset hostBackoffUntil;
                    lock (_stateLock) hostBackoffUntil = NextHostRateLimitLocked(host, now, worker?.RetryAfterDelay).BackoffUntil;
                    if (hostBackoffUntil - now > wait) wait = hostBackoffUntil - now;
                }
                if (intervention) reusable = null;
                MediaWorkFailureReason? reason = challenge != null ? MediaWorkFailureReason.BrowserChallenge
                    : failure is HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded }
                    or HttpRequestException { HttpRequestError: HttpRequestError.ResponseEnded } ? MediaWorkFailureReason.ResponseEnded
                    : FailureInfo.FromException(failure, media: true).Kind == FailureKind.Storage ? MediaWorkFailureReason.Storage : null;
                next = basis with { Status = intervention ? MediaWorkStatus.NeedsIntervention : MediaWorkStatus.Waiting,
                    Attempts = attempt, ConsecutiveNotFound = missing, LastAttemptAt = now,
                    DueAt = intervention ? null : now + wait, Failure = reason is null or MediaWorkFailureReason.Storage ? failure.Message : null,
                    FailureReason = reason, ResumeReceipt = reusable?.ToReceipt(), HttpStatus = status,
                    ManualAttempt = progressed && previous.ManualAttempt, VerificationReceipt = null };
            }
        }
        bool unchanged = WorkStateComparison.Equal(next, previous);
        if (!unchanged && !WorkStateAccess.For(store).TryCommitMedia(next, previous, admission)) return null;
        if (!unchanged && status == 429)
            RecordHostRateLimit(worker?.TransferHost ?? item.DownloadUri.IdnHost, now, worker?.RetryAfterDelay);
        if (failure == null)
            RetireArchivePreviewWorkLocked(store, owner, item, previous, admission);
        if (reusable == null && worker?.PartialDownload is { } discarded)
        {
            _mediaStore.DiscardDownloadPartial(discarded);
            worker.PartialDownload = null;
        }
        if (unchanged)
        {
            lock (_stateLock) return ItemOwnerCurrentLocked(item, owner) ? next : null;
        }
        if (PerformanceDiagnostics.Enabled)
            PerformanceDiagnostics.Record("queue.worker.result", next.Status.ToString(), request: item.WorkOperationId,
                watch: owner.Url, asset: item.AcquisitionRevisionKey ?? item.MediaIdentifier + ":" + item.Variant, epoch: owner.Generation);
        else if (PerformanceDiagnostics.HasPhaseObserver)
            PerformanceDiagnostics.Record("queue.worker.result");
        if (next.Status == MediaWorkStatus.Waiting && next.DueAt != null)
        {
            bool scheduled = false;
            lock (_stateLock)
            {
                // The commit ran outside the state lock; a removed or replaced owner must not receive a schedule entry.
                if (!_stopping && OwnerStillCurrentLocked(item.Thread, owner))
                {
                    JobIdentity key = Prepare(item).Job;
                    _scheduled[key] = new ScheduledWork(item, next);
                    if (reusable != null) _downloadPartials[key] = reusable;
                    SignalScheduleLocked();
                    scheduled = true;
                }
                if (reusable != null && (scheduled || _stopping))
                    worker!.PartialDownload = null;
            }
        }
        if (failure != null && previous.Status != next.Status)
            LogMediaFailureTransition(item, next, retryPolicy, worker);
        lock (_stateLock) if (!ItemOwnerCurrentLocked(item, owner)) return null;
        _changes.Signal();
        return next;
    }

    private void LogMediaFailureTransition(DownloadItem item, MediaWork next, DownloadRetryPolicy policy, DownloadWorker? worker)
    {
        string host = worker?.TransferHost ?? item.DownloadUri.IdnHost;
        if (next.DueAt is { } due)
        {
            bool missing = next.ConsecutiveNotFound > 0;
            _logger.Warning("Media download from {Host} changed to {Status} after {Attempt}/{MaxAttempts} failures (HTTP {HttpStatus}) "
                + "({Received} of {Expected} received). Retry due at {DueAt} for {MediaId}",
                host, next.Status, missing ? next.ConsecutiveNotFound : next.Attempts,
                missing ? policy.NotFoundRetries + 1 : policy.Attempts, next.HttpStatus,
                FormatTransferBytes(worker?.ReceivedBodyBytes ?? 0), FormatTransferBytes(worker?.ExpectedBodyBytes),
                due, item.MediaIdentifier);
        }
        else
        {
            _logger.Warning("Media download from {Host} changed to {Status} for {MediaId} (HTTP {HttpStatus}, reason {FailureReason})",
                host, next.Status, item.MediaIdentifier, next.HttpStatus, next.FailureReason);
        }
    }

    /// <summary>Removes queued jobs of the thread; returns external items the caller notifies outside the lock.</summary>
    private List<DownloadItem> RemovePendingJobsLocked(ThreadState threadState)
    {
        List<DownloadItem> cancelledExternal = new();
        foreach (QueuedDownload interrupted in _interruptedDownloads.Where(job => ReferenceEquals(job.ThreadState, threadState)).ToArray())
        {
            _interruptedDownloads.Remove(interrupted);
            _jobs.Remove(interrupted.Identity);
            if (interrupted.Replacement != null) _reservedSuccessors--;
            DetachFilter(interrupted);
            threadState.OutstandingJobs--;
            if (interrupted.Item.Thread is IExternalMediaWorkOwner) cancelledExternal.Add(interrupted.Item);
        }
        LinkedListNode<QueuedDownload>? node = _pendingDownloads.First;
        while (node != null)
        {
            LinkedListNode<QueuedDownload>? next = node.Next;
            QueuedDownload job = node.Value;
            if (ReferenceEquals(job.ThreadState, threadState))
            {
                _pendingDownloads.Remove(node);
                _jobs.Remove(job.Identity);
                if (job.Replacement != null) _reservedSuccessors--;
                DetachFilter(job);
                threadState.OutstandingJobs--;
                if (job.Item.Thread is IExternalMediaWorkOwner) cancelledExternal.Add(job.Item);
            }
            node = next;
        }
        PulseCapacityLocked();
        // A removed job never reaches a worker, so it would never report a cancellation itself.
        return cancelledExternal;
    }

    private async Task CancelThreadStateAsync(ThreadState threadState)
    {
        try
        {
            try
            {
                await threadState.Cancellation.CancelAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _logger.Error(exception, "Error in cancellation callback for thread {ThreadId}", threadState.Identity.ThreadId);
            }

            await threadState.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            Cleanup cleanup = new Cleanup();
            lock (_stateLock)
            {
                threadState.CancellationLeases--;
                ReleaseCancellationIfUnusedLocked(threadState, cleanup);
            }

            RunCleanup(cleanup);
        }
    }

    private async Task CompleteStopAsync(List<ThreadState> threads, TaskCompletionSource completion, Task waiterCancellation)
    {
        try
        {
            try
            {
                await waiterCancellation.ConfigureAwait(false);
                if (_hostBackoffTimer != null) await _hostBackoffTimer.DisposeAsync().ConfigureAwait(false);
                List<Task> cancellations = new List<Task>(threads.Count);
                foreach (ThreadState threadState in threads)
                {
                    cancellations.Add(CancelThreadStateAsync(threadState));
                }

                await Task.WhenAll(cancellations).ConfigureAwait(false);
                await WaitForIdleAsync().ConfigureAwait(false);
                if (_scheduleTask != null) await _scheduleTask.ConfigureAwait(false);
                Task? legacyTargets;
                lock (_stateLock) legacyTargets = _legacyTargetLane;
                if (legacyTargets != null) await legacyTargets.ConfigureAwait(false);
                Task durableDrained;
                lock (_stateLock) durableDrained = _durableDrained.Task;
                await durableDrained.ConfigureAwait(false);
                if (_targetPolling != null) await _targetPolling.ConfigureAwait(false);
            }
            finally
            {
                _targets.Changed -= OnTargetsChanged;
                await _targets.StopAsync().ConfigureAwait(false);
            }
            if (_ownsProducerEpoch && _producerEpoch != null)
            {
                await _producerEpoch.Close().ConfigureAwait(false);
                _producerEpoch.Dispose();
                _producerEpoch = null;
            }
            _pauseTransitions.Dispose();
            _transferEpoch.Dispose();
            _lifetime.Dispose();
            _changes.Dispose();
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    private void RetireThreadIfIdleLocked(ThreadState threadState, Cleanup cleanup)
    {
        if (threadState.OutstandingJobs != 0 || threadState.IsRetired)
        {
            return;
        }

        threadState.IsRetired = true;
        _threads.Remove(threadState.Identity);
        cleanup.Completions.Add(threadState.Completion);
        ReleaseCancellationIfUnusedLocked(threadState, cleanup);
    }

    private static void ReleaseCancellationIfUnusedLocked(ThreadState threadState, Cleanup cleanup)
    {
        if (threadState.OutstandingJobs == 0 && threadState.CancellationLeases == 0 && !threadState.IsDisposed)
        {
            threadState.IsDisposed = true;
            cleanup.Cancellations.Add(threadState.Cancellation);
        }
    }

    private void SignalIdleIfNeededLocked(Cleanup cleanup)
    {
        if (_jobs.Count == 0)
        {
            cleanup.Completions.Add(_idleCompletion);
        }
    }

    private static void RunCleanup(Cleanup cleanup)
    {
        foreach (CancellationTokenSource cancellation in cleanup.Cancellations)
        {
            cancellation.Dispose();
        }

        foreach (TaskCompletionSource completion in cleanup.Completions)
        {
            completion.TrySetResult();
        }
    }

    private static ThreadIdentity GetThreadIdentity(IThread thread)
    {
        return new ThreadIdentity(thread.Board.ImageBoard.Name, thread.Board.BoardCode, thread.ThreadId);
    }

    private static bool SameMediaWork(MediaWork work, DownloadItem item) =>
        work.MediaIdentifier == item.MediaIdentifier && work.Variant == item.Variant && work.DestinationPath == item.DestinationPath;

    private static bool SameMediaWork(MediaWork first, MediaWork second) =>
        first.MediaIdentifier == second.MediaIdentifier && first.Variant == second.Variant && first.DestinationPath == second.DestinationPath;

    private static bool SameRetrieval(DownloadItem first, DownloadItem second) =>
        first.ExpectedSize == second.ExpectedSize
        && string.Equals(first.ExpectedMd5, second.ExpectedMd5, StringComparison.Ordinal)
        && first.ExpectedSha256 == second.ExpectedSha256 && first.ExpectedSha1 == second.ExpectedSha1 && first.ProviderSizeHint == second.ProviderSizeHint && first.DownloadUri == second.DownloadUri
        && first.OriginalFileName == second.OriginalFileName && first.AcquisitionRevisionKey == second.AcquisitionRevisionKey
        && SameReferences(first.AttachmentReferences, second.AttachmentReferences);

    private static bool SameProviderRetrieval(MediaWork first, DownloadItem second) => first.ExpectedSize == second.ExpectedSize
        && first.ExpectedMd5 == second.ExpectedMd5 && first.ExpectedSha256 == second.ExpectedSha256 && first.ExpectedSha1 == second.ExpectedSha1 && first.ProviderSizeHint == second.ProviderSizeHint
        && first.DownloadUrl == second.DownloadUri.AbsoluteUri && first.OriginalFileName == second.OriginalFileName;

    // A completed row saved before acquisition revision keys whose migration job carries the keys of a later observation.
    private static bool AwaitsEvidenceUpgrade(MediaWork row, DownloadItem item) => row.AcquisitionRevisionKey == null
        && item.AcquisitionRevisionKey != null && row.Status == MediaWorkStatus.Succeeded && row.LegacyTarget == null
        && SameProviderRetrieval(row, item) && row.TargetVolume == item.ExpectedTargetVolume;

    private static bool SameRetrieval(MediaWork first, DownloadItem second) => SameProviderRetrieval(first, second)
        && first.TargetVolume == second.ExpectedTargetVolume
        && first.AcquisitionRevisionKey == second.AcquisitionRevisionKey
        && SameReferences(first.AttachmentReferences, second.AttachmentReferences);

    internal static bool SameReferences(IReadOnlyList<AttachmentRevisionReference> first, IReadOnlyList<AttachmentRevisionReference> second)
    {
        int count = first.Count;
        if (count != second.Count) return false;
        if (count == 0) return true;
        if (count == 1) return string.Equals(first[0].RevisionKey, second[0].RevisionKey, StringComparison.Ordinal);

        bool sameOrder = true;
        for (int index = 0; index < count; index++)
        {
            if (!string.Equals(first[index].RevisionKey, second[index].RevisionKey, StringComparison.Ordinal))
            {
                sameOrder = false;
                break;
            }
        }
        if (sameOrder) return true;

        string[] left = new string[count];
        string[] right = new string[count];
        for (int index = 0; index < count; index++)
        {
            left[index] = first[index].RevisionKey;
            right[index] = second[index].RevisionKey;
        }
        Array.Sort(left, StringComparer.Ordinal);
        Array.Sort(right, StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal)) return false;
        return true;
    }

    internal static bool SameReferences(IReadOnlyList<string> first, IReadOnlyList<AttachmentRevisionReference> second)
    {
        int count = first.Count;
        if (count != second.Count) return false;
        if (count == 0) return true;
        if (count == 1) return string.Equals(first[0], second[0].RevisionKey, StringComparison.Ordinal);

        bool sameOrder = true;
        for (int index = 0; index < count; index++)
        {
            if (!string.Equals(first[index], second[index].RevisionKey, StringComparison.Ordinal))
            {
                sameOrder = false;
                break;
            }
        }
        if (sameOrder) return true;

        string[] left = new string[count];
        string[] right = new string[count];
        for (int index = 0; index < count; index++)
        {
            left[index] = first[index];
            right[index] = second[index].RevisionKey;
        }
        Array.Sort(left, StringComparer.Ordinal);
        Array.Sort(right, StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal)) return false;
        return true;
    }

    private static TaskCompletionSource CreateCompletionSource()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static TaskCompletionSource CreateCompletedSource()
    {
        TaskCompletionSource completion = CreateCompletionSource();
        completion.SetResult();
        return completion;
    }

    private sealed class PriorityState { public DownloadPriority Priority { get; set; } }
    // Migration: a background-lane job that binds new evidence once (an upgraded completion), not a receipt renewal.
    private sealed record ScheduledWork(DownloadItem Item, MediaWork Work, bool VerifyCompleted = false, bool Migration = false);
    private sealed class AdmissionWaiter(DownloadItem item, JobIdentity identity, bool parkBlocked)
    {
        private TaskCompletionSource _woken = CreateCompletionSource();
        public DownloadItem Item { get; set; } = item;
        public JobIdentity Identity { get; } = identity;
        public IThread Thread => Item.Thread;
        public bool TargetReady { get; set; }
        public bool ParkBlocked { get; } = parkBlocked;
        public CancellationTokenSource Closed { get; } = new();

        /// <summary>Read under the queue state lock, together with the selection check it guards.</summary>
        public Task Woken => _woken.Task;

        /// <summary>Called under the queue state lock.</summary>
        public void Wake()
        {
            TaskCompletionSource previous = _woken;
            _woken = CreateCompletionSource();
            previous.TrySetResult();
        }
    }
    private readonly record struct PreparedDownload(ThreadIdentity Thread, JobIdentity Job);

    private readonly record struct ThreadIdentity(string Source, string Board, string ThreadId);
    private readonly record struct JobIdentity(ThreadIdentity Thread, string MediaId, string Variant, string DestinationPath);

    private sealed class QueuedDownload
    {
        public JobIdentity Identity { get; }
        public string Url => Item.DownloadUri.ToString();
        public DownloadItem Item { get; set; }
        public DownloadItem? Replacement { get; set; }
        public long? FullTransferDemand { get; set; }
        public ScheduledWork? Verification { get; set; }
        public ThreadState ThreadState { get; }
        public bool IsActive { get; set; }
        public IOriginalMediaFilter? SubscribedFilter { get; set; }
        public CancellationToken EpochToken { get; set; }
        public ProfileProducerEpoch.Use? ProducerUse { get; set; }
        public ProfileAdmissionToken? ProducerAdmission => ProducerUse?.Admission;

        public QueuedDownload(JobIdentity identity, string url, DownloadItem item, ThreadState threadState)
        {
            Identity = identity;
            Item = item;
            ThreadState = threadState;
        }
    }

    private sealed class ThreadState
    {
        public ThreadIdentity Identity { get; }
        public IThread Thread { get; }
        public CancellationTokenSource Cancellation { get; } = new CancellationTokenSource();
        public CancellationToken Token { get; }
        public TaskCompletionSource Completion { get; } = CreateCompletionSource();
        public long LastDispatch { get; set; }
        public int OutstandingJobs { get; set; }
        public int CancellationLeases { get; set; }
        public bool IsRetired { get; set; }
        public bool IsDisposed { get; set; }

        public ThreadState(ThreadIdentity identity, IThread thread)
        {
            Identity = identity;
            Thread = thread;
            Token = Cancellation.Token;
        }
    }

    private sealed class Cleanup
    {
        public List<CancellationTokenSource> Cancellations { get; } = new List<CancellationTokenSource>();
        public List<TaskCompletionSource> Completions { get; } = new List<TaskCompletionSource>();
    }
}
