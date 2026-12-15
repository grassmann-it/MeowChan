using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Serilog;

namespace MeowChan.Desktop.Performance;

/// <summary>Opt-in timing of Avalonia render passes during a series of real scroll offsets.</summary>
internal sealed class WindowMaterialScrollTrace : IDisposable
{
    private const int SampleLimit = 8192;
    private static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(450);
    // Include the last offset's render while excluding the separate idle restore.
    private static readonly TimeSpan RenderTail = TimeSpan.FromMilliseconds(100);
    private readonly MeterListener _listener = new();
    private readonly DispatcherTimer _idleTimer = new(DispatcherPriority.Background);
    private readonly object _gate = new();
    private readonly List<(long Timestamp, double RenderMs)> _samples = [];
    private string? _surface;
    private WindowMaterialPreferences _preferences;
    private WindowTransparencyLevel _initialLevel;
    private WindowTransparencyLevel _scrollLevel;
    private long _lastOffset;
    private int _offsets;
    private double _distance;
    private bool _acceptSamples;

    private WindowMaterialScrollTrace()
    {
        _idleTimer.Tick += OnIdle;
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (WindowMaterialLoadMonitor.IsRenderTime(instrument)) listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<double>((_, milliseconds, _, _) =>
        {
            lock (_gate)
            {
                if (_acceptSamples && _samples.Count < SampleLimit)
                    _samples.Add((Stopwatch.GetTimestamp(), milliseconds));
            }
        });
        _listener.Start();
    }

    internal static WindowMaterialScrollTrace? TryStart() =>
        Environment.GetEnvironmentVariable("MEOWCHAN_MATERIAL_SCROLL_TRACE") == "1" ? new() : null;

    internal void ObserveScroll(string surface, Vector delta, WindowMaterialPreferences preferences,
        WindowTransparencyLevel before, WindowTransparencyLevel during)
    {
        long now = Stopwatch.GetTimestamp();
        if (_surface != null && (_surface != surface || _preferences != preferences
            || Stopwatch.GetElapsedTime(_lastOffset, now) >= Idle))
            Flush();
        if (_surface == null)
        {
            _surface = surface;
            _preferences = preferences;
            _initialLevel = before;
            lock (_gate) _acceptSamples = true;
            _idleTimer.Interval = Idle;
            _idleTimer.Start();
        }
        _scrollLevel = during;
        _lastOffset = now;
        _offsets++;
        _distance += Math.Abs(delta.X) + Math.Abs(delta.Y);
    }

    private void OnIdle(object? sender, EventArgs e)
    {
        _idleTimer.Stop();
        TimeSpan remaining = Idle - Stopwatch.GetElapsedTime(_lastOffset);
        if (remaining <= TimeSpan.Zero) Flush();
        else
        {
            _idleTimer.Interval = remaining;
            _idleTimer.Start();
        }
    }

    private void Flush()
    {
        _idleTimer.Stop();
        if (_surface == null) return;
        (long Timestamp, double RenderMs)[] frames;
        bool capped;
        lock (_gate)
        {
            _acceptSamples = false;
            capped = _samples.Count == SampleLimit;
            frames = _samples.Where(frame => Stopwatch.GetElapsedTime(_lastOffset, frame.Timestamp).TotalMilliseconds
                - frame.RenderMs <= RenderTail.TotalMilliseconds).ToArray();
            _samples.Clear();
        }
        double[] durations = frames.Select(frame => frame.RenderMs).Order().ToArray();
        double[] intervals = frames.Zip(frames.Skip(1),
            (previous, next) => Stopwatch.GetElapsedTime(previous.Timestamp, next.Timestamp).TotalMilliseconds).Order().ToArray();
        Log.Debug("Material scroll {Surface}: mode={Mode} activityPause={ActivityPause} delayMs={RestoreDelayMs} " +
            "before={InitialLevel} during={ScrollLevel} offsets={Offsets} distanceDip={DistanceDip:F1} " +
            "passes={Passes} capped={Capped} renderP50Ms={RenderP50Ms:F2} renderP95Ms={RenderP95Ms:F2} " +
            "intervalP50Ms={IntervalP50Ms:F2} intervalP95Ms={IntervalP95Ms:F2}",
            _surface, _preferences.Mode, _preferences.PauseDuringActivity, _preferences.RestoreDelayMs, _initialLevel, _scrollLevel,
            _offsets, _distance, frames.Length, capped, Percentile(durations, 0.5), Percentile(durations, 0.95),
            Percentile(intervals, 0.5), Percentile(intervals, 0.95));
        _surface = null;
        _offsets = 0;
        _distance = 0;
    }

    private static double? Percentile(double[] sorted, double fraction) =>
        sorted.Length == 0 ? null : sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];

    public void Dispose()
    {
        _listener.Dispose();
        Flush();
        _idleTimer.Tick -= OnIdle;
    }
}
