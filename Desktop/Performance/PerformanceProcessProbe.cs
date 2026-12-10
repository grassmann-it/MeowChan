using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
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
        (long Rss, long PeakRss, int Threads) details = default;
        return SampleCurrent(ref observedPeakRssBytes, out peakRssBytes, ref details, refreshDetails: true);
    }

    internal static GcAndProcessReading SampleCurrent(ref long observedPeakRssBytes, out long peakRssBytes,
        ref (long Rss, long PeakRss, int Threads) details, bool refreshDetails)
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

        long cpuMs = SampleProcess(ref details, refreshDetails);
        (long rss, long osPeakRss, int processThreads) = details;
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

    private static long SampleProcess(ref (long Rss, long PeakRss, int Threads) details, bool refreshDetails)
    {
        long cpuMs = 0;
        bool hasLinuxStatus = false;
        if (OperatingSystem.IsLinux() && TryReadLinuxProcStatus(out long rss, out long peakRss, out int threads))
        {
            details = (rss, peakRss, threads);
            hasLinuxStatus = true;
        }

        try
        {
            using Process self = Process.GetCurrentProcess();
            cpuMs = Math.Max(0L, (long)self.TotalProcessorTime.TotalMilliseconds);
            if (!hasLinuxStatus && refreshDetails)
            {
                details.Rss = Math.Max(0L, self.WorkingSet64);
                try { details.PeakRss = Math.Max(0L, self.PeakWorkingSet64); }
                catch (Exception) { }
                try { details.Threads = self.Threads.Count; }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
        return cpuMs;
    }

    private static bool TryReadLinuxProcStatus(out long rssBytes, out long hwmBytes, out int threads)
    {
        rssBytes = 0;
        hwmBytes = 0;
        threads = 0;
        try
        {
            Span<char> buffer = stackalloc char[4096];
            int length = ReadProcText(LinuxSelfStatusPath, buffer);
            return length >= 0
                ? TryParseLinuxProcStatus(buffer[..length], out rssBytes, out hwmBytes, out threads)
                : TryParseLinuxProcStatus(File.ReadAllText(LinuxSelfStatusPath), out rssBytes, out hwmBytes, out threads);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // procfs exposes these files as ASCII fields and may report zero length before the first read.
    internal static int ReadProcText(string path, Span<char> output)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1);
        Span<byte> bytes = stackalloc byte[output.Length];
        int length = stream.ReadAtLeast(bytes, bytes.Length, throwIfEndOfStream: false);
        return length == bytes.Length ? -1 : Encoding.Latin1.GetChars(bytes[..length], output);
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
