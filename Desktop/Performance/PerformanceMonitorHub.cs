using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Avalonia.Controls;
using MeowChan.Diagnostics;
using MeowChan.Downloader;

namespace MeowChan.Desktop.Performance;

/// <summary>
/// Activity state of the Performance tab monitor.
/// <list type="bullet">
/// <item><see cref="None"/>: Performance tab is not open — zero timers, zero counter activation, zero sampling, zero cost.</item>
/// <item><see cref="Hidden"/>: Performance tab is open while the window is hidden in the tray/minimized — keeps recording into the ring buffers with zero UI notifications or rendering.</item>
/// <item><see cref="Visible"/>: Performance tab is open and visible — records into the ring buffers and notifies the UI.</item>
/// </list>
/// </summary>
internal enum PerformanceMonitorMode
{
    None = 0,
    Hidden = 1,
    Visible = 2
}

/// <summary>Raw point-in-time probe output fed into <see cref="PerformanceMonitorHub"/>.</summary>
internal readonly record struct PerformanceProbeReading(
    PerformanceMinuteReading Minute,
    long PeakRssBytes,
    VerificationDiagnosticsSnapshot Verification);

/// <summary>Abstraction for sampling host/process/queue/worker metrics (real session host or deterministic test fake).</summary>
internal interface IPerformanceProbe
{
    PerformanceProbeReading Capture();
}

/// <summary>Immutable UI snapshot copied under one lock by <see cref="PerformanceMonitorHub.Snapshot"/>.</summary>
internal sealed class PerformanceMonitorSnapshot
{
    internal bool HasBaseline { get; init; }
    internal bool HasRates { get; init; }
    internal PerformanceMonitorMode Mode { get; init; }
    internal int SampleIntervalMs { get; init; }
    internal int HistoryCapacity { get; init; }
    internal bool CpuSingleCore { get; init; }
    internal int LogicalCores { get; init; } = Environment.ProcessorCount;
    internal int SampleCount { get; init; }
    internal int CompletedMinutesCount { get; init; }
    internal bool CanExport { get; init; }
    internal DateTimeOffset? RecordingStartedUtc { get; init; }
    internal PerformanceLiveSample Latest { get; init; }
    internal PerformanceSeries Series { get; init; } = PerformanceSeries.Empty;
    internal double PeakCpuPct { get; init; }
    internal long PeakRssBytes { get; init; }
    internal double PeakDiskReadBytesPerMinute { get; init; }
    internal double PeakRecheckBytesPerMinute { get; init; }
    // The streak saturates at the configured number of minutes required for the diagnosis.
    internal int ConsecutiveHighUnattributedReadMinutes { get; init; }
    internal bool HasSustainedUnattributedDiskRead { get; init; }
    internal bool HasSustainedWindowMaterialLoad { get; init; }
}

/// <summary>Holds a mode claim on <see cref="PerformanceMonitorHub"/>. Timers and counters exist only while at least one claim is active.</summary>
internal sealed class PerformanceMonitorSubscription : IDisposable
{
    private readonly PerformanceMonitorHub _hub;

    internal PerformanceMonitorSubscription(PerformanceMonitorHub hub, PerformanceMonitorMode mode)
    {
        _hub = hub;
        Current = mode;
    }

    internal PerformanceMonitorMode Current;
    internal bool Disposed;

    internal PerformanceMonitorMode Mode
    {
        get => _hub.ModeOf(this);
        set => _hub.SetMode(this, value);
    }

    public void Dispose() => _hub.Unsubscribe(this);
}

/// <summary>
/// On-demand performance monitor for Status › Performance.
/// <para>
/// Zero-cost contract: until a subscription enters <see cref="PerformanceMonitorMode.Visible"/> or
/// <see cref="PerformanceMonitorMode.Hidden"/>, no timer runs, no ring buffer arrays are allocated,
/// <see cref="PerformanceWorkCounters.ActivateShared"/> is not held and <see cref="PerformanceDiagnostics.TryBeginPhaseObservation"/>
/// is not started. When all subscriptions return to <see cref="PerformanceMonitorMode.None"/>, timers and counter
/// activations are disposed immediately.
/// </para>
/// <para>
/// Tray recording contract: transitioning between <see cref="PerformanceMonitorMode.Visible"/> and
/// <see cref="PerformanceMonitorMode.Hidden"/> preserves the sampling timer, live ring buffer and 1-minute TSV
/// export ring buffer without clearing them, while suppressing <see cref="Sampled"/> UI notifications while hidden.
/// </para>
/// </summary>
internal sealed class PerformanceMonitorHub : IDisposable
{
    private static readonly TimeSpan MinuteBucketSpan = TimeSpan.FromSeconds(60);
    private const double SampleGapTolerance = 1.5;

    private readonly object _gate = new();
    private readonly IPerformanceProbe _probe;
    private readonly TimeProvider _time;
    private readonly bool _activateGlobalCounters;
    private readonly List<PerformanceMonitorSubscription> _subscriptions = [];

    private PerformanceMonitorOptions _options;
    private PerformanceRing? _ring;
    private int _chartColumns;
    private (PerformanceRing Ring, long Version, int Minutes, int Columns)? _chartKey;
    private PerformanceSeries _chartSeries = PerformanceSeries.Empty;
    private Queue<PerformanceMinuteDelta>? _minuteHistory;
    // Separate budget: short visits must not evict the configured number of full minutes.
    private Queue<PerformanceMinuteDelta>? _partialHistory;
    private ITimer? _sampleTimer;
    private IDisposable? _workCountersActivation;
    private PerformanceDiagnostics.PhaseObserver? _phaseObserver;
    private WindowMaterialLoadMonitor? _windowMaterialLoad;
    private WindowTransparencyLevel _windowMaterialLevel = WindowTransparencyLevel.None;
    private PerformanceMonitorMode _mode = PerformanceMonitorMode.None;
    private int _sampleIntervalMs;
    private int _sampleGeneration;
    private int _recordingGeneration;
    private PerformanceGapReason _gapReason;
    private double _sampleGapAllowanceMs;
    private bool _disposed;
    private bool _sampleInFlight;

    private PerformanceProbeReading? _previousReading;
    private PerformanceProbeReading? _minuteStartReading;
    private PerformanceProbeReading? _latestReading;
    private PerformancePhaseSnapshot _minuteStartPhases;
    private PerformancePhaseSnapshot _latestPhases;
    private PerformanceLiveSample _latestSample;
    private DateTimeOffset? _recordingStartedUtc;
    private bool _hasBaseline;
    private bool _hasRates;
    private bool _minuteProcessReadContinuous;
    private int _highUnattributedMinutes;
    private double _peakCpuPct;
    private long _peakRssBytes;
    private double _peakDiskReadPerMin;
    private double _peakRecheckPerMin;
    private int _visibleNotifications;
    private int _hiddenSamples;

    internal PerformanceMonitorHub(
        IPerformanceProbe probe,
        TimeProvider? time = null,
        PerformanceMonitorOptions? options = null,
        bool activateGlobalCounters = true)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
        _time = time ?? TimeProvider.System;
        _options = (options ?? PerformanceMonitorOptions.Default).Normalized();
        _activateGlobalCounters = activateGlobalCounters;
    }

    /// <summary>Raised by the sampling timer for readings committed in <see cref="PerformanceMonitorMode.Visible"/> mode.</summary>
    internal event Action? Sampled;

    internal (double OneCorePercent, bool SingleCore)? CurrentCpu
    {
        get
        {
            lock (_gate)
                return _mode != PerformanceMonitorMode.None && _hasRates ? (_latestSample.CpuPct, _options.CpuSingleCore) : null;
        }
    }

    internal PerformanceMonitorOptions Options { get { lock (_gate) return _options; } }
    internal int ActiveTimerCount { get { lock (_gate) return _sampleTimer != null ? 1 : 0; } }
    internal PerformanceMonitorMode CurrentMode { get { lock (_gate) return _mode; } }
    internal bool HasActiveCounters { get { lock (_gate) return _workCountersActivation != null; } }
    internal bool HasPhaseObserver { get { lock (_gate) return _phaseObserver != null; } }
    internal bool HasAllocatedRing { get { lock (_gate) return _ring != null; } }
    internal int VisibleNotificationCount => Volatile.Read(ref _visibleNotifications);
    internal int HiddenSampleCount => Volatile.Read(ref _hiddenSamples);

    internal void SetWindowMaterialLevel(WindowTransparencyLevel level)
    {
        lock (_gate)
        {
            if (_disposed || level == _windowMaterialLevel) return;
            StopWindowMaterialLoadLocked();
            if (_mode != PerformanceMonitorMode.Visible || level == WindowTransparencyLevel.None) return;
            _windowMaterialLoad = new WindowMaterialLoadMonitor();
            _windowMaterialLevel = level;
        }
    }

    /// <summary>
    /// Pure mode resolver for the desktop shell: zero cost when closing or when the Performance segment is not selected;
    /// live UI updates while visible; silent ring-buffer recording when minimized or hidden to tray while the Performance segment is open.
    /// </summary>
    internal static PerformanceMonitorMode ResolveMode(bool closing, bool segmentSelected, bool windowShown, bool shellHidden) =>
        closing || !segmentSelected ? PerformanceMonitorMode.None
        : windowShown ? PerformanceMonitorMode.Visible
        : shellHidden ? PerformanceMonitorMode.Hidden
        : PerformanceMonitorMode.None;

    internal PerformanceMonitorSubscription Subscribe(PerformanceMonitorMode mode)
    {
        PerformanceMonitorSubscription subscription = new(this, mode);
        lock (_gate)
        {
            if (_disposed) return subscription;
            _subscriptions.Add(subscription);
            ApplyStateLocked();
        }
        return subscription;
    }

    internal PerformanceMonitorMode ModeOf(PerformanceMonitorSubscription subscription)
    {
        lock (_gate) return subscription.Current;
    }

    internal void SetMode(PerformanceMonitorSubscription subscription, PerformanceMonitorMode mode)
    {
        lock (_gate)
        {
            if (_disposed || subscription.Disposed || subscription.Current == mode) return;
            subscription.Current = mode;
            ApplyStateLocked();
        }
    }

    internal void Unsubscribe(PerformanceMonitorSubscription subscription)
    {
        lock (_gate)
        {
            subscription.Disposed = true;
            _subscriptions.Remove(subscription);
            ApplyStateLocked();
        }
    }

    /// <summary>Applies updated settings at once: resizes ring buffers (keeping newest entries) and adjusts timer cadence if active.</summary>
    internal void Configure(PerformanceMonitorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options = options.Normalized();
        lock (_gate)
        {
            if (_disposed || options == _options) return;
            if (_options.UnattributedReadThresholdMiB != options.UnattributedReadThresholdMiB
                || _options.UnattributedReadMinutes != options.UnattributedReadMinutes)
                _highUnattributedMinutes = 0;
            _options = options;
            _ring?.Resize(options.HistoryCapacity);
            TrimExportHistoryLocked(_minuteHistory);
            TrimExportHistoryLocked(_partialHistory);
            _minuteHistory?.TrimExcess();
            _partialHistory?.TrimExcess();
            if (_mode != PerformanceMonitorMode.None && _sampleTimer != null && _sampleIntervalMs != options.SampleIntervalMs)
            {
                // The old interval may have nearly elapsed before this timer is rescheduled.
                _sampleGapAllowanceMs += _sampleIntervalMs;
                RestartTimerLocked(options.SampleIntervalMs);
            }
        }
    }

    /// <summary>Clears recorded live and minute history and resets peak markers.</summary>
    internal void Clear()
    {
        lock (_gate)
        {
            if (_disposed) return;
            // A timer or baseline probe may already be reading outside the lock.
            _recordingGeneration++;
            _gapReason = PerformanceGapReason.Inactive;
            _sampleGapAllowanceMs = 0;
            _ring?.Clear();
            _minuteHistory?.Clear();
            _partialHistory?.Clear();
            _windowMaterialLoad?.Clear();
            _previousReading = null;
            _minuteStartReading = null;
            _latestReading = null;
            _minuteStartPhases = _latestPhases = default;
            _latestSample = default;
            _recordingStartedUtc = null;
            _hasBaseline = false;
            _hasRates = false;
            _highUnattributedMinutes = 0;
            _peakCpuPct = 0.0;
            _peakRssBytes = 0L;
            _peakDiskReadPerMin = 0.0;
            _peakRecheckPerMin = 0.0;
            if (_mode != PerformanceMonitorMode.None) RestartTimerLocked(_options.SampleIntervalMs);
        }
    }

    internal PerformanceMonitorSnapshot Snapshot(int pixelColumns = int.MaxValue)
    {
        lock (_gate)
        {
            if (pixelColumns != int.MaxValue) _chartColumns = pixelColumns;
            return new PerformanceMonitorSnapshot
            {
                HasBaseline = _hasBaseline,
                HasRates = _hasRates,
                Mode = _mode,
                SampleIntervalMs = _options.SampleIntervalMs,
                HistoryCapacity = _ring?.Capacity ?? _options.HistoryCapacity,
                CpuSingleCore = _options.CpuSingleCore,
                SampleCount = _ring?.Count ?? 0,
                CompletedMinutesCount = _minuteHistory?.Count ?? 0,
                CanExport = CanExportLocked(),
                RecordingStartedUtc = _recordingStartedUtc,
                Latest = _latestSample,
                Series = ChartSeriesLocked(pixelColumns),
                PeakCpuPct = _peakCpuPct,
                PeakRssBytes = _peakRssBytes,
                PeakDiskReadBytesPerMinute = _peakDiskReadPerMin,
                PeakRecheckBytesPerMinute = _peakRecheckPerMin,
                ConsecutiveHighUnattributedReadMinutes = _highUnattributedMinutes,
                HasSustainedUnattributedDiskRead = _highUnattributedMinutes >= _options.UnattributedReadMinutes,
                HasSustainedWindowMaterialLoad = _windowMaterialLoad?.HasSustainedLoad == true
            };
        }
    }

    private PerformanceSeries ChartSeriesLocked(int columns)
    {
        if (_mode != PerformanceMonitorMode.Visible || _ring is not { } ring) return PerformanceSeries.Empty;
        if (columns == int.MaxValue) return ring.ToSeries(_options.GraphMinutes * 60.0);
        var key = (ring, ring.Version, _options.GraphMinutes, columns);
        if (_chartKey != key)
        {
            _chartSeries = ring.ToSeries(_options.GraphMinutes * 60.0, columns);
            _chartKey = key;
        }
        return _chartSeries;
    }

    /// <summary>
    /// Builds a UTF-8 tab-separated document in the unified schema of
    /// <see cref="PerformanceMinuteFormatter.ExportTsvHeader"/>. Includes retained full minutes and the final partial row
    /// of each recording segment, including the open segment if it has enough sampled time.
    /// </summary>
    internal (string Content, int RowCount) BuildExportTsv()
    {
        List<PerformanceMinuteDelta> rows;
        bool singleCore;
        lock (_gate)
        {
            singleCore = _options.CpuSingleCore;
            rows = new List<PerformanceMinuteDelta>((_minuteHistory?.Count ?? 0) + (_partialHistory?.Count ?? 0) + 1);
            if (_minuteHistory != null) rows.AddRange(_minuteHistory);
            if (_partialHistory != null) rows.AddRange(_partialHistory);
            if (BuildPartialRowLocked() is { } partial) rows.Add(partial);
        }

        StringBuilder sb = new(PerformanceMinuteFormatter.ExportTsvHeader.Length + rows.Count * 240);
        sb.Append(PerformanceMinuteFormatter.ExportTsvHeader);
        sb.Append('\n');
        // Stable ordering retains the order of partials if they end within the same uptime second.
        foreach (PerformanceMinuteDelta row in rows.OrderBy(row => row.UptimeSeconds))
        {
            sb.Append(PerformanceMinuteFormatter.FormatExportTsvRow(in row, Environment.ProcessorCount, singleCore));
            sb.Append('\n');
        }
        return (sb.ToString(), rows.Count);
    }

    private bool CanExportLocked() =>
        _minuteHistory is { Count: > 0 } || _partialHistory is { Count: > 0 } || HasExportablePartialLocked();

    private bool HasExportablePartialLocked()
    {
        if (_minuteStartReading is not { } start || _latestReading is not { } latest) return false;
        double elapsed = (latest.Minute.Uptime - start.Minute.Uptime).TotalSeconds;
        return elapsed >= 1.0 || (_minuteHistory is not { Count: > 0 } && elapsed > 0.0);
    }

    private PerformanceMinuteDelta? BuildPartialRowLocked()
    {
        if (!HasExportablePartialLocked()) return null;
        return BuildMinuteDelta(_minuteStartReading!.Value, _latestReading!.Value, isFinal: true);
    }

    private void TrimExportHistoryLocked(Queue<PerformanceMinuteDelta>? history)
    {
        if (history == null) return;
        while (history.Count > _options.ExportCapacity)
            history.Dequeue();
    }

    private PerformanceMonitorMode WantedModeLocked()
    {
        if (_disposed) return PerformanceMonitorMode.None;
        PerformanceMonitorMode strongest = PerformanceMonitorMode.None;
        for (int i = 0; i < _subscriptions.Count; i++)
        {
            PerformanceMonitorMode candidate = _subscriptions[i].Current;
            if (candidate == PerformanceMonitorMode.Visible) return candidate;
            if (candidate > strongest) strongest = candidate;
        }
        return strongest;
    }

    private void ApplyStateLocked()
    {
        PerformanceMonitorMode wanted = WantedModeLocked();
        if (wanted != PerformanceMonitorMode.Visible)
        {
            _chartKey = null;
            _chartSeries = PerformanceSeries.Empty;
        }
        if (wanted == PerformanceMonitorMode.None)
        {
            StopActiveLocked();
            _mode = PerformanceMonitorMode.None;
            return;
        }

        bool wasInactive = _mode == PerformanceMonitorMode.None;
        _mode = wanted;
        if (wanted != PerformanceMonitorMode.Visible) StopWindowMaterialLoadLocked();
        if (wasInactive)
        {
            _ring ??= new PerformanceRing(_options.HistoryCapacity);
            _minuteHistory ??= new Queue<PerformanceMinuteDelta>(Math.Min(_options.ExportCapacity, 64));
            if (_activateGlobalCounters)
            {
                _workCountersActivation ??= PerformanceWorkCounters.ActivateShared();
                _phaseObserver ??= PerformanceDiagnostics.TryBeginPhaseObservation();
            }
            // Start a fresh delta baseline when reopening after a closed gap so CPU/disk deltas don't span idle closed hours.
            _previousReading = null;
            _minuteStartReading = null;
            _hasBaseline = false;
            _hasRates = false;
            _highUnattributedMinutes = 0;
            RestartTimerLocked(_options.SampleIntervalMs);
            return;
        }

        if (_sampleTimer == null || _sampleIntervalMs != _options.SampleIntervalMs)
            RestartTimerLocked(_options.SampleIntervalMs);
    }

    private void RestartTimerLocked(int intervalMs)
    {
        _sampleTimer?.Dispose();
        _sampleIntervalMs = intervalMs;
        int generation = ++_sampleGeneration;
        // A one-shot never accumulates callbacks while a process probe is slow. A new
        // generation waits for an existing probe to retire before entering the probe.
        _sampleTimer = _time.CreateTimer(state => OnSampleTick((int)state!), generation,
            _sampleInFlight ? Timeout.InfiniteTimeSpan : NextSampleDelayLocked(), Timeout.InfiniteTimeSpan);
    }

    private void StopActiveLocked()
    {
        SealPartialLocked();
        _sampleTimer?.Dispose();
        _sampleTimer = null;
        _sampleGeneration++;
        _recordingGeneration++;
        _gapReason = PerformanceGapReason.Inactive;
        _sampleGapAllowanceMs = 0;
        _workCountersActivation?.Dispose();
        _workCountersActivation = null;
        _phaseObserver?.Dispose();
        _phaseObserver = null;
        StopWindowMaterialLoadLocked();
    }

    private void SealPartialLocked()
    {
        if (BuildPartialRowLocked() is { } partial)
        {
            (_partialHistory ??= new Queue<PerformanceMinuteDelta>()).Enqueue(partial);
            TrimExportHistoryLocked(_partialHistory);
        }
        _minuteStartReading = null;
        _minuteStartPhases = _latestPhases = default;
    }

    private void StopWindowMaterialLoadLocked()
    {
        _windowMaterialLoad?.Dispose();
        _windowMaterialLoad = null;
        _windowMaterialLevel = WindowTransparencyLevel.None;
    }

    private TimeSpan NextSampleDelayLocked() => _previousReading == null
        ? TimeSpan.Zero : TimeSpan.FromMilliseconds(_sampleIntervalMs);

    private void OnSampleTick(int generation)
    {
        int recordingGeneration;
        lock (_gate)
        {
            if (_disposed || generation != _sampleGeneration || _mode == PerformanceMonitorMode.None || _sampleInFlight) return;
            _sampleInFlight = true;
            recordingGeneration = _recordingGeneration;
        }

        long started = _time.GetTimestamp();
        try { CaptureSample(generation, recordingGeneration); }
        finally
        {
            lock (_gate)
            {
                _sampleInFlight = false;
                // Retry a failed baseline on the normal cadence, not in a busy loop.
                if (_sampleTimer != null)
                {
                    TimeSpan interval = TimeSpan.FromMilliseconds(_sampleIntervalMs);
                    TimeSpan elapsed = _time.GetElapsedTime(started);
                    TimeSpan delay = generation != _sampleGeneration ? NextSampleDelayLocked()
                        : elapsed < interval ? interval - elapsed : interval;
                    _sampleTimer.Change(delay, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    private void CaptureSample(int generation, int recordingGeneration)
    {
        // Probe outside the lock so DownloadQueue / PluginWorkerManager / procfs locks never nest under _gate.
        PerformanceProbeReading current;
        try { current = _probe.Capture(); }
        catch (Exception) { return; }

        bool notifyVisible = false;
        lock (_gate)
        {
            if (_disposed || generation != _sampleGeneration || recordingGeneration != _recordingGeneration
                || _mode == PerformanceMonitorMode.None) return;
            _ring ??= new PerformanceRing(_options.HistoryCapacity);
            _minuteHistory ??= new Queue<PerformanceMinuteDelta>(Math.Min(_options.ExportCapacity, 64));

            if (_previousReading is { } last)
            {
                TimeSpan elapsed = current.Minute.Uptime - last.Minute.Uptime;
                if (elapsed <= TimeSpan.Zero) return;
                if (elapsed.TotalMilliseconds > _sampleIntervalMs * SampleGapTolerance + _sampleGapAllowanceMs)
                {
                    // This tick is the next baseline. Keep chart rates and TSV buckets on either side of the interruption.
                    SealPartialLocked();
                    _windowMaterialLoad?.Clear();
                    _recordingGeneration++;
                    recordingGeneration = _recordingGeneration;
                    if (_hasRates) _gapReason = PerformanceGapReason.Delayed;
                    _previousReading = null;
                    _hasRates = false;
                    _highUnattributedMinutes = 0;
                }
            }
            _sampleGapAllowanceMs = 0;
            _latestPhases = _phaseObserver?.SnapshotTotals() ?? default;

            if (_previousReading is not { } previous)
            {
                _previousReading = current;
                _minuteStartReading = current;
                _minuteStartPhases = _latestPhases;
                _minuteProcessReadContinuous = true;
                _latestReading = current;
                _recordingStartedUtc ??= current.Minute.TimestampUtc;
                _peakRssBytes = Math.Max(_peakRssBytes, Math.Max(current.PeakRssBytes, current.Minute.Runtime.WorkingSetBytes));
                _latestSample = PerformanceLiveSample.FromBaseline(current, _peakRssBytes);
                _hasBaseline = true;
            }
            else
            {
                double elapsedSeconds = (current.Minute.Uptime - previous.Minute.Uptime).TotalSeconds;
                double elapsedMs = elapsedSeconds * 1000.0;

                PerformanceWorkTotals workDelta = current.Minute.Work.Since(previous.Minute.Work);
                TransferMeterTotals transferDelta = current.Minute.Transfer.Since(previous.Minute.Transfer);
                long procCpuDeltaMs = Math.Max(0L, current.Minute.Runtime.CpuMs - previous.Minute.Runtime.CpuMs);
                double procCpuPct = PerformanceCpu.OneCorePercent(procCpuDeltaMs, elapsedMs);

                long rawRecheckBytes;
                if (current.Minute.MediaReads is { } actual && previous.Minute.MediaReads is { } baseline)
                {
                    var reads = actual.Since(baseline);
                    rawRecheckBytes = reads.Receipt + reads.Legacy;
                }
                else
                {
                    // Probes without block attribution report counts from completed work.
                    long workRecheckBytes = workDelta.RecheckBytes + workDelta.LegacyTargetBytes;
                    long queueRecheckBytes = Math.Max(0L, current.Verification.CompletedSessionBytes - previous.Verification.CompletedSessionBytes);
                    rawRecheckBytes = Math.Max(workRecheckBytes, queueRecheckBytes);
                }

                ProcessDiskReadDelta? processRead = elapsedSeconds > 0
                    ? current.Minute.ProcessDiskRead?.Since(previous.Minute.ProcessDiskRead) : null;
                if (processRead == null)
                {
                    _minuteProcessReadContinuous = false;
                    _highUnattributedMinutes = 0;
                }

                (double diskReadPerMin, double diskWritePerMin, double recheckPerMin, double? processReadPerMin) =
                    _ring.ComputeRollingPerMinuteRates(elapsedSeconds, transferDelta.DiskRead, transferDelta.DiskWritten,
                        rawRecheckBytes, processRead, recordingGeneration);

                PerformancePhaseSummary phaseSummary = PerformancePhaseSummary.FromSnapshot(_latestPhases);

                _peakRssBytes = Math.Max(_peakRssBytes, Math.Max(current.PeakRssBytes, current.Minute.Runtime.WorkingSetBytes));
                _peakCpuPct = Math.Max(_peakCpuPct, procCpuPct);
                _peakDiskReadPerMin = Math.Max(_peakDiskReadPerMin, diskReadPerMin);
                _peakRecheckPerMin = Math.Max(_peakRecheckPerMin, recheckPerMin);

                PerformanceLiveSample sample = new(
                    TimestampUtc: current.Minute.TimestampUtc,
                    UptimeSeconds: Math.Max(0L, (long)current.Minute.Uptime.TotalSeconds),
                    ElapsedSeconds: elapsedSeconds,
                    CpuPct: procCpuPct,
                    RssBytes: current.Minute.Runtime.WorkingSetBytes,
                    PeakRssBytes: _peakRssBytes,
                    ManagedHeapBytes: current.Minute.Runtime.HeapBytes,
                    ManagedLiveBytes: current.Minute.Runtime.LiveBytes,
                    ManagedCommittedBytes: current.Minute.Runtime.CommittedBytes,
                    ManagedLohBytes: current.Minute.Runtime.LohBytes,
                    GcGen0: current.Minute.Runtime.Gen0Collections,
                    GcGen1: current.Minute.Runtime.Gen1Collections,
                    GcGen2: current.Minute.Runtime.Gen2Collections,
                    DiskReadBytesPerMinute: diskReadPerMin,
                    DiskWriteBytesPerMinute: diskWritePerMin,
                    RecheckBytesPerMinute: recheckPerMin,
                    RawDiskReadBytes: transferDelta.DiskRead,
                    RawDiskWriteBytes: transferDelta.DiskWritten,
                    RawRecheckBytes: rawRecheckBytes,
                    ActiveDownloads: current.Minute.Queue.Active,
                    PendingDownloads: current.Minute.Queue.Pending,
                    WaitingAdmissionDownloads: current.Minute.Queue.WaitingAdmission,
                    ProcessThreads: current.Minute.Runtime.ProcessThreads,
                    ThreadPoolThreads: current.Minute.Runtime.ThreadPoolThreads,
                    ThreadPoolQueue: current.Minute.Runtime.ThreadPoolQueue,
                    WorkerProcesses: current.Minute.Workers.LiveProcesses,
                    WorkerSlots: current.Minute.Workers.ActiveSlots,
                    WorkerRssBytes: current.Minute.Workers.RssBytes,
                    WorkerTempBytes: current.Minute.Workers.TemporaryBytes,
                    Verification: current.Verification,
                    Phases: phaseSummary)
                {
                    RawProcessDiskRead = processRead,
                    ProcessDiskReadBytesPerMinute = processReadPerMin,
                    UptimeExactSeconds = current.Minute.Uptime.TotalSeconds,
                    RecordingGeneration = recordingGeneration,
                    GapReason = _gapReason
                };

                _windowMaterialLoad?.Observe(elapsedSeconds, procCpuPct, _sampleIntervalMs / 1000.0);
                _ring.Add(in sample);
                _gapReason = PerformanceGapReason.Inactive;
                _latestSample = sample;
                _previousReading = current;
                _latestReading = current;
                _hasBaseline = true;
                _hasRates = true;

                // Roll completed 60-second buckets into the TSV minute ring (identical format to MEOWCHAN_PERF_MINUTES_FILE).
                if (_minuteStartReading is { } minuteStart && current.Minute.Uptime - minuteStart.Minute.Uptime >= MinuteBucketSpan)
                {
                    PerformanceMinuteDelta minuteDelta = BuildMinuteDelta(minuteStart, current, isFinal: false);
                    double thresholdBytesPerMinute = _options.UnattributedReadThresholdMiB * 1048576.0;
                    _highUnattributedMinutes = minuteDelta.UnattributedDiskReadBytes is long bytes
                        && bytes * 60.0 / minuteDelta.ElapsedSeconds >= thresholdBytesPerMinute
                        ? Math.Min(_options.UnattributedReadMinutes, _highUnattributedMinutes + 1) : 0;
                    _minuteHistory.Enqueue(minuteDelta);
                    TrimExportHistoryLocked(_minuteHistory);
                    _minuteStartReading = current;
                    _minuteStartPhases = _latestPhases;
                    _minuteProcessReadContinuous = true;
                }
            }

            if (_mode == PerformanceMonitorMode.Visible)
            {
                if (_chartColumns > 0) ChartSeriesLocked(_chartColumns);
                notifyVisible = true;
            }
            else if (_mode == PerformanceMonitorMode.Hidden) Interlocked.Increment(ref _hiddenSamples);
        }

        if (notifyVisible)
        {
            Interlocked.Increment(ref _visibleNotifications);
            Sampled?.Invoke();
        }
    }

    private PerformanceMinuteDelta BuildMinuteDelta(PerformanceProbeReading start, PerformanceProbeReading end, bool isFinal)
    {
        PerformanceMinuteDelta delta = PerformanceMinuteDelta.Between(start.Minute, end.Minute, SampledPhaseDelta(), isFinal);
        return _minuteProcessReadContinuous ? delta : delta with { ProcessDiskRead = null };
    }

    private PerformancePhaseSnapshot SampledPhaseDelta()
    {
        // Use the totals at the same two sample times as the other TSV counters.
        // Reading the observer at export or pause time would include events during the gap.
        if (_latestPhases.Phases is not { Length: > 0 } phases || _minuteStartPhases.Phases is not { } start)
            return _latestPhases;

        var baseline = start.ToDictionary(phase => phase.Phase, StringComparer.Ordinal);
        List<PerformancePhaseTotal> delta = new(phases.Length);
        foreach (PerformancePhaseTotal phase in phases)
        {
            baseline.TryGetValue(phase.Phase, out PerformancePhaseTotal prior);
            long count = phase.Count - prior.Count;
            if (count > 0)
                delta.Add(new PerformancePhaseTotal(phase.Phase, count, Math.Max(0L, phase.DurationTicks - prior.DurationTicks),
                    MaxDurationTicks: 0, ValueSum: phase.ValueSum - prior.ValueSum));
        }
        return new PerformancePhaseSnapshot(_latestPhases.Frequency,
            Math.Max(0L, _latestPhases.TotalEvents - _minuteStartPhases.TotalEvents),
            Math.Max(0L, _latestPhases.OverflowEvents - _minuteStartPhases.OverflowEvents), delta.ToArray());
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _subscriptions.Clear();
            StopActiveLocked();
            _mode = PerformanceMonitorMode.None;
        }
    }
}
