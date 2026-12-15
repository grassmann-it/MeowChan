using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;
using MeowChan.Desktop.Performance;
using MeowChan.Desktop.Stats;
using MeowChan.Diagnostics;
using MeowChan.Http;
using MeowChan.PluginHost.Runtime;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>
/// Environment configuration for the opt-in per-minute performance report (<c>MEOWCHAN_PERF_MINUTES</c>).
/// When unset, <see cref="FromEnvironment"/> returns <c>null</c> so normal sessions allocate nothing and start no timer.
/// </summary>
internal sealed record PerformanceMinuteOptions(TimeSpan Interval, string? TsvPath)
{
    internal const string EnabledVariable = "MEOWCHAN_PERF_MINUTES";
    internal const string FileVariable = "MEOWCHAN_PERF_MINUTES_FILE";
    internal const string IntervalSecondsVariable = "MEOWCHAN_PERF_MINUTES_INTERVAL_S";
    internal const int DefaultIntervalSeconds = 60;
    internal const int MinIntervalSeconds = 5;
    internal const int MaxIntervalSeconds = 3600;

    internal static PerformanceMinuteOptions? FromEnvironment() => Parse(
        Environment.GetEnvironmentVariable(EnabledVariable),
        Environment.GetEnvironmentVariable(FileVariable),
        Environment.GetEnvironmentVariable(IntervalSecondsVariable));

    internal static PerformanceMinuteOptions? Parse(string? enabledRaw, string? fileRaw, string? intervalRaw)
    {
        string? enabled = enabledRaw?.Trim();
        if (string.Equals(enabled, "0", StringComparison.OrdinalIgnoreCase)
            || string.Equals(enabled, "false", StringComparison.OrdinalIgnoreCase))
            return null;

        bool explicitlyEnabled = string.Equals(enabled, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase);

        string? trimmedFile = string.IsNullOrWhiteSpace(fileRaw) ? null : fileRaw.Trim();
        string? tsvPath = null;
        if (trimmedFile != null && Path.IsPathFullyQualified(trimmedFile))
        {
            try { tsvPath = Path.GetFullPath(trimmedFile); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
            { tsvPath = null; }
        }

        if (!explicitlyEnabled && tsvPath == null) return null;

        int seconds = DefaultIntervalSeconds;
        if (!string.IsNullOrWhiteSpace(intervalRaw)
            && int.TryParse(intervalRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            seconds = Math.Clamp(parsed, MinIntervalSeconds, MaxIntervalSeconds);

        return new PerformanceMinuteOptions(TimeSpan.FromSeconds(seconds), tsvPath);
    }
}

/// <summary>Sum of process-wide <see cref="TransferMeter"/> counters across all sources at one instant.</summary>
internal readonly record struct TransferMeterTotals(long NetDown, long NetUp, long DiskWritten, long DiskRead,
    long Requests, long Errors)
{
    internal static TransferMeterTotals ReadShared() => Read(TransferMeter.Shared);

    internal static TransferMeterTotals Read(SourceRegistry registry)
    {
        long netDown = 0, netUp = 0, diskWritten = 0, diskRead = 0, requests = 0, errors = 0;
        foreach (KeyValuePair<string, SourceCounters> pair in registry.SamplingSources)
        {
            SourceCounters c = pair.Value;
            netDown += Volatile.Read(ref c.NetDown);
            netUp += Volatile.Read(ref c.NetUp);
            diskWritten += Volatile.Read(ref c.DiskWritten);
            diskRead += Volatile.Read(ref c.DiskRead);
            requests += Volatile.Read(ref c.Requests);
            errors += Volatile.Read(ref c.Errors);
        }
        return new(netDown, netUp, diskWritten, diskRead, requests, errors);
    }

    internal TransferMeterTotals Since(TransferMeterTotals earlier) => new(
        Math.Max(0L, NetDown - earlier.NetDown),
        Math.Max(0L, NetUp - earlier.NetUp),
        Math.Max(0L, DiskWritten - earlier.DiskWritten),
        Math.Max(0L, DiskRead - earlier.DiskRead),
        Math.Max(0L, Requests - earlier.Requests),
        Math.Max(0L, Errors - earlier.Errors));
}

/// <summary>Managed GC, heap, memory-trim and host-process gauges sampled once per minute.</summary>
internal readonly record struct GcAndProcessReading(
    long HeapBytes,
    long CommittedBytes,
    long LiveBytes,
    long TotalAllocatedBytes,
    long FragmentedBytes,
    long LohBytes,
    long Gen0Collections,
    long Gen1Collections,
    long Gen2Collections,
    long TotalPauseMs,
    long TrimRuns,
    long TrimPostBurstRuns,
    long WorkingSetBytes,
    long CpuMs,
    int ProcessThreads,
    int ThreadPoolThreads,
    long ThreadPoolQueue)
{
    internal static GcAndProcessReading SampleCurrent()
    {
        GCMemoryInfo gc = GC.GetGCMemoryInfo();
        long loh = gc.GenerationInfo.Length > 3 ? Math.Max(0L, gc.GenerationInfo[3].SizeAfterBytes) : 0L;
        long live = Math.Max(0L, GC.GetTotalMemory(forceFullCollection: false));
        long allocated = Math.Max(0L, GC.GetTotalAllocatedBytes(precise: false));
        long gen0 = GC.CollectionCount(0);
        long gen1 = GC.CollectionCount(1);
        long gen2 = GC.CollectionCount(2);
        long pauseMs = Math.Max(0L, (long)GC.GetTotalPauseDuration().TotalMilliseconds);
        long trimRuns = HiddenMemoryTrim.Runs;
        long trimPost = HiddenMemoryTrim.PostBurstRuns;

        long rss = 0, cpuMs = 0;
        int processThreads = 0;
        try
        {
            using Process self = Process.GetCurrentProcess();
            rss = Math.Max(0L, self.WorkingSet64);
            cpuMs = Math.Max(0L, (long)self.TotalProcessorTime.TotalMilliseconds);
            try { processThreads = self.Threads.Count; }
            catch (Exception) { }
        }
        catch (Exception) { }

        return new(
            HeapBytes: Math.Max(0L, gc.HeapSizeBytes),
            CommittedBytes: Math.Max(0L, gc.TotalCommittedBytes),
            LiveBytes: live,
            TotalAllocatedBytes: allocated,
            FragmentedBytes: Math.Max(0L, gc.FragmentedBytes),
            LohBytes: loh,
            Gen0Collections: gen0,
            Gen1Collections: gen1,
            Gen2Collections: gen2,
            TotalPauseMs: pauseMs,
            TrimRuns: trimRuns,
            TrimPostBurstRuns: trimPost,
            WorkingSetBytes: rss,
            CpuMs: cpuMs,
            ProcessThreads: processThreads,
            ThreadPoolThreads: ThreadPool.ThreadCount,
            ThreadPoolQueue: ThreadPool.PendingWorkItemCount);
    }
}

/// <summary>Queue occupancy and monotonic download progress read from <see cref="MeowChan.Downloader.DownloadQueue"/>.</summary>
internal readonly record struct QueueOccupancyReading(int Active, int Pending, int WaitingAdmission,
    long ReceivedMediaBytes, long FinishedDownloadJobs);

/// <summary>Complete point-in-time snapshot of all six diagnostic domains.</summary>
internal readonly record struct PerformanceMinuteReading(
    DateTimeOffset TimestampUtc,
    TimeSpan Uptime,
    PerformanceWorkTotals Work,
    TransferMeterTotals Transfer,
    QueueOccupancyReading Queue,
    GcAndProcessReading Runtime,
    PluginWorkerResourceSample Workers,
    ProcessDiskReadCounter? ProcessDiskRead = null)
{
    internal MediaReadTotals? MediaReads { get; init; }
    internal ProcessDiskReadCounter? ProcessLogicalRead { get; init; }
    internal string? Phase { get; init; }
}

/// <summary>Aggregated summary of <see cref="PerformanceDiagnostics"/> phases recorded during one window.</summary>
internal readonly record struct PerformancePhaseSummary(
    long TotalEvents,
    long OverflowEvents,
    long ProjectionCount,
    double ProjectionMs,
    long WorkCacheCount,
    double WorkCacheMs,
    long WorkSqlCount,
    double WorkSqlMs,
    long QueueWorkerCount,
    double QueueWorkerMs,
    long FileHashes,
    long ManifestOps,
    string TopPhases)
{
    internal static PerformancePhaseSummary FromSnapshot(PerformancePhaseSnapshot snapshot) =>
        FromTotals(snapshot.Frequency, snapshot.TotalEvents, snapshot.OverflowEvents, snapshot.Phases);

    internal static PerformancePhaseSummary FromTotals(long frequency, long totalEvents, long overflowEvents,
        ReadOnlySpan<PerformancePhaseTotal> phases)
    {
        double tickToMs = frequency > 0 ? 1000.0 / frequency : 0.0;
        long projCount = 0, workCacheCount = 0, workSqlCount = 0, queueCount = 0, hashes = 0, manifests = 0;
        long projTicks = 0, workCacheTicks = 0, workSqlTicks = 0, queueTicks = 0;

        for (int index = 0; index < phases.Length; index++)
        {
            PerformancePhaseTotal item = phases[index];
            switch (item.Phase)
            {
                case "host.projection.capture":
                    projCount += item.Count;
                    projTicks += item.DurationTicks;
                    break;
                case "registry.work-cache":
                    workCacheCount += item.Count;
                    workCacheTicks += item.DurationTicks;
                    break;
                case "work.sql":
                case "work.query":
                case "work.conditional":
                    workSqlCount += item.Count;
                    workSqlTicks += item.DurationTicks;
                    break;
                case "queue.worker":
                    queueCount += item.Count;
                    queueTicks += item.DurationTicks;
                    break;
                case "media.file.hash":
                    hashes += item.Count;
                    break;
                case "media.manifest.parse":
                case "media.manifest.write":
                    manifests += item.Count;
                    break;
            }
        }

        string top = FormatTopPhases(phases, tickToMs);
        return new(
            TotalEvents: totalEvents,
            OverflowEvents: overflowEvents,
            ProjectionCount: projCount,
            ProjectionMs: projTicks * tickToMs,
            WorkCacheCount: workCacheCount,
            WorkCacheMs: workCacheTicks * tickToMs,
            WorkSqlCount: workSqlCount,
            WorkSqlMs: workSqlTicks * tickToMs,
            QueueWorkerCount: queueCount,
            QueueWorkerMs: queueTicks * tickToMs,
            FileHashes: hashes,
            ManifestOps: manifests,
            TopPhases: top);
    }

    private static string FormatTopPhases(ReadOnlySpan<PerformancePhaseTotal> phases, double tickToMs)
    {
        if (phases.Length == 0) return "none";

        List<PerformancePhaseTotal> timed = new();
        for (int index = 0; index < phases.Length; index++)
            if (phases[index].DurationTicks > 0) timed.Add(phases[index]);

        StringBuilder builder = new();
        if (timed.Count > 0)
        {
            timed.Sort(static (left, right) =>
            {
                int byDuration = right.DurationTicks.CompareTo(left.DurationTicks);
                if (byDuration != 0) return byDuration;
                int byCount = right.Count.CompareTo(left.Count);
                return byCount != 0 ? byCount : StringComparer.Ordinal.Compare(left.Phase, right.Phase);
            });
            int take = Math.Min(3, timed.Count);
            for (int index = 0; index < take; index++)
            {
                if (index > 0) builder.Append(',');
                builder.Append(SanitizePhaseToken(timed[index].Phase));
                builder.Append(':');
                builder.Append((timed[index].DurationTicks * tickToMs).ToString("0.0", CultureInfo.InvariantCulture));
                builder.Append("ms");
            }
            return builder.ToString();
        }

        List<PerformancePhaseTotal> counted = [.. phases];
        counted.Sort(static (left, right) =>
        {
            int byCount = right.Count.CompareTo(left.Count);
            return byCount != 0 ? byCount : StringComparer.Ordinal.Compare(left.Phase, right.Phase);
        });
        int limit = Math.Min(3, counted.Count);
        for (int index = 0; index < limit; index++)
        {
            if (index > 0) builder.Append(',');
            builder.Append(SanitizePhaseToken(counted[index].Phase));
            builder.Append(':');
            builder.Append(counted[index].Count.ToString(CultureInfo.InvariantCulture));
            builder.Append('x');
        }
        return builder.ToString();
    }

    internal static string SanitizePhaseToken(string phase)
    {
        if (string.IsNullOrEmpty(phase)) return "other";
        int max = Math.Min(phase.Length, 48);
        StringBuilder clean = new(max);
        for (int index = 0; index < max; index++)
        {
            char c = phase[index];
            clean.Append(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '-' or '_' ? c : '_');
        }
        return clean.Length == 0 ? "other" : clean.ToString();
    }
}

/// <summary>One completed minute (or final partial window) combining deltas and current gauges.</summary>
internal readonly record struct PerformanceMinuteDelta(
    DateTimeOffset TimestampUtc,
    long UptimeSeconds,
    double ElapsedSeconds,
    bool IsFinal,
    PerformanceWorkTotals Work,
    TransferMeterTotals Transfer,
    long DownloadFinished,
    long DownloadReceivedBytes,
    int QueueActive,
    int QueuePending,
    int QueueWaitingAdmission,
    long GcHeapBytes,
    long GcCommittedBytes,
    long GcLiveBytes,
    long GcAllocatedBytes,
    long GcFragmentedBytes,
    long GcLohBytes,
    long GcGen0,
    long GcGen1,
    long GcGen2,
    long GcPauseMs,
    long TrimRuns,
    long TrimPostBurstRuns,
    long ProcessRssBytes,
    double ProcessCpuPct,
    int ProcessThreads,
    int ThreadPoolThreads,
    long ThreadPoolQueue,
    int Workers,
    int WorkerSlots,
    long WorkerRssBytes,
    long WorkerCpuMs,
    long WorkerTempBytes,
    PerformancePhaseSummary Phases,
    ProcessDiskReadDelta? ProcessDiskRead)
{
    internal long? UnattributedDiskReadBytes => ProcessDiskRead?.UnattributedBytes(Transfer.DiskRead);
    internal long? EstimatedUnattributedDiskReadBytes => UnattributedDiskReadBytes is long bytes
        ? Math.Max(0L, bytes - Math.Max(0L, MediaReads.Sqlite.Total)) : null;
    internal MediaReadTotals MediaReads { get; init; }
    internal long? ProcessLogicalReadBytes { get; init; }
    internal string? Phase { get; init; }

    internal static PerformanceMinuteDelta Between(PerformanceMinuteReading previous, PerformanceMinuteReading current,
        PerformancePhaseSnapshot phaseDelta, bool isFinal)
    {
        double elapsedSeconds = Math.Max(0.0, (current.Uptime - previous.Uptime).TotalSeconds);
        double elapsedMs = elapsedSeconds * 1000.0;
        PerformanceWorkTotals work = current.Work.Since(previous.Work);
        TransferMeterTotals transfer = current.Transfer.Since(previous.Transfer);
        long queueFinished = Math.Max(0L, current.Queue.FinishedDownloadJobs - previous.Queue.FinishedDownloadJobs);
        long downloadFinished = Math.Max(work.DownloadJobs, queueFinished);
        long downloadReceived = Math.Max(0L, current.Queue.ReceivedMediaBytes - previous.Queue.ReceivedMediaBytes);
        long procCpuDeltaMs = Math.Max(0L, current.Runtime.CpuMs - previous.Runtime.CpuMs);
        double procCpuPct = PerformanceCpu.OneCorePercent(procCpuDeltaMs, elapsedMs);

        return new(
            TimestampUtc: current.TimestampUtc,
            UptimeSeconds: Math.Max(0L, (long)current.Uptime.TotalSeconds),
            ElapsedSeconds: elapsedSeconds,
            IsFinal: isFinal,
            Work: work,
            Transfer: transfer,
            DownloadFinished: downloadFinished,
            DownloadReceivedBytes: downloadReceived,
            QueueActive: current.Queue.Active,
            QueuePending: current.Queue.Pending,
            QueueWaitingAdmission: current.Queue.WaitingAdmission,
            GcHeapBytes: current.Runtime.HeapBytes,
            GcCommittedBytes: current.Runtime.CommittedBytes,
            GcLiveBytes: current.Runtime.LiveBytes,
            GcAllocatedBytes: Math.Max(0L, current.Runtime.TotalAllocatedBytes - previous.Runtime.TotalAllocatedBytes),
            GcFragmentedBytes: current.Runtime.FragmentedBytes,
            GcLohBytes: current.Runtime.LohBytes,
            GcGen0: Math.Max(0L, current.Runtime.Gen0Collections - previous.Runtime.Gen0Collections),
            GcGen1: Math.Max(0L, current.Runtime.Gen1Collections - previous.Runtime.Gen1Collections),
            GcGen2: Math.Max(0L, current.Runtime.Gen2Collections - previous.Runtime.Gen2Collections),
            GcPauseMs: Math.Max(0L, current.Runtime.TotalPauseMs - previous.Runtime.TotalPauseMs),
            TrimRuns: Math.Max(0L, current.Runtime.TrimRuns - previous.Runtime.TrimRuns),
            TrimPostBurstRuns: Math.Max(0L, current.Runtime.TrimPostBurstRuns - previous.Runtime.TrimPostBurstRuns),
            ProcessRssBytes: current.Runtime.WorkingSetBytes,
            ProcessCpuPct: procCpuPct,
            ProcessThreads: current.Runtime.ProcessThreads,
            ThreadPoolThreads: current.Runtime.ThreadPoolThreads,
            ThreadPoolQueue: current.Runtime.ThreadPoolQueue,
            Workers: current.Workers.LiveProcesses,
            WorkerSlots: current.Workers.ActiveSlots,
            WorkerRssBytes: current.Workers.RssBytes,
            WorkerCpuMs: Math.Max(0L, current.Workers.CpuMs - previous.Workers.CpuMs),
            WorkerTempBytes: current.Workers.TemporaryBytes,
            Phases: PerformancePhaseSummary.FromSnapshot(phaseDelta),
            ProcessDiskRead: elapsedSeconds > 0 ? current.ProcessDiskRead?.Since(previous.ProcessDiskRead) : null)
        {
            MediaReads = current.MediaReads.GetValueOrDefault().Since(previous.MediaReads.GetValueOrDefault()),
            ProcessLogicalReadBytes = elapsedSeconds > 0 ? current.ProcessLogicalRead?.Since(previous.ProcessLogicalRead)?.Bytes : null,
            Phase = current.Phase
        };
    }
}

/// <summary>
/// Formats unified culture-independent <c>PERF_MINUTE v=1</c> / <c>PERF_SESSION v=1</c> log lines (binary KiB/MiB/GiB
/// units, strictly space-delimited <c>key=value</c> tokens) and matching TSV rows for <c>scripts/perf/meowperf-real.sh</c>.
/// </summary>
internal static class PerformanceMinuteFormatter
{
    internal const int SchemaVersion = 1;
    internal const string MinutePrefix = "PERF_MINUTE";
    internal const string SessionPrefix = "PERF_SESSION";

    internal const string LegacyTsvHeader =
        "zeit\tuptime_s\tkind\telapsed_s"
        + "\trecheck_files\trecheck_mib\tlegacy_files\tlegacy_mib\tfirst_checks"
        + "\tcaptures\tcapture_read_mib\tcapture_write_mib"
        + "\tdl_done\tdl_ok\tdl_fail\tdl_reused\tdl_mib\tdl_active\tdl_pending\tdl_wait"
        + "\tnet_down_mib\tnet_up_mib\tdisk_write_mib\tdisk_read_mib\thttp_req\thttp_err"
        + "\tgc_heap_mib\tgc_committed_mib\tgc_live_mib\tgc_alloc_mib\tgc_frag_mib\tgc_loh_mib"
        + "\tgc_g0\tgc_g1\tgc_g2\tgc_pause_ms\ttrim_runs\ttrim_post"
        + "\tproc_rss_mib\tproc_cpu_pct\tproc_threads\ttp_threads\ttp_queue"
        + "\tworkers\tworker_slots\tworker_rss_mib\tworker_cpu_ms\tworker_temp_mib\tworker_calls\tworker_err\tworker_starts"
        + "\tdiag_events\tdiag_proj_count\tdiag_proj_ms\tdiag_work_cache_count\tdiag_work_cache_ms"
        + "\tdiag_work_sql_count\tdiag_work_sql_ms\tdiag_queue_count\tdiag_queue_ms\tdiag_hashes\tdiag_manifests\tdiag_top";

    private const string ProcessReadTsvFields = "\tproc_disk_read_mib\tdisk_read_unattributed_mib\tproc_disk_read_source";
    internal const string PreviousTsvHeader = LegacyTsvHeader + ProcessReadTsvFields;
    internal const string MediaReadTsvHeader = LegacyTsvHeader
        + "\tphase\treceipt_read_mib\tlegacy_block_read_mib\tfolder_phash_read_mib\toriginal_sha_read_mib"
        + "\timage_read_mib\tposter_read_mib\tnative_input_read_mib\tnative_staged_mib\tcatalog_read_mib\tarchive_pager_est_mib\tproc_rchar_mib"
        + ProcessReadTsvFields;
    internal const string TsvHeader = MediaReadTsvHeader
        + "\tarchive_index_pager_est_mib\tjournal_pager_est_mib\tdisk_read_unattributed_est_mib";
    internal const int TsvColumns = 81;

    internal const string ExportTsvHeader = TsvHeader + "\tproc_cpu_display_pct\tproc_cpu_display_basis\tlogical_cores";

    internal static string FormatExportTsvRow(in PerformanceMinuteDelta d, int logicalCores, bool singleCore)
    {
        double displayPercent = PerformanceCpu.Percent(d.ProcessCpuPct, logicalCores, singleCore);
        string basis = singleCore ? "one_core" : "all_cores";
        return FormatTsvRow(in d) + string.Create(CultureInfo.InvariantCulture, $"\t{displayPercent:0.0#}\t{basis}\t{logicalCores}");
    }

    /// <summary>Compact binary unit token with no embedded space (e.g. <c>0B</c>, <c>512KiB</c>, <c>64.0MiB</c>, <c>1.5GiB</c>).</summary>
    internal static string FormatSize(long bytes) =>
        ByteUnits.Size(Math.Max(0L, bytes), CultureInfo.InvariantCulture).Replace(" ", "", StringComparison.Ordinal);

    /// <summary>Binary MiB (1 MiB = 1,048,576 B) formatted in invariant culture for numeric TSV columns.</summary>
    internal static string FormatMiB(long bytes) =>
        (Math.Max(0L, bytes) / 1048576.0).ToString("0.##", CultureInfo.InvariantCulture);

    private static string ProcessDiskReadTokens(in PerformanceMinuteDelta d) => d.ProcessDiskRead is { } read
        ? $" proc_disk_read={FormatSize(read.Bytes)} disk_read_unattributed={FormatSize(read.UnattributedBytes(d.Transfer.DiskRead))} proc_disk_read_source={read.SourceId}"
            + $" disk_read_unattributed_est={FormatSize(d.EstimatedUnattributedDiskReadBytes.GetValueOrDefault())}"
        : "";

    private static string MediaReadTokens(in PerformanceMinuteDelta d)
    {
        MediaReadTotals r = d.MediaReads;
        return $" phase={d.Phase ?? "unknown"} receipt_read={FormatSize(r.Receipt)} legacy_block_read={FormatSize(r.Legacy)}"
            + $" folder_phash_read={FormatSize(r.FolderAndPhotoHash)} original_sha_read={FormatSize(r.OriginalSha)}"
            + $" image_read={FormatSize(r.Image)} poster_read={FormatSize(r.Poster)} native_input_read={FormatSize(r.NativeInput)}"
            + $" native_staged={FormatSize(r.NativeStaging)} catalog_read={FormatSize(r.Catalog)} archive_pager_est={FormatSize(r.ArchivePagerEstimate)}"
            + $" archive_index_pager_est={FormatSize(r.ArchiveIndexPagerEstimate)} journal_pager_est={FormatSize(r.JournalPagerEstimate)}"
            + (d.ProcessLogicalReadBytes is long logical ? $" proc_rchar={FormatSize(logical)}" : "");
    }

    internal static string FormatMinuteLine(in PerformanceMinuteDelta d)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        string kind = d.IsFinal ? "final" : "minute";
        string ts = d.TimestampUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", inv);
        return string.Create(inv,
            $"{MinutePrefix} v={SchemaVersion} kind={kind} ts={ts} uptime_s={d.UptimeSeconds} elapsed_s={d.ElapsedSeconds:0.0} "
            + $"recheck_files={d.Work.RecheckFiles} recheck_read={FormatSize(d.Work.RecheckBytes)} "
            + $"legacy_files={d.Work.LegacyTargetFiles} legacy_read={FormatSize(d.Work.LegacyTargetBytes)} "
            + $"first_checks={d.Work.FirstChecks} "
            + $"captures={d.Work.Captures} capture_read={FormatSize(d.Work.CaptureReadBytes)} capture_write={FormatSize(d.Work.CaptureWrittenBytes)} "
            + $"dl_done={d.DownloadFinished} dl_ok={d.Work.DownloadSucceeded} dl_fail={d.Work.DownloadFailed} dl_reused={d.Work.DownloadReused} "
            + $"dl_bytes={FormatSize(d.DownloadReceivedBytes)} dl_active={d.QueueActive} dl_pending={d.QueuePending} dl_wait={d.QueueWaitingAdmission} "
            + $"net_down={FormatSize(d.Transfer.NetDown)} net_up={FormatSize(d.Transfer.NetUp)} "
            + $"disk_write={FormatSize(d.Transfer.DiskWritten)} disk_read={FormatSize(d.Transfer.DiskRead)} "
            + $"http_req={d.Transfer.Requests} http_err={d.Transfer.Errors} "
            + $"gc_heap={FormatSize(d.GcHeapBytes)} gc_committed={FormatSize(d.GcCommittedBytes)} gc_live={FormatSize(d.GcLiveBytes)} "
            + $"gc_alloc={FormatSize(d.GcAllocatedBytes)} gc_frag={FormatSize(d.GcFragmentedBytes)} gc_loh={FormatSize(d.GcLohBytes)} "
            + $"gc_g0={d.GcGen0} gc_g1={d.GcGen1} gc_g2={d.GcGen2} gc_pause_ms={d.GcPauseMs} "
            + $"trim_runs={d.TrimRuns} trim_post={d.TrimPostBurstRuns} "
            + $"proc_rss={FormatSize(d.ProcessRssBytes)} proc_cpu_pct={d.ProcessCpuPct:0.0} proc_threads={d.ProcessThreads} "
            + $"tp_threads={d.ThreadPoolThreads} tp_queue={d.ThreadPoolQueue} "
            + $"workers={d.Workers} worker_slots={d.WorkerSlots} worker_rss={FormatSize(d.WorkerRssBytes)} "
            + $"worker_cpu_ms={d.WorkerCpuMs} worker_temp={FormatSize(d.WorkerTempBytes)} "
            + $"worker_calls={d.Work.PluginCalls} worker_err={d.Work.PluginCallErrors} worker_starts={d.Work.PluginWorkerStarts} "
            + $"diag_events={d.Phases.TotalEvents} diag_proj={d.Phases.ProjectionCount}/{d.Phases.ProjectionMs:0.0}ms "
            + $"diag_work_cache={d.Phases.WorkCacheCount}/{d.Phases.WorkCacheMs:0.0}ms "
            + $"diag_work_sql={d.Phases.WorkSqlCount}/{d.Phases.WorkSqlMs:0.0}ms "
            + $"diag_queue={d.Phases.QueueWorkerCount}/{d.Phases.QueueWorkerMs:0.0}ms "
            + $"diag_hashes={d.Phases.FileHashes} diag_manifests={d.Phases.ManifestOps} diag_top={d.Phases.TopPhases}")
            + ProcessDiskReadTokens(in d) + MediaReadTokens(in d);
    }

    internal static string FormatSessionLine(PerformanceMinuteReading start, PerformanceMinuteReading end,
        PerformancePhaseSnapshot phaseTotals)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        PerformanceMinuteDelta session = PerformanceMinuteDelta.Between(start, end, phaseTotals, isFinal: true);
        return string.Create(inv,
            $"{SessionPrefix} v={SchemaVersion} uptime_s={session.UptimeSeconds} elapsed_s={session.ElapsedSeconds:0.0} "
            + $"recheck_files={session.Work.RecheckFiles} recheck_read={FormatSize(session.Work.RecheckBytes)} "
            + $"legacy_files={session.Work.LegacyTargetFiles} legacy_read={FormatSize(session.Work.LegacyTargetBytes)} "
            + $"first_checks={session.Work.FirstChecks} "
            + $"captures={session.Work.Captures} capture_read={FormatSize(session.Work.CaptureReadBytes)} capture_write={FormatSize(session.Work.CaptureWrittenBytes)} "
            + $"dl_done={session.DownloadFinished} dl_ok={session.Work.DownloadSucceeded} dl_fail={session.Work.DownloadFailed} dl_reused={session.Work.DownloadReused} "
            + $"dl_bytes={FormatSize(session.DownloadReceivedBytes)} "
            + $"net_down={FormatSize(session.Transfer.NetDown)} net_up={FormatSize(session.Transfer.NetUp)} "
            + $"disk_write={FormatSize(session.Transfer.DiskWritten)} disk_read={FormatSize(session.Transfer.DiskRead)} "
            + $"http_req={session.Transfer.Requests} http_err={session.Transfer.Errors} "
            + $"gc_alloc={FormatSize(session.GcAllocatedBytes)} gc_g0={session.GcGen0} gc_g1={session.GcGen1} gc_g2={session.GcGen2} gc_pause_ms={session.GcPauseMs} "
            + $"trim_runs={session.TrimRuns} trim_post={session.TrimPostBurstRuns} "
            + $"worker_calls={session.Work.PluginCalls} worker_err={session.Work.PluginCallErrors} worker_starts={session.Work.PluginWorkerStarts} "
            + $"diag_events={session.Phases.TotalEvents} diag_top={session.Phases.TopPhases}")
            + ProcessDiskReadTokens(in session) + MediaReadTokens(in session);
    }

    internal static string FormatTsvRow(in PerformanceMinuteDelta d)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        string zeit = d.TimestampUtc.ToString("HH:mm:ss", inv);
        string kind = d.IsFinal ? "final" : "minute";
        MediaReadTotals r = d.MediaReads;
        return string.Create(inv,
            $"{zeit}\t{d.UptimeSeconds}\t{kind}\t{d.ElapsedSeconds:0.0}"
            + $"\t{d.Work.RecheckFiles}\t{FormatMiB(d.Work.RecheckBytes)}\t{d.Work.LegacyTargetFiles}\t{FormatMiB(d.Work.LegacyTargetBytes)}\t{d.Work.FirstChecks}"
            + $"\t{d.Work.Captures}\t{FormatMiB(d.Work.CaptureReadBytes)}\t{FormatMiB(d.Work.CaptureWrittenBytes)}"
            + $"\t{d.DownloadFinished}\t{d.Work.DownloadSucceeded}\t{d.Work.DownloadFailed}\t{d.Work.DownloadReused}\t{FormatMiB(d.DownloadReceivedBytes)}\t{d.QueueActive}\t{d.QueuePending}\t{d.QueueWaitingAdmission}"
            + $"\t{FormatMiB(d.Transfer.NetDown)}\t{FormatMiB(d.Transfer.NetUp)}\t{FormatMiB(d.Transfer.DiskWritten)}\t{FormatMiB(d.Transfer.DiskRead)}\t{d.Transfer.Requests}\t{d.Transfer.Errors}"
            + $"\t{FormatMiB(d.GcHeapBytes)}\t{FormatMiB(d.GcCommittedBytes)}\t{FormatMiB(d.GcLiveBytes)}\t{FormatMiB(d.GcAllocatedBytes)}\t{FormatMiB(d.GcFragmentedBytes)}\t{FormatMiB(d.GcLohBytes)}"
            + $"\t{d.GcGen0}\t{d.GcGen1}\t{d.GcGen2}\t{d.GcPauseMs}\t{d.TrimRuns}\t{d.TrimPostBurstRuns}"
            + $"\t{FormatMiB(d.ProcessRssBytes)}\t{d.ProcessCpuPct:0.0}\t{d.ProcessThreads}\t{d.ThreadPoolThreads}\t{d.ThreadPoolQueue}"
            + $"\t{d.Workers}\t{d.WorkerSlots}\t{FormatMiB(d.WorkerRssBytes)}\t{d.WorkerCpuMs}\t{FormatMiB(d.WorkerTempBytes)}\t{d.Work.PluginCalls}\t{d.Work.PluginCallErrors}\t{d.Work.PluginWorkerStarts}"
            + $"\t{d.Phases.TotalEvents}\t{d.Phases.ProjectionCount}\t{d.Phases.ProjectionMs:0.0}\t{d.Phases.WorkCacheCount}\t{d.Phases.WorkCacheMs:0.0}"
            + $"\t{d.Phases.WorkSqlCount}\t{d.Phases.WorkSqlMs:0.0}\t{d.Phases.QueueWorkerCount}\t{d.Phases.QueueWorkerMs:0.0}\t{d.Phases.FileHashes}\t{d.Phases.ManifestOps}\t{d.Phases.TopPhases}"
            + $"\t{d.Phase}\t{FormatMiB(r.Receipt)}\t{FormatMiB(r.Legacy)}\t{FormatMiB(r.FolderAndPhotoHash)}\t{FormatMiB(r.OriginalSha)}"
            + $"\t{FormatMiB(r.Image)}\t{FormatMiB(r.Poster)}\t{FormatMiB(r.NativeInput)}\t{FormatMiB(r.NativeStaging)}"
            + $"\t{FormatMiB(r.Catalog)}\t{FormatMiB(r.ArchivePagerEstimate)}\t{(d.ProcessLogicalReadBytes is long logical ? FormatMiB(logical) : "")}"
            + $"\t{(d.ProcessDiskRead is { } read ? FormatMiB(read.Bytes) : "")}"
            + $"\t{(d.UnattributedDiskReadBytes is long bytes ? FormatMiB(bytes) : "")}\t{d.ProcessDiskRead?.SourceId}"
            + $"\t{FormatMiB(r.ArchiveIndexPagerEstimate)}\t{FormatMiB(r.JournalPagerEstimate)}"
            + $"\t{(d.EstimatedUnattributedDiskReadBytes is long estimated ? FormatMiB(estimated) : "")}");
    }
}

/// <summary>
/// Appends unified TSV rows to <c>MEOWCHAN_PERF_MINUTES_FILE</c> on demand without holding an open file handle.
/// Continues earlier schemas in a sibling file with the current header.
/// Refuses relative paths and symlinks/reparse points; I/O failures never throw into the host session.
/// </summary>
internal static class PerformanceMinuteFileWriter
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    internal static bool TryAppendTsvRow(string path, string row, out Exception? error)
    {
        error = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            {
                error = new ArgumentException("Performance minute TSV path must be fully qualified.", nameof(path));
                return false;
            }
            if (!TryAppendToFile(path, row, allowLegacy: true))
            {
                string extension = Path.GetExtension(path);
                string schemaPath = path[..(path.Length - extension.Length)] + $".schema-{PerformanceMinuteFormatter.TsvColumns}" + extension;
                TryAppendToFile(schemaPath, row, allowLegacy: false);
            }
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or SecurityException)
        {
            error = failure;
            return false;
        }
    }

    // Returns false only for an exact legacy header at the configured path. All other failures throw.
    private static bool TryAppendToFile(string path, string row, bool allowLegacy)
    {
        FileInfo existing = new(path);
        if (existing.LinkTarget != null || (existing.Exists && (existing.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new IOException("Refusing to append performance minute TSV to a symbolic link.");
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);

        using FileStream stream = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        bool writeHeader = stream.Length == 0;
        if (!writeHeader)
        {
            using StreamReader reader = new(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            Span<char> header = stackalloc char[PerformanceMinuteFormatter.TsvHeader.Length];
            int count = reader.ReadBlock(header);
            if (allowLegacy && (HasHeader(header[..count], PerformanceMinuteFormatter.LegacyTsvHeader)
                || HasHeader(header[..count], PerformanceMinuteFormatter.PreviousTsvHeader)
                || HasHeader(header[..count], PerformanceMinuteFormatter.MediaReadTsvHeader)))
                return false;
            if (count != header.Length || !header.SequenceEqual(PerformanceMinuteFormatter.TsvHeader.AsSpan())
                || reader.Read() is not ('\n' or '\r'))
                throw new IOException("Performance TSV schema does not match; use a new file.");
        }
        stream.Seek(0, SeekOrigin.End);
        using StreamWriter writer = new(stream, Utf8NoBom, bufferSize: 4096, leaveOpen: true);
        writer.NewLine = "\n";
        if (writeHeader) writer.WriteLine(PerformanceMinuteFormatter.TsvHeader);
        writer.WriteLine(row);
        writer.Flush();
        return true;
    }

    private static bool HasHeader(ReadOnlySpan<char> contents, string header) =>
        contents.Length > header.Length && contents[..header.Length].SequenceEqual(header.AsSpan())
        && contents[header.Length] is '\n' or '\r';
}
