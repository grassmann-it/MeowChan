using System;
using MeowChan.Downloader;
using MeowChan.PluginHost.Runtime;

namespace MeowChan.Desktop.Performance;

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
    internal double? UnattributedDiskReadBytesPerMinute => ProcessDiskReadBytesPerMinute is double read
        ? Math.Max(0.0, read - DiskReadBytesPerMinute) : null;
    internal int RecordingGeneration { get; init; }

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
    }

    internal int Capacity { get; }
    internal int Count { get; }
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

    internal int Capacity => _items.Length;
    internal int Count => _count;

    /// <summary>
    /// Computes rolling 60-second per-minute byte rates combining existing newest ring samples with an incoming sample
    /// of <paramref name="elapsedSeconds"/> duration. Short initial windows scale proportionally (clamped at >= 1 s).
    /// </summary>
    internal (double DiskReadPerMin, double DiskWritePerMin, double RecheckPerMin, double? ProcessDiskReadPerMin)
        ComputeRollingPerMinuteRates(double elapsedSeconds, long rawDiskRead, long rawDiskWrite, long rawRecheck,
            ProcessDiskReadDelta? rawProcessDiskRead, int recordingGeneration)
    {
        double windowSeconds = Math.Max(0.0, elapsedSeconds);
        double diskRead = Math.Max(0L, rawDiskRead);
        double diskWrite = Math.Max(0L, rawDiskWrite);
        double recheck = Math.Max(0L, rawRecheck);
        double? processRead = rawProcessDiskRead?.Bytes;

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
            // Compare like-sized windows, not a partial OS window against the full app window.
            if (prior.RawProcessDiskRead is { } priorRead && priorRead.Source == rawProcessDiskRead?.Source)
                processRead += priorRead.Bytes * fraction;
            else
                processRead = null;
        }

        if (windowSeconds <= 0.0) return (0.0, 0.0, 0.0, null);
        double scale = RollingWindowSeconds / Math.Max(windowSeconds, 1.0);
        return (diskRead * scale, diskWrite * scale, recheck * scale, processRead * scale);
    }

    internal void Add(in PerformanceLiveSample sample)
    {
        _items[_head] = sample;
        _head = (_head + 1) % _items.Length;
        if (_count < _items.Length) _count++;
    }

    /// <summary>Resizes the ring buffer. Growing keeps everything; shrinking retains the newest samples.</summary>
    internal void Resize(int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (capacity == _items.Length) return;
        PerformanceLiveSample[] ordered = ToArray();
        int keep = Math.Min(ordered.Length, capacity);
        int skip = ordered.Length - keep;
        _items = new PerformanceLiveSample[capacity];
        Array.Copy(ordered, skip, _items, 0, keep);
        _count = keep;
        _head = keep % capacity;
    }

    internal void Clear()
    {
        Array.Clear(_items);
        _head = 0;
        _count = 0;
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

    internal PerformanceSeries ToSeries()
    {
        if (_count == 0)
            return new PerformanceSeries(_items.Length, 0, [], [], [], [], [], [], [], [], []);

        float[] cpu = new float[_count];
        float[] rss = new float[_count];
        float[] heap = new float[_count];
        float[] diskRead = new float[_count];
        float[] diskWrite = new float[_count];
        float[] recheck = new float[_count];
        float[] workerRss = new float[_count];
        float[] activeDl = new float[_count];
        float[] threads = new float[_count];

        int capacity = _items.Length;
        int start = (_head - _count + capacity) % capacity;
        for (int i = 0; i < _count; i++)
        {
            PerformanceLiveSample s = _items[(start + i) % capacity];
            cpu[i] = (float)Math.Max(0.0, s.CpuPct);
            rss[i] = (float)(Math.Max(0L, s.RssBytes) / BytesPerMiB);
            heap[i] = (float)(Math.Max(0L, s.ManagedHeapBytes) / BytesPerMiB);
            diskRead[i] = (float)(Math.Max(0.0, s.DiskReadBytesPerMinute) / BytesPerMiB);
            diskWrite[i] = (float)(Math.Max(0.0, s.DiskWriteBytesPerMinute) / BytesPerMiB);
            recheck[i] = (float)(Math.Max(0.0, s.RecheckBytesPerMinute) / BytesPerMiB);
            workerRss[i] = (float)(Math.Max(0L, s.WorkerRssBytes) / BytesPerMiB);
            activeDl[i] = Math.Max(0, s.ActiveDownloads);
            threads[i] = Math.Max(0, s.ProcessThreads);
        }

        return new PerformanceSeries(
            capacity: capacity,
            count: _count,
            cpuPct: cpu,
            rssMiB: rss,
            managedHeapMiB: heap,
            diskReadMiBPerMin: diskRead,
            diskWriteMiBPerMin: diskWrite,
            recheckMiBPerMin: recheck,
            workerRssMiB: workerRss,
            activeDownloads: activeDl,
            processThreads: threads);
    }
}
