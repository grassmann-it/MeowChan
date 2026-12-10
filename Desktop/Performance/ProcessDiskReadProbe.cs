using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;

namespace MeowChan.Desktop.Performance;

internal enum ProcessDiskReadSource { LinuxReadBytes, LinuxRchar, WindowsReadTransferCount, MacDiskIoBytesRead }

internal readonly record struct ProcessDiskReadCounter(ProcessDiskReadSource Source, ulong Bytes)
{
    internal ProcessDiskReadDelta? Since(ProcessDiskReadCounter? previous) =>
        previous is { } start && start.Source == Source && start.Bytes <= Bytes
        && Bytes - start.Bytes <= long.MaxValue
            ? new ProcessDiskReadDelta(Source, (long)(Bytes - start.Bytes))
            : null;
}

internal readonly record struct ProcessDiskReadDelta(ProcessDiskReadSource Source, long Bytes)
{
    internal long UnattributedBytes(long appBytes) => Math.Max(0L, Bytes - Math.Max(0L, appBytes));

    internal string SourceId => Source switch
    {
        ProcessDiskReadSource.LinuxReadBytes => "linux_read_bytes",
        ProcessDiskReadSource.LinuxRchar => "linux_rchar",
        ProcessDiskReadSource.WindowsReadTransferCount => "windows_read_transfer_count",
        ProcessDiskReadSource.MacDiskIoBytesRead => "macos_diskio_bytesread",
        _ => throw new ArgumentOutOfRangeException(nameof(Source))
    };
}

/// <summary>Reads the current process's cumulative OS counter. Never called on a media/data read path.</summary>
internal static class ProcessDiskReadProbe
{
    private const int RusageInfoV2 = 2;

    internal static ProcessDiskReadCounter? Capture() => CaptureWithLogical().Primary;

    internal static (ProcessDiskReadCounter? Primary, ProcessDiskReadCounter? Logical) CaptureWithLogical()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                const string path = "/proc/self/io";
                Span<char> buffer = stackalloc char[512];
                int length = PerformanceProcessProbe.ReadProcText(path, buffer);
                return length >= 0 ? ParseLinuxProcIoWithLogical(buffer[..length])
                    : ParseLinuxProcIoWithLogical(File.ReadAllText(path));
            }
            if (OperatingSystem.IsWindows() && GetProcessIoCounters(GetCurrentProcess(), out IoCounters io))
                return (new ProcessDiskReadCounter(ProcessDiskReadSource.WindowsReadTransferCount, io.ReadTransferCount), null);
            if (OperatingSystem.IsMacOS() && proc_pid_rusage(Environment.ProcessId, RusageInfoV2, out RusageV2 usage) == 0)
                return (new ProcessDiskReadCounter(ProcessDiskReadSource.MacDiskIoBytesRead, usage.DiskIoBytesRead), null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
            or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or PlatformNotSupportedException)
        {
            // Restricted procfs / unavailable native API must not stop other performance sampling.
        }
        return default;
    }

    internal static ProcessDiskReadCounter? ParseLinuxProcIo(ReadOnlySpan<char> content) => ParseLinuxProcIoWithLogical(content).Primary;

    internal static (ProcessDiskReadCounter? Primary, ProcessDiskReadCounter? Logical) ParseLinuxProcIoWithLogical(ReadOnlySpan<char> content)
    {
        ProcessDiskReadCounter? physical = null, logical = null;
        foreach (Range range in content.Split('\n'))
        {
            ReadOnlySpan<char> line = content[range];
            int colon = line.IndexOf(':');
            if (colon < 0 || !ulong.TryParse(line[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
                continue;
            ReadOnlySpan<char> field = line[..colon];
            // A present zero is a valid physical count (e.g. data served entirely from cache).
            if (field.SequenceEqual("read_bytes")) physical = new(ProcessDiskReadSource.LinuxReadBytes, value);
            if (field.SequenceEqual("rchar")) logical = new(ProcessDiskReadSource.LinuxRchar, value);
        }
        return (physical ?? logical, logical);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    // Darwin sys/resource.h, struct rusage_info_v2 (first flavor with disk I/O).
    [StructLayout(LayoutKind.Explicit, Size = 160)]
    private struct RusageV2
    {
        [FieldOffset(144)] public ulong DiskIoBytesRead;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess(); // Pseudo-handle; must not be closed.

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

    [DllImport("/usr/lib/libproc.dylib", ExactSpelling = true)]
    private static extern int proc_pid_rusage(int pid, int flavor, out RusageV2 usage);
}
