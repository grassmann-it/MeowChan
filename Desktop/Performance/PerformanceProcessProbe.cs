using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace MeowChan.Desktop.Performance;

/// <summary>
/// Low-overhead host process and GC sampler for the Performance tab. On Linux, reads <c>/proc/self/status</c> once
/// to obtain RSS, peak RSS (VmHWM) and OS thread count without enumerating <c>/proc/self/task/*</c> or allocating
/// <see cref="ProcessThreadCollection"/> objects. Falls back to <see cref="Process.GetCurrentProcess"/> on other platforms.
/// </summary>
internal static class PerformanceProcessProbe
{
    private const string LinuxSelfStatusPath = "/proc/self/status";

    internal static GcAndProcessReading SampleCurrent(ref long observedPeakRssBytes, out long peakRssBytes)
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

        SampleProcess(out long rss, out long osPeakRss, out long cpuMs, out int processThreads);
        long candidatePeak = Math.Max(rss, osPeakRss);
        if (candidatePeak > observedPeakRssBytes) observedPeakRssBytes = candidatePeak;
        peakRssBytes = observedPeakRssBytes;

        return new GcAndProcessReading(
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

    private static void SampleProcess(out long rssBytes, out long peakRssBytes, out long cpuMs, out int processThreads)
    {
        rssBytes = 0;
        peakRssBytes = 0;
        cpuMs = 0;
        processThreads = 0;

        bool hasLinuxStatus = OperatingSystem.IsLinux() && TryReadLinuxProcStatus(out rssBytes, out peakRssBytes, out processThreads);
        try
        {
            using Process self = Process.GetCurrentProcess();
            cpuMs = Math.Max(0L, (long)self.TotalProcessorTime.TotalMilliseconds);
            if (!hasLinuxStatus)
            {
                rssBytes = Math.Max(0L, self.WorkingSet64);
                try { peakRssBytes = Math.Max(0L, self.PeakWorkingSet64); }
                catch (Exception) { }
                try { processThreads = self.Threads.Count; }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
    }

    private static bool TryReadLinuxProcStatus(out long rssBytes, out long hwmBytes, out int threads)
    {
        rssBytes = 0;
        hwmBytes = 0;
        threads = 0;
        try
        {
            string content = File.ReadAllText(LinuxSelfStatusPath);
            return TryParseLinuxProcStatus(content, out rssBytes, out hwmBytes, out threads);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses <c>VmRSS</c>, <c>VmHWM</c> (in Linux procfs KiB) and <c>Threads</c> from <c>/proc/self/status</c>.
    /// Pure helper exposed for cross-platform unit tests.
    /// </summary>
    internal static bool TryParseLinuxProcStatus(ReadOnlySpan<char> content, out long rssBytes, out long hwmBytes, out int threads)
    {
        rssBytes = 0;
        hwmBytes = 0;
        threads = 0;
        bool gotRss = false, gotThreads = false;

        int pos = 0;
        while (pos < content.Length)
        {
            int nextNewline = content[pos..].IndexOf('\n');
            ReadOnlySpan<char> line = nextNewline < 0 ? content[pos..] : content.Slice(pos, nextNewline);
            pos = nextNewline < 0 ? content.Length : pos + nextNewline + 1;

            if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
            {
                if (TryParseProcKilobytes(line["VmRSS:".Length..], out long parsed))
                {
                    rssBytes = parsed;
                    gotRss = true;
                }
            }
            else if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
            {
                if (TryParseProcKilobytes(line["VmHWM:".Length..], out long parsed))
                    hwmBytes = parsed;
            }
            else if (line.StartsWith("Threads:", StringComparison.Ordinal))
            {
                ReadOnlySpan<char> value = line["Threads:".Length..].Trim();
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= 0)
                {
                    threads = parsed;
                    gotThreads = true;
                }
            }
        }

        return gotRss && gotThreads;
    }

    private static bool TryParseProcKilobytes(ReadOnlySpan<char> raw, out long bytes)
    {
        bytes = 0;
        ReadOnlySpan<char> trimmed = raw.Trim();
        int end = 0;
        while (end < trimmed.Length && char.IsAsciiDigit(trimmed[end])) end++;
        if (end == 0) return false;
        if (!long.TryParse(trimmed[..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out long kib) || kib < 0)
            return false;
        bytes = kib > long.MaxValue / 1024L ? long.MaxValue : kib * 1024L;
        return true;
    }
}
