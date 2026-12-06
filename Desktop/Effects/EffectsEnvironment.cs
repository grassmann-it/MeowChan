using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;

namespace MeowChan.Desktop.Effects;

/// <summary>
/// Runtime environment facts relevant to visual effects (battery, power-saving mode, remote desktop, high contrast).
/// Every probe is best effort, non-blocking and never throws: an unknown signal defaults to false.
/// </summary>
internal readonly record struct EffectsEnvironmentSnapshot(
    bool OnBattery,
    bool PowerSaver,
    bool RemoteSession,
    bool HighContrast)
{
    internal static readonly EffectsEnvironmentSnapshot Normal = new(false, false, false, false);

    internal bool IsBatteryOrRdp => OnBattery || PowerSaver || RemoteSession;
}

internal static class EffectsEnvironment
{
    /// <summary>Test seam overriding platform probes; production leaves this null.</summary>
    internal static Func<EffectsEnvironmentSnapshot>? ProbeForTests { get; set; }

    internal static EffectsEnvironmentSnapshot ReadCurrent()
    {
        if (ProbeForTests is { } probe) return probe();
        return ReadPlatform();
    }

    internal static EffectsEnvironmentSnapshot ReadPlatform()
    {
        bool highContrast = ReadHighContrast();
        if (OperatingSystem.IsWindows())
        {
            (bool onBattery, bool powerSaver) = ReadWindowsPower();
            bool remote = ReadWindowsRemoteSession();
            return new(onBattery, powerSaver, remote, highContrast);
        }
        if (OperatingSystem.IsMacOS())
        {
            bool onBattery = ReadMacOnBattery();
            bool lowPower = ReadMacLowPowerMode();
            return new(onBattery, lowPower, false, highContrast);
        }
        if (OperatingSystem.IsLinux())
        {
            bool onBattery = ReadLinuxOnBattery();
            bool remote = ReadLinuxRemoteSession(Environment.GetEnvironmentVariable);
            return new(onBattery, false, remote, highContrast);
        }
        return new(false, false, false, highContrast);
    }

    internal static bool ReadHighContrast()
    {
        try
        {
            return Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static bool ReadLinuxOnBattery(string powerSupplyRoot = "/sys/class/power_supply")
    {
        try
        {
            if (string.IsNullOrEmpty(powerSupplyRoot) || !Directory.Exists(powerSupplyRoot)) return false;
            bool hasOnlineMains = false;
            bool batteryDischarging = false;
            foreach (string entry in Directory.EnumerateDirectories(powerSupplyRoot))
            {
                string? type = ReadTrimmedLine(Path.Combine(entry, "type"));
                if (string.IsNullOrEmpty(type)) continue;
                if (string.Equals(type, "Mains", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(type, "USB", StringComparison.OrdinalIgnoreCase))
                {
                    if (ReadTrimmedLine(Path.Combine(entry, "online")) == "1")
                        hasOnlineMains = true;
                }
                else if (string.Equals(type, "Battery", StringComparison.OrdinalIgnoreCase))
                {
                    string? status = ReadTrimmedLine(Path.Combine(entry, "status"));
                    if (string.Equals(status, "Discharging", StringComparison.OrdinalIgnoreCase))
                        batteryDischarging = true;
                }
            }
            return batteryDischarging && !hasOnlineMains;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static bool ReadLinuxRemoteSession(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return !string.IsNullOrWhiteSpace(environment("XRDP_SESSION"))
            || !string.IsNullOrWhiteSpace(environment("X2GO_SESSION"));
    }

    private static string? ReadTrimmedLine(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using StreamReader reader = new(path);
            return reader.ReadLine()?.Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (bool OnBattery, bool PowerSaver) ReadWindowsPower()
    {
        try
        {
            if (!GetSystemPowerStatus(out SystemPowerStatus status)) return (false, false);
            // ACLineStatus: 0 = Offline (battery), 1 = Online (AC), 255 = Unknown.
            // SystemStatusFlag bit 0: Windows Battery Saver / Energy Saver is on.
            return (status.ACLineStatus == 0, (status.SystemStatusFlag & 1) != 0);
        }
        catch (Exception)
        {
            return (false, false);
        }
    }

    private static bool ReadWindowsRemoteSession()
    {
        try
        {
            return GetSystemMetrics(SmRemoteSession) != 0 || GetSystemMetrics(SmRemoteControl) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ReadMacOnBattery()
    {
        try
        {
            // kIOPSTimeRemainingUnlimited = -2.0 (AC/desktop), kIOPSTimeRemainingUnknown = -1.0; >= 0 means discharging on battery.
            return IOPSGetTimeRemainingEstimate() >= 0.0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ReadMacLowPowerMode()
    {
        try
        {
            IntPtr cls = objc_getClass("NSProcessInfo");
            if (cls == IntPtr.Zero) return false;
            IntPtr processInfo = SendObject(cls, sel_registerName("processInfo"));
            if (processInfo == IntPtr.Zero) return false;
            IntPtr selector = sel_registerName("isLowPowerModeEnabled");
            if (SendBoolWithIntPtr(processInfo, sel_registerName("respondsToSelector:"), selector) == 0) return false;
            return SendBool(processInfo, selector) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private const int SmRemoteSession = 0x1000;
    private const int SmRemoteControl = 0x2001;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
    private static extern double IOPSGetTimeRemainingEstimate();

    [DllImport("/usr/lib/libobjc.dylib")]
    private static extern IntPtr objc_getClass(string name);

    [DllImport("/usr/lib/libobjc.dylib")]
    private static extern IntPtr sel_registerName(string name);

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendObject(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    private static extern byte SendBool(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    private static extern byte SendBoolWithIntPtr(IntPtr receiver, IntPtr selector, IntPtr arg);
}
