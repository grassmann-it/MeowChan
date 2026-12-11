using System;
using System.Collections.Generic;
using MeowChan.Downloader;
using MeowChan.PluginHost.Runtime;
using MeowChan.Storage;

namespace MeowChan.Desktop.Performance;

internal readonly record struct SqliteReadRates(double ArchiveIndex, double Journal, double Catalog)
{
    internal double Total => ArchiveIndex + Journal + Catalog;
}

/// <summary>One live sample recorded by <see cref="PerformanceMonitorHub"/> for the Performance tab.</summary>
internal readonly record struct PerformanceLiveSample(
    DateTimeOffset TimestampUtc,
    long UptimeSeconds,
    double ElapsedSeconds,
    double CpuPct,
    long RssBytes,
    long PeakRssBytes,
    long ManagedHeapBytes,
    long ManagedLiveBytes,
    long ManagedCommittedBytes,
    long ManagedLohBytes,
    long GcGen0,
    long GcGen1,
    long GcGen2,
    double DiskReadBytesPerMinute,
    double DiskWriteBytesPerMinute,
    double RecheckBytesPerMinute,
    long RawDiskReadBytes,
    long RawDiskWriteBytes,
    long RawRecheckBytes,
    int ActiveDownloads,
    int PendingDownloads,
    int WaitingAdmissionDownloads,
    int ProcessThreads,
    int ThreadPoolThreads,
    long ThreadPoolQueue,
    int WorkerProcesses,
    int WorkerSlots,
    long WorkerRssBytes,
    long WorkerTempBytes,
    VerificationDiagnosticsSnapshot Verification,
    PerformancePhaseSummary Phases)
{
    internal ProcessDiskReadDelta? RawProcessDiskRead { get; init; }
    internal double? ProcessDiskReadBytesPerMinute { get; init; }
    internal SqliteReadBytes RawSqliteReadEstimate { get; init; }
    internal SqliteReadRates SqliteReadEstimatePerMinute { get; init; }
    internal double? UnattributedDiskReadBytesPerMinute => ProcessDiskReadBytesPerMinute is double read
        ? Math.Max(0.0, read - DiskReadBytesPerMinute - SqliteReadEstimatePerMinute.Total) : null;
    internal int RecordingGeneration { get; init; }
    internal double UptimeExactSeconds { get; init; }
    internal PerformanceGapReason GapReason { get; init; }

    internal static PerformanceLiveSample FromBaseline(PerformanceProbeReading reading, long peakRssBytes) => new(
        TimestampUtc: reading.Minute.TimestampUtc,
        UptimeSeconds: Math.Max(0L, (long)reading.Minute.Uptime.TotalSeconds),
        ElapsedSeconds: 0.0,
        CpuPct: 0.0,
        RssBytes: reading.Minute.Runtime.WorkingSetBytes,
        PeakRssBytes: Math.Max(peakRssBytes, reading.Minute.Runtime.WorkingSetBytes),
        ManagedHeapBytes: reading.Minute.Runtime.HeapBytes,
        ManagedLiveBytes: reading.Minute.Runtime.LiveBytes,
        ManagedCommittedBytes: reading.Minute.Runtime.CommittedBytes,
        ManagedLohBytes: reading.Minute.Runtime.LohBytes,
        GcGen0: reading.Minute.Runtime.Gen0Collections,
        GcGen1: reading.Minute.Runtime.Gen1Collections,
        GcGen2: reading.Minute.Runtime.Gen2Collections,
        DiskReadBytesPerMinute: 0.0,
        DiskWriteBytesPerMinute: 0.0,
        RecheckBytesPerMinute: 0.0,
        RawDiskReadBytes: 0L,
        RawDiskWriteBytes: 0L,
        RawRecheckBytes: 0L,
        ActiveDownloads: reading.Minute.Queue.Active,
        PendingDownloads: reading.Minute.Queue.Pending,
        WaitingAdmissionDownloads: reading.Minute.Queue.WaitingAdmission,
        ProcessThreads: reading.Minute.Runtime.ProcessThreads,
        ThreadPoolThreads: reading.Minute.Runtime.ThreadPoolThreads,
        ThreadPoolQueue: reading.Minute.Runtime.ThreadPoolQueue,
        WorkerProcesses: reading.Minute.Workers.LiveProcesses,
        WorkerSlots: reading.Minute.Workers.ActiveSlots,
        WorkerRssBytes: reading.Minute.Workers.RssBytes,
        WorkerTempBytes: reading.Minute.Workers.TemporaryBytes,
        Verification: reading.Verification,
        Phases: new PerformancePhaseSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "none"));
}

internal enum PerformanceGapReason { Inactive, Delayed }

/// <summary>A gap within the shared chart timeline, expressed as fractions of the plotted width.</summary>
internal readonly record struct PerformanceChartGap(double Start, double End, PerformanceGapReason Reason);

/// <summary>Oldest-first float series extracted from <see cref="PerformanceRing"/> for the mini-graphs.</summary>
internal sealed class PerformanceSeries
{
    internal static readonly PerformanceSeries Empty = new(
        capacity: 0, count: 0,
        cpuPct: [], rssMiB: [], managedHeapMiB: [],
        diskReadMiBPerMin: [], diskWriteMiBPerMin: [], recheckMiBPerMin: [],
        workerRssMiB: [], activeDownloads: [], processThreads: []);

    internal PerformanceSeries(
        int capacity,
        int count,
        float[] cpuPct,
        float[] rssMiB,
        float[] managedHeapMiB,
        float[] diskReadMiBPerMin,
        float[] diskWriteMiBPerMin,
        float[] recheckMiBPerMin,
        float[] workerRssMiB,
        float[] activeDownloads,
        float[] processThreads)
    {
        Capacity = capacity;
        Count = count;
        CpuPct = cpuPct;
        RssMiB = rssMiB;
        ManagedHeapMiB = managedHeapMiB;
        DiskReadMiBPerMin = diskReadMiBPerMin;
        DiskWriteMiBPerMin = diskWriteMiBPerMin;
        RecheckMiBPerMin = recheckMiBPerMin;
        WorkerRssMiB = workerRssMiB;
        ActiveDownloads = activeDownloads;
        ProcessThreads = processThreads;
        _peaks = [
            MaxOf(cpuPct), MaxOf(rssMiB), MaxOf(managedHeapMiB), MaxOf(diskReadMiBPerMin),
            MaxOf(diskWriteMiBPerMin), MaxOf(recheckMiBPerMin), MaxOf(workerRssMiB),
            MaxOf(activeDownloads), MaxOf(processThreads)
        ];
    }

    private readonly float[] _peaks;

    internal double PeakOf(float[] values)
    {
        if (values.Length == 0) return 0;
        if (ReferenceEquals(values, CpuPct)) return _peaks[0];
        if (ReferenceEquals(values, RssMiB)) return _peaks[1];
        if (ReferenceEquals(values, ManagedHeapMiB)) return _peaks[2];
        if (ReferenceEquals(values, DiskReadMiBPerMin)) return _peaks[3];
        if (ReferenceEquals(values, DiskWriteMiBPerMin)) return _peaks[4];
        if (ReferenceEquals(values, RecheckMiBPerMin)) return _peaks[5];
        if (ReferenceEquals(values, WorkerRssMiB)) return _peaks[6];
        if (ReferenceEquals(values, ActiveDownloads)) return _peaks[7];
        if (ReferenceEquals(values, ProcessThreads)) return _peaks[8];
        return MaxOf(values);
    }

    private static float MaxOf(float[] values)
    {
        float maximum = 0;
        foreach (float value in values)
            if (value > maximum) maximum = value;
        return maximum;
    }

    internal int Capacity { get; }
    internal int Count { get; }
    internal double SpanSeconds { get; init; }
    internal double[] Positions { get; init; } = [];
    internal bool[] SegmentStarts { get; init; } = [];
    internal PerformanceChartGap[] Gaps { get; init; } = [];
    internal float[] CpuPct { get; }
    internal float[] RssMiB { get; }
    internal float[] ManagedHeapMiB { get; }
    internal float[] DiskReadMiBPerMin { get; }
    internal float[] DiskWriteMiBPerMin { get; }
    internal float[] RecheckMiBPerMin { get; }
    internal float[] WorkerRssMiB { get; }
    internal float[] ActiveDownloads { get; }
    internal float[] ProcessThreads { get; }
}

/// <summary>
/// Bounded wrap-around ring buffer of live performance samples. Supports dynamic resizing (preserving newest samples)
/// and rolling 60-second per-minute rate calculation for disk and verification throughput.
/// Not thread-safe on its own; guarded by <see cref="PerformanceMonitorHub"/>'s lock.
/// </summary>
internal sealed class PerformanceRing
{
    private const double BytesPerMiB = 1048576.0;
    internal const double RollingWindowSeconds = 60.0;

    private PerformanceLiveSample[] _items;
    private int _head;
    private int _count;

    internal PerformanceRing(int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new PerformanceLiveSample[capacity];
    }

    internal long Version { get; private set; }

    internal int Capacity => _items.Length;
    internal int Count => _count;

    /// <summary>
    /// Computes rolling 60-second per-minute byte rates combining existing newest ring samples with an incoming sample
    /// of <paramref name="elapsedSeconds"/> duration. Short initial windows scale by their measured duration.
    /// </summary>
    internal (double DiskReadPerMin, double DiskWritePerMin, double RecheckPerMin, double? ProcessDiskReadPerMin,
        SqliteReadRates SqlitePerMin)
        ComputeRollingPerMinuteRates(double elapsedSeconds, long rawDiskRead, long rawDiskWrite, long rawRecheck,
            ProcessDiskReadDelta? rawProcessDiskRead, SqliteReadBytes rawSqliteRead, int recordingGeneration)
    {
        double windowSeconds = Math.Max(0.0, elapsedSeconds);
        double diskRead = Math.Max(0L, rawDiskRead);
        double diskWrite = Math.Max(0L, rawDiskWrite);
        double recheck = Math.Max(0L, rawRecheck);
        double? processRead = rawProcessDiskRead?.Bytes;
        double archiveIndex = Math.Max(0L, rawSqliteRead.ArchiveIndex);
        double journal = Math.Max(0L, rawSqliteRead.Journal);
        double catalog = Math.Max(0L, rawSqliteRead.Catalog);

        int capacity = _items.Length;
        for (int offset = 0; offset < _count && windowSeconds < RollingWindowSeconds; offset++)
        {
            int index = (_head - 1 - offset + capacity) % capacity;
            PerformanceLiveSample prior = _items[index];
            if (prior.RecordingGeneration != recordingGeneration) break;
            double priorElapsed = Math.Max(0.0, prior.ElapsedSeconds);
            if (priorElapsed <= 0.0) continue;

            double included = Math.Min(priorElapsed, RollingWindowSeconds - windowSeconds);
            double fraction = included / priorElapsed;
            windowSeconds += included;
            diskRead += Math.Max(0L, prior.RawDiskReadBytes) * fraction;
            diskWrite += Math.Max(0L, prior.RawDiskWriteBytes) * fraction;
            recheck += Math.Max(0L, prior.RawRecheckBytes) * fraction;
            archiveIndex += Math.Max(0L, prior.RawSqliteReadEstimate.ArchiveIndex) * fraction;
            journal += Math.Max(0L, prior.RawSqliteReadEstimate.Journal) * fraction;
            catalog += Math.Max(0L, prior.RawSqliteReadEstimate.Catalog) * fraction;
            // Compare like-sized windows, not a partial OS window against the full app window.
            if (prior.RawProcessDiskRead is { } priorRead && priorRead.Source == rawProcessDiskRead?.Source)
                processRead += priorRead.Bytes * fraction;
            else
                processRead = null;
        }

        if (windowSeconds <= 0.0) return (0.0, 0.0, 0.0, null, default);
        double scale = RollingWindowSeconds / windowSeconds;
        return (diskRead * scale, diskWrite * scale, recheck * scale, processRead * scale,
            new SqliteReadRates(archiveIndex * scale, journal * scale, catalog * scale));
    }

    internal void Add(in PerformanceLiveSample sample, double historySeconds = 0)
    {
        if (_count > 2 && _count == _items.Length && historySeconds > 0
            && At(1).UptimeExactSeconds > sample.UptimeExactSeconds - historySeconds)
            ThinOlderSamples(sample.UptimeExactSeconds - RollingWindowSeconds);

        _items[_head] = sample;
        _head = (_head + 1) % _items.Length;
        if (_count < _items.Length) _count++;
        Version++;
    }

    // Keep the first and last point of every recording segment and every point used for rolling rates.
    // Drop alternate interior points in time order when the buffer would otherwise lose part of the window.
    private bool ThinOlderSamples(double keepSince)
    {
        int start = (_head - _count + _items.Length) % _items.Length;
        int kept = 1;
        bool skippedPrevious = false;
        for (int i = 1; i < _count; i++)
        {
            PerformanceLiveSample sample = _items[(start + i) % _items.Length];
            bool skip = !skippedPrevious && i < _count - 1 && sample.UptimeExactSeconds < keepSince
                && _items[(start + kept - 1) % _items.Length].RecordingGeneration == sample.RecordingGeneration
                && _items[(start + i + 1) % _items.Length].RecordingGeneration == sample.RecordingGeneration;
            if (!skip) _items[(start + kept++) % _items.Length] = sample;
            skippedPrevious = skip;
        }
        bool changed = kept < _count;
        while (_count > kept) _items[(start + --_count) % _items.Length] = default;
        _head = (start + kept) % _items.Length;
        return changed;
    }

    private ref readonly PerformanceLiveSample At(int index) =>
        ref _items[(_head - _count + _items.Length + index) % _items.Length];

    internal void Resize(int capacity, double historySeconds = 0)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (capacity == _items.Length) return;
        if (historySeconds > 0 && _count > capacity)
        {
            double latest = At(_count - 1).UptimeExactSeconds;
            while (_count > capacity && At(_count - capacity).UptimeExactSeconds > latest - historySeconds
                && ThinOlderSamples(latest - RollingWindowSeconds)) { }
        }
        int keep = Math.Min(_count, capacity);
        var items = new PerformanceLiveSample[capacity];
        for (int i = 0; i < keep; i++) items[i] = At(_count - keep + i);
        _items = items;
        _count = keep;
        _head = keep % capacity;
        Version++;
    }

    internal void Clear()
    {
        Array.Clear(_items);
        _head = 0;
        _count = 0;
        Version++;
    }

    internal PerformanceLiveSample[] ToArray()
    {
        PerformanceLiveSample[] result = new PerformanceLiveSample[_count];
        if (_count == 0) return result;
        int start = (_head - _count + _items.Length) % _items.Length;
        int firstPart = Math.Min(_count, _items.Length - start);
        Array.Copy(_items, start, result, 0, firstPart);
        if (firstPart < _count) Array.Copy(_items, 0, result, firstPart, _count - firstPart);
        return result;
    }

    internal PerformanceSeries ToSeries(double windowSeconds, int pixelColumns = int.MaxValue)
    {
        if (_count == 0)
            return new PerformanceSeries(_items.Length, 0, [], [], [], [], [], [], [], [], []);

        int capacity = _items.Length;
        int start = (_head - _count + capacity) % capacity;
        double endTime = _items[(_head - 1 + capacity) % capacity].UptimeExactSeconds;
        double startTime = Math.Max(endTime - windowSeconds, _items[start].UptimeExactSeconds);
        int count = _count;
        while (_items[start].UptimeExactSeconds < startTime && count > 1)
        {
            start = (start + 1) % capacity;
            count--;
        }
        bool interpolateStart = false;
        double boundaryFraction = 0;
        if (count < _count)
        {
            PerformanceLiveSample first = _items[start];
            PerformanceLiveSample prior = _items[(start - 1 + capacity) % capacity];
            if (first.RecordingGeneration == prior.RecordingGeneration && first.UptimeExactSeconds > startTime)
            {
                // A slightly late reading can otherwise erase the entire line at the longest sample interval.
                interpolateStart = true;
                boundaryFraction = (startTime - prior.UptimeExactSeconds) / (first.UptimeExactSeconds - prior.UptimeExactSeconds);
                start = (start - 1 + capacity) % capacity;
                count++;
            }
        }
        double span = endTime - startTime;

        List<int>? retained = count > pixelColumns && span > 0
            ? SelectChartSamples(start, count, startTime, span, Math.Clamp(pixelColumns, 1, 8192), interpolateStart, boundaryFraction)
            : null;
        int length = retained?.Count ?? count;
        double[] positions = new double[length];
        bool[] segmentStarts = new bool[length];
        List<PerformanceChartGap>? gaps = null;
        float[][] metrics = new float[MetricCount][];
        for (int metric = 0; metric < MetricCount; metric++) metrics[metric] = new float[length];
        Span<float> values = stackalloc float[MetricCount];
        int? previousGeneration = count < _count ? _items[(start - 1 + capacity) % capacity].RecordingGeneration : null;
        for (int i = 0; i < length; i++)
        {
            int index = retained?[i] ?? i;
            PerformanceLiveSample sample = _items[(start + index) % capacity];
            positions[i] = index == 0 && interpolateStart ? 0
                : span > 0 ? (sample.UptimeExactSeconds - startTime) / span : 0.5;
            segmentStarts[i] = i == 0 || previousGeneration != sample.RecordingGeneration;
            if (previousGeneration is int generation && generation != sample.RecordingGeneration)
            {
                double gapStart = i == 0 ? 0 : positions[i - 1];
                if (positions[i] > gapStart)
                    (gaps ??= []).Add(new PerformanceChartGap(gapStart, positions[i], sample.GapReason));
            }
            previousGeneration = sample.RecordingGeneration;
            ReadChartMetrics(start, index, boundaryFraction, interpolateStart, values);
            for (int metric = 0; metric < MetricCount; metric++) metrics[metric][i] = values[metric];
        }

        return new PerformanceSeries(
            capacity: capacity,
            count: length,
            cpuPct: metrics[0],
            rssMiB: metrics[1],
            managedHeapMiB: metrics[2],
            diskReadMiBPerMin: metrics[3],
            diskWriteMiBPerMin: metrics[4],
            recheckMiBPerMin: metrics[5],
            workerRssMiB: metrics[6],
            activeDownloads: metrics[7],
            processThreads: metrics[8])
        {
            SpanSeconds = span,
            Positions = positions,
            SegmentStarts = segmentStarts,
            Gaps = gaps?.ToArray() ?? []
        };
    }

    private const int MetricCount = 9;

    // Share absolute time across the charts. For each pixel column within a segment retain its
    // endpoints and each metric's minimum and maximum, in original time order.
    private List<int> SelectChartSamples(int start, int count, double startTime, double span, int columns,
        bool interpolateStart, double boundaryFraction)
    {
        List<int> keep = new(Math.Min(count, columns * 2));
        Span<float> values = stackalloc float[MetricCount];
        Span<float> minima = stackalloc float[MetricCount];
        Span<float> maxima = stackalloc float[MetricCount];
        Span<int> extrema = stackalloc int[2 * MetricCount + 2];
        int index = 0;
        while (index < count)
        {
            int first = index;
            PerformanceLiveSample sample = _items[(start + index) % _items.Length];
            int column = Column(sample);
            int generation = sample.RecordingGeneration;
            ReadChartMetrics(start, index, boundaryFraction, interpolateStart, values);
            values.CopyTo(minima);
            values.CopyTo(maxima);
            extrema.Fill(index);
            while (++index < count)
            {
                sample = _items[(start + index) % _items.Length];
                if (sample.RecordingGeneration != generation || Column(sample) != column) break;
                ReadChartMetrics(start, index, boundaryFraction, interpolateStart, values);
                for (int metric = 0; metric < MetricCount; metric++)
                {
                    float value = values[metric];
                    if (value < minima[metric]) { minima[metric] = value; extrema[2 * metric] = index; }
                    if (value > maxima[metric]) { maxima[metric] = value; extrema[2 * metric + 1] = index; }
                }
            }

            extrema[^1] = index - 1;
            extrema.Sort();
            int previous = first - 1;
            foreach (int candidate in extrema)
            {
                if (candidate == previous) continue;
                keep.Add(candidate);
                previous = candidate;
            }
        }
        return keep;

        int Column(PerformanceLiveSample reading) => Math.Clamp(
            (int)((reading.UptimeExactSeconds - startTime) / span * columns), 0, columns - 1);
    }

    private void ReadChartMetrics(int start, int index, double fraction, bool interpolate, Span<float> values)
    {
        SetMetrics(_items[(start + index) % _items.Length], values);
        if (!interpolate || index != 0) return;
        Span<float> next = stackalloc float[MetricCount];
        SetMetrics(_items[(start + 1) % _items.Length], next);
        for (int i = 0; i < values.Length; i++)
            values[i] = (float)(values[i] + (next[i] - values[i]) * fraction);
    }

    private static void SetMetrics(in PerformanceLiveSample sample, Span<float> values)
    {
        values[0] = (float)Math.Max(0.0, sample.CpuPct);
        values[1] = (float)(Math.Max(0L, sample.RssBytes) / BytesPerMiB);
        values[2] = (float)(Math.Max(0L, sample.ManagedHeapBytes) / BytesPerMiB);
        values[3] = (float)(Math.Max(0.0, sample.DiskReadBytesPerMinute) / BytesPerMiB);
        values[4] = (float)(Math.Max(0.0, sample.DiskWriteBytesPerMinute) / BytesPerMiB);
        values[5] = (float)(Math.Max(0.0, sample.RecheckBytesPerMinute) / BytesPerMiB);
        values[6] = (float)(Math.Max(0L, sample.WorkerRssBytes) / BytesPerMiB);
        values[7] = Math.Max(0, sample.ActiveDownloads);
        values[8] = Math.Max(0, sample.ProcessThreads);
    }
}
