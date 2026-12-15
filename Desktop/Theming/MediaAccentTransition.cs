using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;

namespace MeowChan.Desktop.Theming;

/// <summary>One color key whose value changes between two palettes.</summary>
internal readonly record struct AccentColorTransitionEntry(string Key, Color From, Color To);

/// <summary>
/// Pure interpolation helpers and timer-driven 200 ms brush transition animator for FX-06.
/// Mutates only the changed accent brushes in place (no ResourceDictionary swap per frame) and keeps no idle timer
/// running once a transition finishes, is cancelled or is disabled by <see cref="Motion.MotionPolicy"/>.
/// </summary>
internal static class MediaAccentTransition
{
    private const int FrameIntervalMs = 16;

    internal static double EaseOutCubic(double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        double inverse = 1.0 - clamped;
        return 1.0 - inverse * inverse * inverse;
    }

    internal static Color InterpolateColor(Color from, Color to, double progress)
    {
        double t = Math.Clamp(progress, 0.0, 1.0);
        return Color.FromArgb(
            Channel(from.A + (to.A - from.A) * t),
            Channel(from.R + (to.R - from.R) * t),
            Channel(from.G + (to.G - from.G) * t),
            Channel(from.B + (to.B - from.B) * t));
    }

    /// <summary>Returns only the palette keys whose colors actually differ between <paramref name="from"/> and <paramref name="to"/>.</summary>
    internal static IReadOnlyList<AccentColorTransitionEntry> DiffColors(
        IReadOnlyDictionary<string, Color> from,
        IReadOnlyDictionary<string, Color> to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var entries = new List<AccentColorTransitionEntry>();
        foreach (var (key, target) in to)
        {
            if (from.TryGetValue(key, out Color start) && start != target)
                entries.Add(new AccentColorTransitionEntry(key, start, target));
        }
        return entries;
    }

    internal static Dictionary<string, Color> InterpolateDiff(
        IReadOnlyList<AccentColorTransitionEntry> diff,
        double linearProgress)
    {
        ArgumentNullException.ThrowIfNull(diff);
        double eased = EaseOutCubic(linearProgress);
        var result = new Dictionary<string, Color>(diff.Count, StringComparer.Ordinal);
        foreach (AccentColorTransitionEntry entry in diff)
            result[entry.Key] = InterpolateColor(entry.From, entry.To, eased);
        return result;
    }

    private static byte Channel(double value) =>
        (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);

    internal sealed class Animator : IDisposable
    {
        private readonly Action<ThemeTokenTheme, IReadOnlyDictionary<string, Color>> _applyFrame;
        private readonly Action<ThemePalette> _commitFinal;
        private readonly Func<long> _timestamp;
        private readonly bool _enableTimer;
        private DispatcherTimer? _timer;
        private ThemePalette? _target;
        private IReadOnlyList<AccentColorTransitionEntry>? _diff;
        private Dictionary<string, Color>? _liveColors;
        private long _startedAt;
        private int _durationMs;
        private bool _running;
        private bool _disposed;

        internal Animator(
            Action<ThemeTokenTheme, IReadOnlyDictionary<string, Color>> applyFrame,
            Action<ThemePalette> commitFinal,
            Func<long>? timestamp = null,
            bool enableTimer = true)
        {
            _applyFrame = applyFrame ?? throw new ArgumentNullException(nameof(applyFrame));
            _commitFinal = commitFinal ?? throw new ArgumentNullException(nameof(commitFinal));
            _timestamp = timestamp ?? Stopwatch.GetTimestamp;
            _enableTimer = enableTimer;
        }

        internal bool IsRunning => _running && (!_enableTimer || _timer is { IsEnabled: true });

        internal void TransitionTo(ThemePalette fromPalette, ThemePalette toPalette, int durationMs, bool reducedMotion)
        {
            ArgumentNullException.ThrowIfNull(fromPalette);
            ArgumentNullException.ThrowIfNull(toPalette);
            if (_disposed) return;

            IReadOnlyDictionary<string, Color> startColors = _liveColors != null && _target?.Theme == toPalette.Theme
                ? MergeLiveStart(fromPalette.Colors, _liveColors)
                : fromPalette.Colors;

            StopTimer();

            IReadOnlyList<AccentColorTransitionEntry> diff = DiffColors(startColors, toPalette.Colors);
            if (reducedMotion || durationMs <= 0 || diff.Count == 0 || fromPalette.Theme != toPalette.Theme)
            {
                _liveColors = null;
                _target = null;
                _diff = null;
                _commitFinal(toPalette);
                return;
            }

            _target = toPalette;
            _diff = diff;
            _durationMs = durationMs;
            _startedAt = _timestamp();
            _liveColors = new Dictionary<string, Color>(diff.Count, StringComparer.Ordinal);
            foreach (AccentColorTransitionEntry entry in diff) _liveColors[entry.Key] = entry.From;
            _running = true;

            if (_enableTimer)
            {
                DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(FrameIntervalMs) };
                timer.Tick += OnTick;
                _timer = timer;
                timer.Start();
            }
        }

        internal void StepAt(long nowTimestamp)
        {
            if (_disposed || _target is not { } target || _diff is not { } diff) return;
            double elapsedMs = Stopwatch.GetElapsedTime(_startedAt, nowTimestamp).TotalMilliseconds;
            double linear = _durationMs <= 0 ? 1.0 : Math.Clamp(elapsedMs / _durationMs, 0.0, 1.0);
            if (linear >= 1.0)
            {
                StopTimer();
                _liveColors = null;
                _target = null;
                _diff = null;
                _commitFinal(target);
                return;
            }
            Dictionary<string, Color> frame = InterpolateDiff(diff, linear);
            _liveColors = frame;
            _applyFrame(target.Theme, frame);
        }

        internal void Stop()
        {
            StopTimer();
            _liveColors = null;
            _target = null;
            _diff = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }

        private void OnTick(object? sender, EventArgs e) => StepAt(_timestamp());

        private void StopTimer()
        {
            _running = false;
            if (_timer is not { } timer) return;
            timer.Stop();
            timer.Tick -= OnTick;
            _timer = null;
        }

        private static Dictionary<string, Color> MergeLiveStart(
            IReadOnlyDictionary<string, Color> baseColors,
            IReadOnlyDictionary<string, Color> liveColors)
        {
            var merged = new Dictionary<string, Color>(baseColors, StringComparer.Ordinal);
            foreach (var (key, color) in liveColors) merged[key] = color;
            return merged;
        }
    }
}
