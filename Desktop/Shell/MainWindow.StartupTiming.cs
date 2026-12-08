using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using MeowChan.Desktop;

namespace MeowChan;

// Fixed, one-shot slots are independent of the best-effort performance ring and its snapshot
// lock. No IO, callbacks or waiting on the UI or host startup threads. Zero means unobserved.
internal enum StartupTimingPoint
{
    HostBegin, HostEnd, WindowFactoryBegin, WindowFactoryEnd, ConstructorBegin, ConstructorEnd,
    TrayBegin, TrayEnd, Opened, ShellBatchRendered, HistoricalRowsObserved, HistoricalBatchRendered,
    CatalogReadable, ReadyProjection, ShellRestoreCompleted,
    DownloadsOffered, ArchiveOffered, MediaOffered, RulesOffered, SourcesOffered,
    DiagnosticsOffered, PluginsOffered, SettingsOffered,
    PluginsReady, TaggingOffered, BooruOffered, StatusOffered, Count
}

internal sealed class StartupTimingTrace
{
    private readonly long[] _timestamps = new long[(int)StartupTimingPoint.Count];
    private readonly ConcurrentDictionary<string, long> _namedMarks = new(StringComparer.Ordinal);
    private long _uiMaxGapBits;

    internal void Mark(StartupTimingPoint point) => MarkAt(point, Stopwatch.GetTimestamp());
    internal void MarkAt(StartupTimingPoint point, long timestamp) =>
        Interlocked.CompareExchange(ref _timestamps[(int)point], timestamp, 0);
    internal long? Read(StartupTimingPoint point)
    {
        long timestamp = Interlocked.Read(ref _timestamps[(int)point]);
        return timestamp == 0 ? null : timestamp;
    }
    internal long?[] Snapshot()
    {
        long?[] snapshot = new long?[(int)StartupTimingPoint.Count];
        for (int i = 0; i < snapshot.Length; i++) snapshot[i] = Read((StartupTimingPoint)i);
        return snapshot;
    }

    internal bool MarkNamed(string name) => MarkNamedAt(name, Stopwatch.GetTimestamp());
    internal bool MarkNamedAt(string name, long timestamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _namedMarks.TryAdd(name, timestamp);
    }
    internal long? ReadNamed(string name) =>
        _namedMarks.TryGetValue(name, out long timestamp) ? timestamp : null;
    internal IReadOnlyDictionary<string, long> SnapshotNamed() =>
        new Dictionary<string, long>(_namedMarks, StringComparer.Ordinal);

    internal void RecordUiGapMs(double gapMs)
    {
        if (!double.IsFinite(gapMs) || gapMs < 0) return;
        while (true)
        {
            long observedBits = Interlocked.Read(ref _uiMaxGapBits);
            double observed = BitConverter.Int64BitsToDouble(observedBits);
            if (gapMs <= observed) return;
            long nextBits = BitConverter.DoubleToInt64Bits(gapMs);
            if (Interlocked.CompareExchange(ref _uiMaxGapBits, nextBits, observedBits) == observedBits) return;
        }
    }

    internal double UiMaxGapMs => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _uiMaxGapBits));

    internal static double? Milliseconds(long? from, long? to, long frequency) =>
        from is long start && to is long end ? (end - start) * 1000.0 / frequency : null;
}

// This handoff must not initialize MainWindow: its static UI resources require Avalonia's
// render service, while the opt-in harness installs the trace before platform setup.
internal static class StartupTimingRegistry
{
    private static StartupTimingTrace? _current;
    internal static StartupTimingTrace? Current
    {
        get => Volatile.Read(ref _current);
        set => Volatile.Write(ref _current, value);
    }
}

public partial class MainWindow
{
    private bool _startupTimingAttached;
    private int _startupTimingReady;
    private readonly ConcurrentDictionary<string, byte> _recordedStartupMarks = new(StringComparer.Ordinal);
    private System.Threading.Timer? _startupUiGapTimer;
    private int _startupUiGapProbePending;
    private int _startupUiGapFinished;
    private long _startupUiGapPostedAt;
    private long _startupUiMaxGapBits;
    private Action? _startupUiGapCallback;

    internal double StartupUiMaxGapMsForTests => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _startupUiMaxGapBits));

    internal static string StartupPageKey(WorkspacePage page) => page switch
    {
        WorkspacePage.Archive => Config.LastWorkspacePageArchive,
        WorkspacePage.Media => Config.LastWorkspacePageMedia,
        WorkspacePage.Tagging => Config.LastWorkspacePageTagging,
        WorkspacePage.Booru => Config.LastWorkspacePageBooru,
        WorkspacePage.Rules => Config.LastWorkspacePageRules,
        WorkspacePage.Sources => Config.LastWorkspacePageSources,
        WorkspacePage.Status => Config.LastWorkspacePageStatus,
        WorkspacePage.Settings => Config.LastWorkspacePageSettings,
        _ => Config.LastWorkspacePageDownloads
    };

    private static void RecordStartupTiming(StartupTimingPoint point) => StartupTimingRegistry.Current?.Mark(point);

    private void RecordNamedStartupMark(string mark, string diagnosticCategory, string diagnosticDetail)
    {
        StartupTimingRegistry.Current?.MarkNamed(mark);
        if (_recordedStartupMarks.TryAdd(mark, 0))
        {
            _session.Startup?.Mark(mark);
            MeowChan.Diagnostics.PerformanceDiagnostics.Record(diagnosticCategory, diagnosticDetail);
        }
    }

    internal void RecordStartupPageShown(WorkspacePage page)
    {
        string key = StartupPageKey(page);
        RecordNamedStartupMark("page-shown:" + key, "startup.page-shown", key);
    }

    internal void RecordStartupInputAccepted(WorkspacePage page)
    {
        string key = StartupPageKey(page);
        RecordNamedStartupMark("input-accepted:" + key, "startup.input-accepted", key);
    }

    internal void RecordWarmstartBound(string section)
    {
        if (string.IsNullOrWhiteSpace(section)) return;
        string normalized = section.Trim().ToLowerInvariant();
        RecordNamedStartupMark("warmstart-bound:" + normalized, "startup.warmstart-bound", normalized);
    }

    internal void RecordLivePromoted(string section)
    {
        if (string.IsNullOrWhiteSpace(section)) return;
        string normalized = section.Trim().ToLowerInvariant();
        RecordNamedStartupMark("live-promoted:" + normalized, "startup.live-promoted", normalized);
    }

    /// <summary>
    /// Marks <c>input-accepted:&lt;page&gt;</c> after the effect of a synthetic input has committed to a frame
    /// (or after a background UI turn when no compositor is attached).
    /// </summary>
    internal async Task<bool> ObserveStartupInputAcceptedNextFrameAsync(WorkspacePage page)
    {
        if (_isClosing) return false;
        if (IsVisible && WindowState != WindowState.Minimized
            && ElementComposition.GetElementVisual(this)?.Compositor is { } compositor)
        {
            try
            {
                var batch = compositor.RequestCompositionBatchCommitAsync();
                await batch.Rendered.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { return false; }
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        }
        if (_isClosing) return false;
        RecordStartupInputAccepted(page);
        return true;
    }

    private void RecordLocalUiGapMs(double gapMs)
    {
        if (!double.IsFinite(gapMs) || gapMs < 0) return;
        StartupTimingRegistry.Current?.RecordUiGapMs(gapMs);
        while (true)
        {
            long observedBits = Interlocked.Read(ref _startupUiMaxGapBits);
            double observed = BitConverter.Int64BitsToDouble(observedBits);
            if (gapMs <= observed) return;
            long nextBits = BitConverter.DoubleToInt64Bits(gapMs);
            if (Interlocked.CompareExchange(ref _startupUiMaxGapBits, nextBits, observedBits) == observedBits) return;
        }
    }

    private void StartStartupUiGapSampling()
    {
        if (_isClosing || Volatile.Read(ref _startupUiGapFinished) != 0 || _startupUiGapTimer != null) return;
        if (_session.Startup == null && StartupTimingRegistry.Current == null
            && !MeowChan.Diagnostics.PerformanceDiagnostics.Enabled) return;
        _startupUiGapCallback ??= CompleteStartupUiGapProbe;
        Closed += OnStartupUiGapWindowClosed;
        _startupUiGapTimer = new System.Threading.Timer(PostStartupUiGapProbe, null,
            TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10));
    }

    private void OnStartupUiGapWindowClosed(object? sender, EventArgs args) => StopStartupUiGapSampling();

    private void PostStartupUiGapProbe(object? state)
    {
        if (_isClosing || Volatile.Read(ref _startupUiGapFinished) != 0) return;
        if (Interlocked.CompareExchange(ref _startupUiGapProbePending, 1, 0) != 0) return;
        Volatile.Write(ref _startupUiGapPostedAt, Stopwatch.GetTimestamp());
        try { Dispatcher.UIThread.Post(_startupUiGapCallback!, DispatcherPriority.Input); }
        catch
        {
            Volatile.Write(ref _startupUiGapProbePending, 0);
        }
    }

    private void CompleteStartupUiGapProbe()
    {
        long posted = Volatile.Read(ref _startupUiGapPostedAt);
        Volatile.Write(ref _startupUiGapProbePending, 0);
        if (posted == 0) return;
        double gapMs = Stopwatch.GetElapsedTime(posted).TotalMilliseconds;
        RecordLocalUiGapMs(gapMs);
    }

    private void StopStartupUiGapSampling()
    {
        Closed -= OnStartupUiGapWindowClosed;
        System.Threading.Timer? timer = Interlocked.Exchange(ref _startupUiGapTimer, null);
        timer?.Dispose();
    }

    private void FinishStartupUiGapSampling()
    {
        if (Interlocked.Exchange(ref _startupUiGapFinished, 1) != 0) return;
        StopStartupUiGapSampling();
        if (Volatile.Read(ref _startupUiGapProbePending) != 0)
        {
            long posted = Volatile.Read(ref _startupUiGapPostedAt);
            if (posted != 0) RecordLocalUiGapMs(Stopwatch.GetElapsedTime(posted).TotalMilliseconds);
        }
        double maxGapMs = StartupUiMaxGapMsForTests;
        StartupTimingRegistry.Current?.MarkNamed("ui-max-gap");
        if (_recordedStartupMarks.TryAdd("ui-max-gap", 0))
        {
            _session.Startup?.Mark("ui-max-gap", maxGapMs);
            MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.ui-max-gap", "observed",
                value: (long)Math.Round(maxGapMs * 1000.0));
        }
    }

    private void AttachStartupTiming()
    {
        if (StartupTimingRegistry.Current == null) return;
        _startupTimingAttached = true;
        _session.CatalogReadableChanged += RecordStartupCatalogReadable;
        _session.PluginsReadyChanged += RecordStartupPluginsReady;
        _session.ProjectionPublished += RecordStartupReady;
        Closed += OnStartupTimingClosed;
    }

    private void RecordStartupCatalogReadable() => RecordStartupTiming(StartupTimingPoint.CatalogReadable);

    private void RecordStartupPluginsReady() => RecordStartupTiming(StartupTimingPoint.PluginsReady);

    private void RecordStartupReady()
    {
        // Observer time of the first published Ready projection, not the host's private state
        // assignment or the later propagation of shell commands. A projection may be stale.
        if (_session.Projection.View.State == DesktopSessionState.Ready
            && Interlocked.Exchange(ref _startupTimingReady, 1) == 0)
            RecordStartupTiming(StartupTimingPoint.ReadyProjection);
    }

    private void OnStartupTimingClosed(object? sender, EventArgs args) => DetachStartupTiming();

    private void DetachStartupTiming()
    {
        StopStartupUiGapSampling();
        if (!_startupTimingAttached) return;
        _startupTimingAttached = false;
        _session.CatalogReadableChanged -= RecordStartupCatalogReadable;
        _session.PluginsReadyChanged -= RecordStartupPluginsReady;
        _session.ProjectionPublished -= RecordStartupReady;
        Closed -= OnStartupTimingClosed;
    }

    internal Task StartupTimingRestoreTask => _restoreTask;
    internal StartupTimingGates ReadStartupTimingGates() => new(_selectedPage.ToString(), _restoreCompleted,
        WorkspaceCommandBusy, WorkspaceEditorBusy, UrlInput.IsEnabled, AddUrlButton.IsEnabled,
        _settingsEditor?.IsAvailable == true, _settingsEditor?.IsEditable == true,
        _rulesPage?.IsAvailable == true, _rulesPage?.IsEditable == true,
        _trayIcon != null, _trayIcon?.NativeMenuExporter != null);

    internal sealed record StartupTimingGates(string SelectedPage, bool RestoreCompleted, bool CommandBusy,
        bool EditorBusy, bool UrlInputEnabled, bool AddUrlEnabled, bool SettingsAvailable,
        bool SettingsEditable, bool RulesAvailable, bool RulesEditable, bool TrayIconAlive, bool TrayMenuExporterAvailable);
}
