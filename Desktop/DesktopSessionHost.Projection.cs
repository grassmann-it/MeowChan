using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Desktop.Feedback;

namespace MeowChan.Desktop;

internal readonly record struct DesktopWatchActivity(long Active, long Queued, long Problems)
{
    internal DesktopWatchActivity Add(ThreadSnapshot snapshot)
    {
        bool problem = snapshot.LastCheckFailure != null || snapshot.MediaFailures.Count > 0
            || snapshot.Content?.CaptureFailure != null || snapshot.Content?.SelectionFailure != null
            || snapshot.Work is { } work && work.Intent != MeowChan.Persistence.WorkIntent.Suppressed
                && (work.ErrorMedia > 0 || work.CapturePending);
        return new(Active + snapshot.Downloads.Active, Queued + snapshot.Downloads.Queued, Problems + (problem ? 1 : 0));
    }

    internal DesktopWatchActivity Add(BoardSnapshot snapshot) =>
        snapshot.LastCheckFailure == null ? this : this with { Problems = Problems + 1 };
}

/// <summary>
/// One immutable, fully captured session state. The presentation layer reads only this reference;
/// it never waits for queue, store or registry locks. Epoch identifies the owning host and Version is
/// strictly increasing within it, so a result from an older host or an older capture is recognizable.
/// </summary>
internal sealed record DesktopSessionProjection(long Epoch, long Version, DesktopSessionView View,
    bool IsPaused, bool IsPauseTransitioning, long CapturedAtTimestamp, string? CaptureError)
{
    /// <summary>True when the last capture failed and View still holds the last complete data.</summary>
    public bool IsStale => CaptureError != null;
    public (int Configured, int Effective, int Active, int DeferredSlots) MediaConcurrency { get; init; }
    internal DesktopWatchActivity WatchActivity { get; init; }
    internal DesktopWatchActivity StatusActivity => WatchActivity with { Problems = WatchActivity.Problems + TargetWaitStates.Count };
    public IReadOnlyList<long> HighPriorityWatches { get; init; } = System.Array.Empty<long>();
    public IReadOnlyList<string> AdmissionExamples { get; init; } = Array.AsReadOnly(Array.Empty<string>());
    public IReadOnlyList<DiagnosticTarget> CheckableTargets { get; init; } = Array.AsReadOnly(Array.Empty<DiagnosticTarget>());
    public IReadOnlyList<ProviderDescriptor> Providers { get; init; } = Array.AsReadOnly(Array.Empty<ProviderDescriptor>());
    public IReadOnlyList<MeowChan.Downloader.DownloadTargetWaitState> TargetWaitStates { get; init; }
        = Array.AsReadOnly(Array.Empty<MeowChan.Downloader.DownloadTargetWaitState>());
    public IReadOnlyList<SourceMediaIntegrityPolicyView> SourcePolicies { get; init; }
        = Array.AsReadOnly(Array.Empty<SourceMediaIntegrityPolicyView>());
    public long CompletedThreadSequence { get; init; }
    public IReadOnlyList<CompletedThreadNotice> RecentCompletedThreads { get; init; }
        = Array.AsReadOnly(Array.Empty<CompletedThreadNotice>());

    /// <summary>
    /// True when <paramref name="current"/> differs from <paramref name="previous"/> in something other than
    /// progress counters: lifecycle, pause, staleness, warnings, the set of watches, or a watch's source state,
    /// failure indication or an activity change into or out of an error, gone or stopped state. Such changes
    /// must not wait behind the progress spacing. The checking/finished flip of every recheck is progress.
    /// </summary>
    public static bool RequiresPrompt(DesktopSessionProjection previous, DesktopSessionProjection current)
    {
        if (previous.Epoch != current.Epoch || previous.IsPaused != current.IsPaused
            || previous.IsPauseTransitioning != current.IsPauseTransitioning || previous.CaptureError != current.CaptureError
            || previous.View.State != current.View.State || previous.View.StartupError != current.View.StartupError
            || !previous.View.Warnings.SequenceEqual(current.View.Warnings, StringComparer.Ordinal)
            || previous.MediaConcurrency.Configured != current.MediaConcurrency.Configured
            || previous.MediaConcurrency.Effective != current.MediaConcurrency.Effective
            || !previous.HighPriorityWatches.SequenceEqual(current.HighPriorityWatches)
            || previous.CompletedThreadSequence != current.CompletedThreadSequence
            || TargetWaitStatesChanged(previous.TargetWaitStates, current.TargetWaitStates)
            || previous.View.Threads.Count != current.View.Threads.Count || previous.View.Boards.Count != current.View.Boards.Count)
            return true;
        for (int index = 0; index < current.View.Threads.Count; index++)
        {
            DesktopThreadEntry before = previous.View.Threads[index], after = current.View.Threads[index];
            // P-055: an unchanged thread keeps its snapshot instance.
            if (before.WatchId == after.WatchId && ReferenceEquals(before.Snapshot, after.Snapshot)) continue;
            if (before.WatchId != after.WatchId || PromptActivityChange(before.Snapshot.Activity, after.Snapshot.Activity)
                || before.Snapshot.SourceState != after.Snapshot.SourceState
                || before.Snapshot.MediaFailures.Count != after.Snapshot.MediaFailures.Count
                || before.Snapshot.LastCheckFailure != after.Snapshot.LastCheckFailure
                || before.Snapshot.MediaFailures.Any(pair => !after.Snapshot.MediaFailures.TryGetValue(pair.Key, out var next) || pair.Value != next)
                || before.Snapshot.Work?.Intent != after.Snapshot.Work?.Intent
                || !ReferenceEquals(before.Snapshot.Work, after.Snapshot.Work)
                    && WorkFailureFingerprint(before.Snapshot.Work) != WorkFailureFingerprint(after.Snapshot.Work)) return true;
        }
        for (int index = 0; index < current.View.Boards.Count; index++)
        {
            DesktopBoardEntry before = previous.View.Boards[index], after = current.View.Boards[index];
            if (before.WatchId != after.WatchId || before.BoardName != after.BoardName
                || before.WatchedThreads != after.WatchedThreads || before.IntervalSeconds != after.IntervalSeconds
                || before.Snapshot.LastCheckFailure != after.Snapshot.LastCheckFailure)
                return true;
        }
        return false;
    }
    private static bool PromptActivityChange(MeowChan.Interfaces.ThreadActivity before, MeowChan.Interfaces.ThreadActivity after) =>
        before != after && !(MeowChan.Boards.Base.BaseThread.IsRoutineActivity(before) && MeowChan.Boards.Base.BaseThread.IsRoutineActivity(after));

    private static bool TargetWaitStatesChanged(IReadOnlyList<DownloadTargetWaitState> previous,
        IReadOnlyList<DownloadTargetWaitState> current)
    {
        if (previous.Count != current.Count) return true;
        for (int index = 0; index < current.Count; index++)
            if (!string.Equals(previous[index].Path, current[index].Path, StringComparison.Ordinal)
                || !string.Equals(previous[index].Reason, current[index].Reason, StringComparison.Ordinal))
                return true;
        return false;
    }

    // Order-independent and allocation-free: this runs for every watch on every projection. A rare hash
    // collision only lets a failure change wait for the next progress refresh (about 100 ms).
    internal static (int Count, long Hash) WorkFailureFingerprint(ThreadWorkSnapshot? work)
    {
        int count = 0;
        long sum = 0, mixed = 0;
        if (work?.Media is { } media)
            for (int index = 0; index < media.Count; index++)
            {
                MeowChan.Persistence.MediaWork item = media[index];
                if (!item.HasFailure && item.Status is not (MeowChan.Persistence.MediaWorkStatus.NeedsIntervention
                    or MeowChan.Persistence.MediaWorkStatus.Expired)) continue;
                count++;
                int hash = HashCode.Combine(
                    HashCode.Combine(StringComparer.Ordinal.GetHashCode(item.MediaIdentifier), StringComparer.Ordinal.GetHashCode(item.Variant),
                        item.Generation, item.AcquisitionRevisionKey is { } key ? StringComparer.Ordinal.GetHashCode(key) : 0),
                    item.Failure is { } failure ? StringComparer.Ordinal.GetHashCode(failure) : 0, item.FailureReason, item.HttpStatus, item.Status);
                sum = unchecked(sum + hash);
                mixed ^= unchecked((long)hash * 1099511628211L);
            }
        return (count, sum ^ mixed);
    }

}

/// <summary>Counters for diagnostics and tests (PF-00 measurement contract). Values are monotonic.</summary>
internal readonly record struct DesktopProjectionStats(long Captures, long CoalescedRequests, long Failures,
    long LastCaptureTicks, long MaxCaptureTicks);

internal sealed partial class DesktopSessionHost
{
    private static long s_nextEpoch;
    private readonly object _viewCapture = new();
    private readonly object _captureRequests = new();
    private readonly long _epoch = Interlocked.Increment(ref s_nextEpoch);
    private TaskCompletionSource<DesktopSessionProjection>? _pendingCapture;
    private TaskCompletionSource? _wakeCapture;
    private Task _captureLoop = Task.CompletedTask;
    private Task _lifecycleNotification = Task.CompletedTask;
    private bool _captureRunning;
    private bool _captureAdmissionClosed;
    private bool _captureUrgent;
    private bool _projectionWindowVisible = true;
    private long? _lastCaptureEnd;
    private DownloadWaveMemoryCoordinator? _downloadWaveMemory;
    private readonly CompletedThreadsTracker _completedThreads = new();

    /// <summary>
    /// Coalescing spacing while the shell is hidden in the tray or minimized. A hidden window still needs a current
    /// pause state and tray summary, but no 250 ms progress cadence over hundreds of watches; urgent captures
    /// (commands, restore, lifecycle) still wake the loop immediately.
    /// </summary>
    internal static TimeSpan HiddenProjectionSpacing { get; set; } = TimeSpan.FromSeconds(10);
    private long _projectionVersion;
    private volatile bool _projectionClosed;
    private long _captureCount, _coalescedRequests, _captureFailures, _lastCaptureTicks, _maxCaptureTicks;
    private DesktopSessionProjection? _published;
    private DownloadCompletionTracker? _downloadCompletionTracking;
    public event Action? ProjectionPublished;
    internal event Action<DownloadCompletionTracker, IReadOnlyList<CompletedThreadDownload>>? ThreadDownloadsCompleted;
    internal DesktopSessionProjection Projection => Volatile.Read(ref _published) ?? InitialProjection();
    internal DesktopProjectionStats ProjectionStats => new(Interlocked.Read(ref _captureCount),
        Interlocked.Read(ref _coalescedRequests), Interlocked.Read(ref _captureFailures),
        Interlocked.Read(ref _lastCaptureTicks), Interlocked.Read(ref _maxCaptureTicks));

    internal bool CaptureLockHeldForTest => Monitor.IsEntered(_viewCapture) || _captureLockHeld;
    private volatile bool _captureLockHeld;
    internal void HoldCaptureLockForTest(ManualResetEventSlim release)
    {
        lock (_viewCapture)
        {
            _captureLockHeld = true;
            try { release.Wait(); } finally { _captureLockHeld = false; }
        }
    }

    private DesktopSessionProjection InitialProjection() => new(_epoch, 0,
        new DesktopSessionView(Array.AsReadOnly(Array.Empty<DesktopThreadEntry>()),
            Array.AsReadOnly(Array.Empty<DesktopBoardEntry>()), Array.AsReadOnly(Array.Empty<string>()),
            DesktopSessionState.Starting, null),
        ConfirmedStartupPause, IsPauseTransitioning, Stopwatch.GetTimestamp(), null);

    private void RequestProjection() => _ = QueueProjection(urgent: false);

    /// <summary>All callers, including forced startup/command captures, share one worker and one pending batch.</summary>
    internal Task<DesktopSessionProjection> CaptureProjectionAsync() => QueueProjection(urgent: true);

    // Called by the shell after restore or a setting change. The worker seeds from this exact
    // published snapshot on its next capture. A fresh tracker also invalidates queued deliveries.
    internal void SetDownloadCompletionTracking(bool enabled)
    {
        if (enabled == (Volatile.Read(ref _downloadCompletionTracking) != null)) return;
        Volatile.Write(ref _downloadCompletionTracking, enabled ? new DownloadCompletionTracker(Projection.View.Threads) : null);
        if (enabled) _ = QueueProjection(urgent: true);
    }

    internal bool IsCurrentDownloadCompletionTracking(DownloadCompletionTracker tracker) =>
        ReferenceEquals(Volatile.Read(ref _downloadCompletionTracking), tracker);

    private DownloadWaveMemoryCoordinator EnsureDownloadWaveMemory()
    {
        if (Volatile.Read(ref _downloadWaveMemory) is { } existing) return existing;
        DownloadWaveMemoryCoordinator created = new(
            _downloadQueue.Clock,
            () => _downloadQueue.IsTransferIdle,
            () => _downloadQueue.ReceivedMediaBytes,
            _downloadQueue.GetMemoryTrimProgress,
            () =>
            {
                _downloadQueue.TrimIdleMemory();
                ManualImportMedia.ReleaseWriterManifests();
            });
        DownloadWaveMemoryCoordinator? prior = Interlocked.CompareExchange(ref _downloadWaveMemory, created, null);
        if (prior == null) return created;
        created.Dispose();
        return prior;
    }

    internal void SetProjectionWindowVisible(bool visible)
    {
        lock (_captureRequests)
        {
            if (_projectionWindowVisible == visible) return;
            _projectionWindowVisible = visible;
            _wakeCapture?.TrySetResult();
        }
        EnsureDownloadWaveMemory().SetWindowVisible(visible);
        _registry.SetCompletionWindowVisible(visible);
        if (visible) _ = QueueProjection(urgent: true);
    }

    internal Task<DesktopSessionProjection> QueueProjection(bool urgent)
    {
        lock (_captureRequests)
        {
            if (_captureAdmissionClosed) return Task.FromResult(Projection);
            if (_pendingCapture == null)
                _pendingCapture = new(TaskCreationOptions.RunContinuationsAsynchronously);
            else Interlocked.Increment(ref _coalescedRequests);
            if (urgent)
            {
                _captureUrgent = true;
                _wakeCapture?.TrySetResult();
            }
            Task<DesktopSessionProjection> result = _pendingCapture.Task;
            if (!_captureRunning)
            {
                _captureRunning = true;
                _captureLoop = Task.Run(RunProjectionLoop);
            }
            return result;
        }
    }

    private async Task RunProjectionLoop()
    {
        while (true)
        {
            TaskCompletionSource<DesktopSessionProjection>? batch = null;
            Task? wake = null;
            TimeSpan remaining = TimeSpan.Zero;
            lock (_captureRequests)
            {
                if (_pendingCapture == null) { _captureRunning = false; return; }
                if (!_captureUrgent && !_captureAdmissionClosed && _lastCaptureEnd is long last)
                {
                    TimeSpan spacing = _projectionWindowVisible ? TimeSpan.FromMilliseconds(250) : HiddenProjectionSpacing;
                    remaining = spacing - _downloadQueue.Clock.GetElapsedTime(last);
                }
                if (remaining > TimeSpan.Zero)
                {
                    _wakeCapture = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    wake = _wakeCapture.Task;
                }
                else
                {
                    _wakeCapture = null;
                    batch = _pendingCapture;
                    _pendingCapture = null;
                    _captureUrgent = false;
                }
            }
            if (wake != null)
            {
                using CancellationTokenSource timer = new();
                Task delay = Task.Delay(remaining, _downloadQueue.Clock, timer.Token);
                if (await Task.WhenAny(wake, delay).ConfigureAwait(false) == wake) timer.Cancel();
                continue;
            }
            // CaptureAndPublish retains last complete data on errors. Every waiter completes with that
            // same visible stale frame; no failed fire-and-forget task or separate forced-capture queue.
            DesktopSessionProjection projection = CaptureAndPublish();
            _lastCaptureEnd = _downloadQueue.Clock.GetTimestamp();
            batch!.TrySetResult(projection);
        }
    }

    private DesktopSessionProjection CaptureAndPublish()
    {
        DesktopSessionProjection result;
        DownloadCompletionTracker? downloadTracking;
        IReadOnlyList<CompletedThreadDownload>? completed = null;
        long started = Stopwatch.GetTimestamp();
        long request = MeowChan.Diagnostics.PerformanceDiagnostics.NextId();
        using var measurement = MeowChan.Diagnostics.PerformanceDiagnostics.Measure("host.projection.capture", request, epoch: _epoch);
        lock (_viewCapture)
        {
            downloadTracking = Volatile.Read(ref _downloadCompletionTracking);
            DesktopSessionProjection previous = Projection;
            try
            {
                DesktopSessionView view = WithBoardWatcherNames(GetViewCore(downloadTracking, out DesktopWatchActivity activity));
                if (previous.View.State == DesktopSessionState.Ready && _state == DesktopSessionState.Ready)
                    _completedThreads.Observe(view.Threads, () => _registry.GetWorkSnapshots());
                else if (_state == DesktopSessionState.Ready && previous.View.State != DesktopSessionState.Ready)
                    _completedThreads.Initialize(view.Threads);
                DiagnosticTarget[] checkable;
                lock (_projection)
                    checkable = _threadHandles.Where(pair => pair.Value is MeowChan.Interfaces.ICheckRequestSource
                            && pair.Value is not MeowChan.Boards.Base.BaseThread { CanRequestSourceCheck: false })
                        .Select(pair => new DiagnosticTarget(DiagnosticTargetKind.Thread, pair.Key))
                        .Concat(_boardHandles.Where(pair => pair.Value is MeowChan.Interfaces.ICheckRequestSource)
                            .Select(pair => new DiagnosticTarget(DiagnosticTargetKind.Board, pair.Key))).ToArray();
                KeyValuePair<long, MeowChan.Interfaces.IThread>[] handles;
                lock (_projection) handles = _threadHandles.ToArray();
                long[] highPriority = _downloadQueue.GetHighUserPriorityWatches(handles); // P-055: one lock for all watches
                ProviderDescriptor[] providers = _registry.GetProviderDescriptors().Select(provider => provider with
                { SupportedHosts = Array.AsReadOnly(provider.SupportedHosts.ToArray()) }).ToArray();
                var mediaConcurrency = _downloadQueue.GetConcurrencySnapshot();
                ObserveDownloadBurstMemory(mediaConcurrency.Active);
                result = new DesktopSessionProjection(_epoch, 0, view, _registry.IsPaused,
                    IsPauseTransitioning, Stopwatch.GetTimestamp(), null)
                {
                    MediaConcurrency = mediaConcurrency,
                    WatchActivity = activity,
                    HighPriorityWatches = Array.AsReadOnly(highPriority),
                    CheckableTargets = Array.AsReadOnly(checkable),
                    Providers = Array.AsReadOnly(providers),
                    AdmissionExamples = CaptureAdmissionExamples(providers, previous),
                    TargetWaitStates = Array.AsReadOnly(_downloadQueue.TargetWaitStates.ToArray()),
                    SourcePolicies = CaptureSourceMediaIntegrityPolicies(),
                    CompletedThreadSequence = _completedThreads.Sequence,
                    RecentCompletedThreads = _completedThreads.Recent
                };
            }
            catch (Exception exception)
            {
                Interlocked.Increment(ref _captureFailures);
                _logger.Error(exception, "Capturing the desktop session projection failed.");
                string message = $"Session view could not be refreshed: {exception.Message}";
                result = previous with
                {
                    View = previous.View with { Warnings = Array.AsReadOnly(previous.View.Warnings
                        .Where(warning => !warning.StartsWith("Session view could not be refreshed:", StringComparison.Ordinal))
                        .Append(message).ToArray()) },
                    IsPauseTransitioning = IsPauseTransitioning, CaptureError = exception.Message
                };
            }
            // Lifecycle is authoritative at publication time, including shutdown accepted during a slow capture.
            bool capturedReady = result.View.State == DesktopSessionState.Ready && !result.IsStale;
            lock (_lifecycle)
            {
                if (_projectionClosed) return Projection;
                result = result with { Version = ++_projectionVersion,
                    IsPaused = _state == DesktopSessionState.Starting ? ConfirmedStartupPause : result.IsPaused,
                    IsPauseTransitioning = IsPauseTransitioning,
                    View = result.View with { State = _state, StartupError = _startupError } };
                if (!result.IsStale && _state == DesktopSessionState.Ready && downloadTracking != null
                    && IsCurrentDownloadCompletionTracking(downloadTracking))
                    completed = downloadTracking.CommitCapture();
                Volatile.Write(ref _published, result);
                if (capturedReady && _state == DesktopSessionState.Ready)
                    Volatile.Write(ref _downloadsReadyRevision, result.Version);
            }
            long elapsed = Stopwatch.GetTimestamp() - started;
            Interlocked.Increment(ref _captureCount);
            Interlocked.Exchange(ref _lastCaptureTicks, elapsed);
            long max;
            while (elapsed > (max = Interlocked.Read(ref _maxCaptureTicks))
                && Interlocked.CompareExchange(ref _maxCaptureTicks, elapsed, max) != max) { }
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("host.projection.publish", result.IsStale ? "stale" : "complete",
                request, epoch: _epoch, revision: result.Version, value: elapsed);
        }
        if (downloadTracking != null && completed != null)
        {
            try { ThreadDownloadsCompleted?.Invoke(downloadTracking, completed); }
            catch (Exception exception) { _logger.Error(exception, "Desktop download completion observer failed."); }
        }
        OfferDownloadsWarmstart(result);
        NotifyProjectionObservers();
        return result;
    }

    // Called on the single projection worker after capturing queue concurrency. Once a download wave drains,
    // immediately trim idle writer manifests and wave tables, then schedule debounced compaction and native trim.
    private void ObserveDownloadBurstMemory(int activeDownloads) =>
        EnsureDownloadWaveMemory().Observe(activeDownloads);

    private DesktopSessionView WithBoardWatcherNames(DesktopSessionView view)
    {
        DesktopBoardEntry[]? updated = null;
        for (int index = 0; index < view.Boards.Count; index++)
        {
            DesktopBoardEntry entry = view.Boards[index];
            var policy = _boardAdmission.Get(entry.Snapshot.Url);
            updated ??= view.Boards.ToArray();
            updated[index] = entry with
            {
                BoardName = policy.WatcherName ?? BoardRow.DisplayName(entry.Snapshot.Id.Board, entry.BoardName),
                IntervalSeconds = policy.WatcherIntervalMinutes is { } minutes ? minutes * 60 : Config.RecheckTimer
            };
        }
        return updated == null ? view : view with { Boards = Array.AsReadOnly(updated) };
    }

    // Parser/core access stays on the existing single capture worker. Reuse examples until the
    // registered source identities/hosts change; ordinary progress captures do no parser work.
    private IReadOnlyList<string> CaptureAdmissionExamples(IReadOnlyList<ProviderDescriptor> providers,
        DesktopSessionProjection previous)
    {
        if (previous.Version > 0 && previous.Providers.Count == providers.Count
            && providers.Select((provider, index) => provider.SourceId == previous.Providers[index].SourceId
                && provider.BaseUri == previous.Providers[index].BaseUri
                && provider.SupportedHosts.SequenceEqual(previous.Providers[index].SupportedHosts, StringComparer.OrdinalIgnoreCase)).All(equal => equal))
            return previous.AdmissionExamples;
        var examples = new List<string>();
        foreach (ProviderDescriptor provider in providers)
        {
            foreach (string host in provider.SupportedHosts.Prepend(provider.BaseUri.Host).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // "board" is a placeholder that is clearly not a real board; the "/b/" forms remain only
                // for sources that reject it. The shell shows them only for a matching host.
                foreach (string path in new[] { "/board/thread/123456", "/board/res/123456.html", "/board/",
                    "/b/thread/123456", "/b/res/123456.html", "/b/" })
                {
                    try
                    {
                        string candidate = new UriBuilder(provider.BaseUri.Scheme, host) { Path = path }.Uri.AbsoluteUri;
                        if (_registry.ClassifyAdmission(candidate) is not { } accepted) continue;
                        examples.Add(accepted.Url);
                        break;
                    }
                    catch (Exception error) when (error is ArgumentException or UriFormatException)
                    {
                        // These invented paths are optional repair hints. A custom source may reject
                        // one even when it supports real watches. Skip only that invalid example;
                        // errors in GetViewCore or any other core capture still produce CaptureError.
                        _logger.Debug(error, "Source {SourceId} rejected synthetic admission example {Host}{Path}.",
                            provider.SourceId, host, path);
                        MeowChan.Diagnostics.PerformanceDiagnostics.Record("host.admission.example", "invalid",
                            watch: provider.SourceId, asset: host, epoch: _epoch);
                    }
                }
            }
        }
        return Array.AsReadOnly(examples.ToArray());
    }

    // A lifecycle transition must be visible even while a persistence-bound capture is held.
    private void PublishLifecycleState(bool notifyOnWorker = false)
    {
        lock (_lifecycle)
        {
            if (_projectionClosed) return;
            DesktopSessionProjection previous = Projection;
            Volatile.Write(ref _published, previous with { Version = ++_projectionVersion,
                View = previous.View with { State = _state, StartupError = _startupError } });
        }
        if (notifyOnWorker) _lifecycleNotification = Task.Run(NotifyProjectionObservers);
        else NotifyProjectionObservers();
    }

    private async Task CloseProjectionAsync()
    {
        Volatile.Read(ref _downloadWaveMemory)?.Dispose();
        Task capture;
        lock (_captureRequests)
        {
            _captureAdmissionClosed = true;
            _wakeCapture?.TrySetResult();
            capture = _captureLoop;
        }
        await capture.ConfigureAwait(false);
        Volatile.Read(ref _downloadWaveMemory)?.Dispose();
    }

    private void NotifyProjectionObservers()
    {
        NotifyStateObservers();
        Action? observers = ProjectionPublished;
        if (observers == null) return;
        foreach (Action observer in observers.GetInvocationList())
        {
            try { observer(); }
            catch (Exception exception) { _logger.Error(exception, "Desktop projection observer failed."); }
        }
    }
}
