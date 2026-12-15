using System;
using System.Diagnostics;

namespace MeowChan.Desktop;

// Enabled only by the scroll benchmark, on its dispatcher. Phases can nest
// (for example a tile bind inside Measure), so their times are inclusive.
internal sealed class ScrollWorkProbe : IDisposable
{
    internal enum Phase
    {
        Measure, Arrange, Template, Bind, ThumbnailViewport, ThumbnailRequest, ThumbnailCacheHit,
        ThumbnailUnavailable, ThumbnailPresent, BadgePlan, BadgeRender, PostRowMeasure, VideoSlot, Count
    }

    [ThreadStatic] private static ScrollWorkProbe? _active;
    private readonly Sample[] _samples = new Sample[(int)Phase.Count];

    internal ScrollWorkProbe() => _active = this;
    internal Sample this[Phase phase] => _samples[(int)phase];

    internal static Timing Measure(Phase phase) => new(_active, phase);

    internal static void Count(Phase phase)
    {
        if (_active is { } probe) probe._samples[(int)phase].Calls++;
    }

    public void Dispose() => _active = null;

    internal struct Sample
    {
        internal int Calls;
        internal long Ticks;
        internal long Bytes;
        internal readonly double Milliseconds => (double)Ticks * 1000 / Stopwatch.Frequency;
    }

    internal readonly struct Timing : IDisposable
    {
        private readonly ScrollWorkProbe? _probe;
        private readonly Phase _phase;
        private readonly long _start, _bytes;

        internal Timing(ScrollWorkProbe? probe, Phase phase)
        {
            _probe = probe;
            _phase = phase;
            _start = probe is null ? 0 : Stopwatch.GetTimestamp();
            _bytes = probe is null ? 0 : GC.GetAllocatedBytesForCurrentThread();
        }

        public void Dispose()
        {
            if (_probe is null) return;
            ref Sample sample = ref _probe._samples[(int)_phase];
            sample.Calls++;
            sample.Ticks += Stopwatch.GetTimestamp() - _start;
            sample.Bytes += GC.GetAllocatedBytesForCurrentThread() - _bytes;
        }
    }
}
