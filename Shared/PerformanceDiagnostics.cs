using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MeowChan.Diagnostics;

internal sealed record PerformanceEvent(long Sequence, long Timestamp, int Thread, string Phase, string Outcome,
    long Request, string? Watch, string? Asset, long Epoch, long Revision, long Value);
internal sealed record PerformanceSnapshot(string RunId, string SourceHash, string FixtureHash, long Frequency,
    long StartedAt, long Dropped, PerformanceEvent[] Events);
internal readonly record struct PerformancePhaseTotal(string Phase, long Count, long DurationTicks,
    long MaxDurationTicks, long ValueSum);
internal readonly record struct PerformancePhaseSnapshot(long Frequency, long TotalEvents, long OverflowEvents,
    PerformancePhaseTotal[] Phases);

/// <summary>Opt-in bounded internal PF diagnostic sink. Compile ONCE in libmeowchan; all friends share that sink.
/// No file IO, callbacks, task scheduling or product locks. Benchmark traces may drop contended writes.
/// IDs are process-monotonic; combine with RunId across processes. Value units are defined by each phase.
/// Measure emits begin/end and its end Value is elapsed Stopwatch ticks (Frequency is in the snapshot).
/// An independent bounded <see cref="PhaseObserver"/> can aggregate counts and durations for per-minute logs
/// without allocating per event or conflicting with <see cref="BeginRun"/>.</summary>
internal static class PerformanceDiagnostics
{
    private static DiagnosticRun? _current;
    private static PhaseObserver? _phaseObserver;
    private static long _id;
    internal static long NextId() => Interlocked.Increment(ref _id);
    internal static bool Enabled => Volatile.Read(ref _current) != null;
    internal static bool HasPhaseObserver => Volatile.Read(ref _phaseObserver) != null;
    internal static bool AnyActive => Volatile.Read(ref _current) != null || Volatile.Read(ref _phaseObserver) != null;

    internal static DiagnosticRun BeginRun(string runId, string sourceHash, string fixtureHash, int capacity = 16384,
        bool countEveryEvent = false)
    {
        if (capacity < 16 || capacity > 262144) throw new ArgumentOutOfRangeException(nameof(capacity));
        DiagnosticRun run = new(runId, sourceHash, fixtureHash, capacity, countEveryEvent);
        if (Interlocked.CompareExchange(ref _current, run, null) != null)
            throw new InvalidOperationException("A performance diagnostic run is already active.");
        return run;
    }

    internal static PhaseObserver? TryBeginPhaseObservation(int maxPhases = PhaseObserver.DefaultMaxPhases)
    {
        if (maxPhases < PhaseObserver.MinMaxPhases || maxPhases > PhaseObserver.MaxMaxPhases)
            throw new ArgumentOutOfRangeException(nameof(maxPhases));
        PhaseObserver? observer = new(maxPhases);
        try
        {
            if (Interlocked.CompareExchange(ref _phaseObserver, observer, null) != null) return null;
            PhaseObserver active = observer;
            observer = null;
            return active;
        }
        finally { observer?.Dispose(); }
    }

    internal static void Record(string phase, string outcome = "", long request = 0, string? watch = null,
        string? asset = null, long epoch = 0, long revision = 0, long value = 0)
    {
        DiagnosticRun? run = Volatile.Read(ref _current);
        run?.Record(phase, outcome, request, watch, asset, epoch, revision, value);
        PhaseObserver? observer = Volatile.Read(ref _phaseObserver);
        observer?.RecordValue(phase, value);
    }

    internal static Measurement Measure(string phase, long request = 0, string? watch = null,
        string? asset = null, long epoch = 0, long revision = 0)
    {
        DiagnosticRun? run = Volatile.Read(ref _current);
        PhaseObserver? observer = Volatile.Read(ref _phaseObserver);
        return run == null && observer == null
            ? default
            : new(run, observer, phase, request, watch, asset, epoch, revision);
    }

    internal struct Measurement : IDisposable
    {
        private DiagnosticRun? _run;
        private PhaseObserver? _observer;
        private readonly string? _phase;
        private readonly long _request, _epoch, _revision, _start;
        private readonly string? _watch, _asset;
        internal Measurement(DiagnosticRun? run, PhaseObserver? observer, string phase, long request, string? watch,
            string? asset, long epoch, long revision)
        {
            _run = run; _observer = observer; _phase = phase; _request = request; _watch = watch; _asset = asset;
            _epoch = epoch; _revision = revision;
            _start = Stopwatch.GetTimestamp();
            run?.Record(phase, "begin", request, watch, asset, epoch, revision, 0);
        }
        public void Dispose()
        {
            DiagnosticRun? run = _run != null ? Interlocked.Exchange(ref _run, null) : null;
            PhaseObserver? observer = _observer != null ? Interlocked.Exchange(ref _observer, null) : null;
            if (run == null && observer == null) return;
            long elapsed = Stopwatch.GetTimestamp() - _start;
            string phase = _phase ?? "";
            run?.Record(phase, "end", _request, _watch, _asset, _epoch, _revision, elapsed);
            observer?.RecordDuration(phase, elapsed);
        }
    }

    internal sealed class PhaseObserver : IDisposable
    {
        internal const int MinMaxPhases = 8;
        internal const int DefaultMaxPhases = 128;
        internal const int MaxMaxPhases = 512;
        internal const string OverflowPhase = "other";

        private sealed class Bucket
        {
            internal long Count, DurationTicks, MaxDurationTicks, WindowMaxDurationTicks, ValueSum;
        }

        private readonly int _maxPhases;
        private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
        private readonly Bucket _overflow = new();
        private readonly object _registrationGate = new();
        private readonly object _deltaGate = new();
        private readonly Dictionary<string, (long Count, long DurationTicks, long ValueSum)> _previous = new(StringComparer.Ordinal);
        private long _totalEvents, _overflowEvents, _previousTotalEvents, _previousOverflowEvents;
        private int _bucketCount, _disposed;

        internal PhaseObserver(int maxPhases) => _maxPhases = maxPhases;

        internal void RecordValue(string phase, long value)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Bucket bucket = ResolveBucket(phase, out bool overflow);
            Interlocked.Increment(ref _totalEvents);
            if (overflow) Interlocked.Increment(ref _overflowEvents);
            Interlocked.Increment(ref bucket.Count);
            if (value != 0) Interlocked.Add(ref bucket.ValueSum, value);
        }

        internal void RecordDuration(string phase, long elapsedTicks)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Bucket bucket = ResolveBucket(phase, out bool overflow);
            Interlocked.Increment(ref _totalEvents);
            if (overflow) Interlocked.Increment(ref _overflowEvents);
            Interlocked.Increment(ref bucket.Count);
            long ticks = Math.Max(0L, elapsedTicks);
            if (ticks > 0)
            {
                Interlocked.Add(ref bucket.DurationTicks, ticks);
                UpdateMax(ref bucket.MaxDurationTicks, ticks);
                UpdateMax(ref bucket.WindowMaxDurationTicks, ticks);
            }
        }

        internal PerformancePhaseSnapshot SnapshotTotals()
        {
            List<PerformancePhaseTotal> phases = new(_buckets.Count + 1);
            foreach (KeyValuePair<string, Bucket> entry in _buckets)
            {
                Bucket b = entry.Value;
                long count = Volatile.Read(ref b.Count);
                if (count > 0)
                    phases.Add(new(entry.Key, count, Volatile.Read(ref b.DurationTicks),
                        Volatile.Read(ref b.MaxDurationTicks), Volatile.Read(ref b.ValueSum)));
            }
            long overflowCount = Volatile.Read(ref _overflow.Count);
            if (overflowCount > 0)
                phases.Add(new(OverflowPhase, overflowCount, Volatile.Read(ref _overflow.DurationTicks),
                    Volatile.Read(ref _overflow.MaxDurationTicks), Volatile.Read(ref _overflow.ValueSum)));
            return new(Stopwatch.Frequency, Volatile.Read(ref _totalEvents), Volatile.Read(ref _overflowEvents), phases.ToArray());
        }

        // The session monitor owns two reusable buffers for the latest sample and the start of its TSV bucket.
        internal (int Count, long TotalEvents, long OverflowEvents) CopyTotals(Span<PerformancePhaseTotal> phases)
        {
            int count = 0;
            foreach (KeyValuePair<string, Bucket> entry in _buckets)
                Copy(entry.Key, entry.Value, phases, ref count);
            Copy(OverflowPhase, _overflow, phases, ref count);
            return (count, Volatile.Read(ref _totalEvents), Volatile.Read(ref _overflowEvents));

            static void Copy(string phase, Bucket bucket, Span<PerformancePhaseTotal> destination, ref int index)
            {
                long events = Volatile.Read(ref bucket.Count);
                if (events > 0)
                    destination[index++] = new(phase, events, Volatile.Read(ref bucket.DurationTicks),
                        Volatile.Read(ref bucket.MaxDurationTicks), Volatile.Read(ref bucket.ValueSum));
            }
        }

        internal PerformancePhaseSnapshot TakeDelta()
        {
            lock (_deltaGate)
            {
                long totalEvents = Volatile.Read(ref _totalEvents);
                long overflowEvents = Volatile.Read(ref _overflowEvents);
                long deltaTotal = Math.Max(0L, totalEvents - _previousTotalEvents);
                long deltaOverflow = Math.Max(0L, overflowEvents - _previousOverflowEvents);
                _previousTotalEvents = totalEvents;
                _previousOverflowEvents = overflowEvents;

                List<PerformancePhaseTotal> phases = new(_buckets.Count + 1);
                foreach (KeyValuePair<string, Bucket> entry in _buckets)
                    AddDelta(phases, entry.Key, entry.Value);
                AddDelta(phases, OverflowPhase, _overflow);
                return new(Stopwatch.Frequency, deltaTotal, deltaOverflow, phases.ToArray());
            }
        }

        /// <summary>Non-destructive snapshot of phase activity since the last <see cref="TakeDelta"/> call.</summary>
        internal PerformancePhaseSnapshot PeekDelta()
        {
            lock (_deltaGate)
            {
                long totalEvents = Volatile.Read(ref _totalEvents);
                long overflowEvents = Volatile.Read(ref _overflowEvents);
                long deltaTotal = Math.Max(0L, totalEvents - _previousTotalEvents);
                long deltaOverflow = Math.Max(0L, overflowEvents - _previousOverflowEvents);

                List<PerformancePhaseTotal> phases = new(_buckets.Count + 1);
                foreach (KeyValuePair<string, Bucket> entry in _buckets)
                    AddPeekDelta(phases, entry.Key, entry.Value);
                AddPeekDelta(phases, OverflowPhase, _overflow);
                return new(Stopwatch.Frequency, deltaTotal, deltaOverflow, phases.ToArray());
            }
        }

        private void AddDelta(List<PerformancePhaseTotal> into, string phase, Bucket bucket)
        {
            long count = Volatile.Read(ref bucket.Count);
            long duration = Volatile.Read(ref bucket.DurationTicks);
            long valueSum = Volatile.Read(ref bucket.ValueSum);
            long windowMax = Interlocked.Exchange(ref bucket.WindowMaxDurationTicks, 0);
            _previous.TryGetValue(phase, out (long Count, long DurationTicks, long ValueSum) earlier);
            long deltaCount = Math.Max(0L, count - earlier.Count);
            long deltaDuration = Math.Max(0L, duration - earlier.DurationTicks);
            long deltaValue = valueSum - earlier.ValueSum;
            _previous[phase] = (count, duration, valueSum);
            if (deltaCount > 0) into.Add(new(phase, deltaCount, deltaDuration, windowMax, deltaValue));
        }

        private void AddPeekDelta(List<PerformancePhaseTotal> into, string phase, Bucket bucket)
        {
            long count = Volatile.Read(ref bucket.Count);
            long duration = Volatile.Read(ref bucket.DurationTicks);
            long valueSum = Volatile.Read(ref bucket.ValueSum);
            long windowMax = Volatile.Read(ref bucket.WindowMaxDurationTicks);
            _previous.TryGetValue(phase, out (long Count, long DurationTicks, long ValueSum) earlier);
            long deltaCount = Math.Max(0L, count - earlier.Count);
            long deltaDuration = Math.Max(0L, duration - earlier.DurationTicks);
            long deltaValue = valueSum - earlier.ValueSum;
            if (deltaCount > 0) into.Add(new(phase, deltaCount, deltaDuration, windowMax, deltaValue));
        }

        private Bucket ResolveBucket(string? phase, out bool overflow)
        {
            if (string.IsNullOrWhiteSpace(phase)) { overflow = true; return _overflow; }
            if (phase.Length <= 128 && _buckets.TryGetValue(phase, out Bucket? existing))
            {
                overflow = false;
                return existing;
            }
            string key = phase.Length > 128 ? phase[..128] : phase;
            if (string.Equals(key, OverflowPhase, StringComparison.Ordinal)) { overflow = true; return _overflow; }
            if (_buckets.TryGetValue(key, out existing)) { overflow = false; return existing; }
            lock (_registrationGate)
            {
                if (_buckets.TryGetValue(key, out existing)) { overflow = false; return existing; }
                if (_bucketCount >= _maxPhases) { overflow = true; return _overflow; }
                Bucket created = new();
                _buckets[key] = created;
                _bucketCount++;
                overflow = false;
                return created;
            }
        }

        private static void UpdateMax(ref long location, long value)
        {
            long current = Volatile.Read(ref location);
            while (value > current)
            {
                long observed = Interlocked.CompareExchange(ref location, value, current);
                if (observed == current) return;
                current = observed;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Interlocked.CompareExchange(ref _phaseObserver, null, this);
        }
    }

    internal sealed class DiagnosticRun : IDisposable
    {
        private readonly object _sync = new();
        private readonly PerformanceEvent?[] _events;
        private readonly string _run, _source, _fixture;
        private readonly bool _countEveryEvent;
        private readonly long _start = Stopwatch.GetTimestamp();
        private long _sequence, _dropped;
        private int _count, _next, _disposed;
        internal DiagnosticRun(string run, string source, string fixture, int capacity, bool countEveryEvent)
        {
            _run = Limit(run) ?? ""; _source = Limit(source) ?? ""; _fixture = Limit(fixture) ?? "";
            _events = new PerformanceEvent[capacity];
            _countEveryEvent = countEveryEvent;
        }
        private static string? Limit(string? text) => text?.Length > 256 ? text[..256] : text;
        internal void Record(string phase, string outcome, long request, string? watch, string? asset, long epoch, long revision, long value)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            // Correctness tests use lossless collection. Timed traces keep the non-blocking path.
            if (_countEveryEvent) Monitor.Enter(_sync);
            else if (!Monitor.TryEnter(_sync)) { Interlocked.Increment(ref _dropped); return; }
            try
            {
                if (_disposed != 0) return;
                _events[_next] = new(++_sequence, Stopwatch.GetTimestamp(), Environment.CurrentManagedThreadId,
                    Limit(phase) ?? "", Limit(outcome) ?? "", request, Limit(watch), Limit(asset), epoch, revision, value);
                _next = (_next + 1) % _events.Length;
                if (_count == _events.Length) Interlocked.Increment(ref _dropped); else _count++;
            }
            finally { Monitor.Exit(_sync); }
        }
        internal PerformanceSnapshot Snapshot()
        {
            lock (_sync)
            {
                PerformanceEvent[] result = new PerformanceEvent[_count];
                int first = (_next - _count + _events.Length) % _events.Length;
                for (int i = 0; i < result.Length; i++) result[i] = _events[(first + i) % _events.Length]!;
                return new(_run, _source, _fixture, Stopwatch.Frequency, _start, Interlocked.Read(ref _dropped), result);
            }
        }
        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            Interlocked.CompareExchange(ref _current, null, this);
        }
    }
}
