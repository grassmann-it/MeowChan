using System;
using System.Runtime.InteropServices;

namespace MeowChan.Desktop.Performance;

/// <summary>Wall time labels samples; only monotonic elapsed time is used for rates and buckets.</summary>
internal readonly struct PerformanceProbeClock(TimeProvider time)
{
    private const int LinuxClockBoottime = 7;
    private readonly long _origin = time.GetTimestamp();
    private readonly long? _systemOrigin = ReferenceEquals(time, TimeProvider.System) ? ReadSystemTicks() : null;

    internal (DateTimeOffset Utc, TimeSpan Uptime) Read() =>
        (time.GetUtcNow(), _systemOrigin is long origin && ReadSystemTicks() is long now
            ? TimeSpan.FromTicks(now - origin) : time.GetElapsedTime(_origin));

    // Include standby in the sampling timeline even on platforms whose Stopwatch pauses during suspend.
    private static long? ReadSystemTicks()
    {
        if (OperatingSystem.IsWindows()) return (long)GetTickCount64() * TimeSpan.TicksPerMillisecond;
        if (OperatingSystem.IsLinux() && Environment.Is64BitProcess && ClockGetTime(LinuxClockBoottime, out Timespec boot) == 0)
            return (long)boot.Seconds * TimeSpan.TicksPerSecond + (long)boot.Nanoseconds / 100;
        if (OperatingSystem.IsMacOS() && MacTimebase.TickScale > 0)
            return (long)(MacContinuousTime() * MacTimebase.TickScale);
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Timespec
    {
        internal readonly nint Seconds;
        internal readonly nint Nanoseconds;
    }

    private static class MacTimebase
    {
        internal static readonly double TickScale = ReadMacTimebaseInfo(out TimebaseInfo info) == 0
            && info.Denominator != 0 ? (double)info.Numerator / info.Denominator / 100 : 0;
    }

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int ClockGetTime(int clock, out Timespec result);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern ulong GetTickCount64();

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "mach_continuous_time")]
    private static extern ulong MacContinuousTime();

    [StructLayout(LayoutKind.Sequential)]
    private struct TimebaseInfo
    {
        internal uint Numerator;
        internal uint Denominator;
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "mach_timebase_info")]
    private static extern int ReadMacTimebaseInfo(out TimebaseInfo info);
}
