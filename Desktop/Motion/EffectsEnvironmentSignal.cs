using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Platform;

namespace MeowChan.Desktop.Motion;

/// <summary>
/// Snapshot of the environmental suppression signals for visual/motion effects (FX §5):
/// battery power, power-saver mode, Remote Desktop (RDP) session, and OS high-contrast mode.
/// </summary>
internal sealed record EffectsEnvironmentStatus(
    bool OnBattery,
    bool PowerSaver,
    bool RemoteSession,
    bool HighContrast,
    string Source)
{
    internal static readonly EffectsEnvironmentStatus Normal = new(false, false, false, false, "none");

    /// <summary>True when battery power, OS power-saver mode, or a remote desktop session is active.</summary>
    internal bool BatteryOrRdpConstrained => OnBattery || PowerSaver || RemoteSession;

    internal string DescribeBatteryOrRdp()
    {
        List<string> reasons = new(3);
        if (OnBattery) reasons.Add("battery");
        if (PowerSaver) reasons.Add("power saver");
        if (RemoteSession) reasons.Add("RDP/remote");
        return reasons.Count == 0 ? "none" : string.Join("+", reasons);
    }
}

/// <summary>
/// Event-driven reader for high-contrast, battery/power-saver and RDP/remote-session state.
/// Never polls on a timer, never throws, and skips battery/RDP platform probes completely
/// while the caller says those checks are not currently needed (for example when motion is Off
/// or the battery/RDP toggle is disabled).
/// </summary>
internal static class EffectsEnvironmentSignal
{
    private const int SmRemoteSession = 0x1000;
    private static readonly ConditionalWeakTable<Window, object> Activation = new();
    private static EffectsEnvironmentStatus _status = EffectsEnvironmentStatus.Normal;
    private static bool _started;
    private static long _lastInputRefreshTicks;
    internal static readonly TimeSpan InputRefreshInterval = TimeSpan.FromSeconds(3);
    private static Func<bool>? _shouldReadPowerOrRdp;
    private static Action<EffectsEnvironmentStatus>? _changed;

    internal static EffectsEnvironmentStatus Status => Volatile.Read(ref _status);

    internal static void ResetForTests()
    {
        Volatile.Write(ref _status, EffectsEnvironmentStatus.Normal);
        _started = false;
        _lastInputRefreshTicks = 0;
        _shouldReadPowerOrRdp = null;
        _changed = null;
    }

    internal static void Start(Func<bool> shouldReadPowerOrRdp, Action<EffectsEnvironmentStatus> changed)
    {
        ArgumentNullException.ThrowIfNull(shouldReadPowerOrRdp);
        ArgumentNullException.ThrowIfNull(changed);
        if (_started) return;
        _started = true;
        _shouldReadPowerOrRdp = shouldReadPowerOrRdp;
        _changed = changed;

        try
        {
            if (Application.Current?.PlatformSettings is { } platformSettings)
            {
                platformSettings.ColorValuesChanged += (_, values) =>
                    Publish(ReadCurrent(shouldReadPowerOrRdp(), values?.ContrastPreference == ColorContrastPreference.High));
            }

            Publish(ReadCurrent(shouldReadPowerOrRdp(), ReadHighContrastFromPlatform()));

            // Re-check lazily when a window activates (plugging/unplugging power, reconnecting over RDP).
            // WindowOpened fires on Show(); track per window so Hide()+Show() never double-subscribes.
            Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (!Activation.TryAdd(window, window)) return;
                window.Activated += (_, _) => RefreshNow();
            });

            // Unplugging/plugging power while the same window stays focused raises no activation event.
            // Re-read on real user input, throttled, so the change is picked up within seconds without any timer.
            const RoutingStrategies routes = RoutingStrategies.Tunnel | RoutingStrategies.Bubble;
            Window.PointerMovedEvent.AddClassHandler<Window>((_, _) => RefreshOnInput(), routes, handledEventsToo: true);
            Window.PointerPressedEvent.AddClassHandler<Window>((_, _) => RefreshOnInput(), routes, handledEventsToo: true);
            Window.KeyDownEvent.AddClassHandler<Window>((_, _) => RefreshOnInput(), routes, handledEventsToo: true);
        }
        catch (Exception)
        {
            // Startup must never fail on an unreadable platform signal.
        }
    }

    /// <summary>
    /// Re-reads the platform state on demand (for example after the user switches Motion from Off to Auto
    /// or enables the battery/RDP suppression toggle). No-op until <see cref="Start"/> has run.
    /// </summary>
    internal static void RefreshNow()
    {
        if (!_started || _shouldReadPowerOrRdp is not { } shouldRead) return;
        try
        {
            Publish(ReadCurrent(shouldRead(), ReadHighContrastFromPlatform()));
        }
        catch (Exception)
        {
            // Keep the last valid snapshot on best-effort failures.
        }
    }

    /// <summary>Pure throttle decision for input-driven power re-reads.</summary>
    internal static bool ShouldRefreshOnInput(long nowTicks, long lastTicks, TimeSpan interval) =>
        lastTicks == 0 || nowTicks - lastTicks >= interval.Ticks;

    private static void RefreshOnInput()
    {
        if (!_started || _shouldReadPowerOrRdp is not { } shouldRead || !shouldRead()) return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / System.Diagnostics.Stopwatch.Frequency;
        if (now == 0) now = 1;
        if (!ShouldRefreshOnInput(now, _lastInputRefreshTicks, InputRefreshInterval)) return;
        _lastInputRefreshTicks = now;
        RefreshNow();
    }

    private static void Publish(EffectsEnvironmentStatus next)
    {
        EffectsEnvironmentStatus previous = Interlocked.Exchange(ref _status, next);
        if (previous != next) _changed?.Invoke(next);
    }

    private static EffectsEnvironmentStatus ReadCurrent(bool readPowerOrRdp, bool highContrast)
    {
        if (!readPowerOrRdp)
            return new EffectsEnvironmentStatus(false, false, false, highContrast, highContrast ? "platform-contrast" : "skipped");

        try
        {
            if (OperatingSystem.IsWindows())
            {
                bool remote = GetSystemMetrics(SmRemoteSession) != 0;
                bool onBattery = false, powerSaver = false;
                if (GetSystemPowerStatus(out SystemPowerStatus power))
                    (onBattery, powerSaver) = EvaluateWindowsPower(power.ACLineStatus, power.SystemStatusFlag);
                return new EffectsEnvironmentStatus(onBattery, powerSaver, remote, highContrast, "win32");
            }

            if (OperatingSystem.IsLinux())
            {
                bool remote = IsRemoteSessionFromEnvironment(Environment.GetEnvironmentVariable);
                bool onBattery = ReadLinuxBatteryState();
                return new EffectsEnvironmentStatus(onBattery, false, remote, highContrast, "linux-sysfs");
            }

            if (OperatingSystem.IsMacOS())
            {
                bool remote = IsRemoteSessionFromEnvironment(Environment.GetEnvironmentVariable);
                bool powerSaver = ReadMacLowPowerMode();
                bool onBattery = ReadMacBatteryDischarging();
                return new EffectsEnvironmentStatus(onBattery, powerSaver, remote, highContrast, "macos");
            }
        }
        catch (Exception)
        {
            return new EffectsEnvironmentStatus(false, false, false, highContrast, "unavailable");
        }

        return new EffectsEnvironmentStatus(false, false, false, highContrast, "unsupported");
    }

    private static bool ReadHighContrastFromPlatform()
    {
        try
        {
            return Application.Current?.PlatformSettings?.GetColorValues()?.ContrastPreference == ColorContrastPreference.High;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Windows <c>SYSTEM_POWER_STATUS</c>: <c>ACLineStatus == 0</c> means offline (running on battery);
    /// <c>SystemStatusFlag</c> bit 0 means Battery/Energy Saver is on.
    /// </summary>
    internal static (bool OnBattery, bool PowerSaver) EvaluateWindowsPower(byte acLineStatus, byte systemStatusFlag) =>
        (acLineStatus == 0, (systemStatusFlag & 1) != 0);

    /// <summary>
    /// Linux/Unix remote desktop session variables (XRDP, X2Go, Chrome Remote Desktop, VNC).
    /// Plain SSH environment variables are deliberately ignored to avoid false positives on local desktops.
    /// </summary>
    internal static bool IsRemoteSessionFromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return HasValue(environment("XRDP_SESSION"))
            || HasValue(environment("X2GO_SESSION"))
            || HasValue(environment("CHROME_REMOTE_DESKTOP_SESSION"))
            || HasValue(environment("VNCDESKTOP"))
            || HasValue(environment("VNC_DESKTOP"));

        static bool HasValue(string? value) => !string.IsNullOrWhiteSpace(value);
    }

    /// <summary>
    /// Pure Linux <c>/sys/class/power_supply</c> evaluation: if any mains adapter reports <c>online=1</c>,
    /// the machine is on AC power; otherwise any battery reporting <c>status=Discharging</c> means battery mode.
    /// Desktops/VMs with no battery return false.
    /// </summary>
    internal static bool EvaluateLinuxPowerSupplies(IEnumerable<(string Type, string? Online, string? Status)> supplies)
    {
        ArgumentNullException.ThrowIfNull(supplies);
        bool anyBatteryDischarging = false;
        foreach ((string type, string? online, string? status) in supplies)
        {
            string normalizedType = type.Trim();
            if (string.Equals(normalizedType, "Mains", StringComparison.OrdinalIgnoreCase)
                && string.Equals(online?.Trim(), "1", StringComparison.Ordinal))
                return false;

            if (string.Equals(normalizedType, "Battery", StringComparison.OrdinalIgnoreCase)
                && string.Equals(status?.Trim(), "Discharging", StringComparison.OrdinalIgnoreCase))
                anyBatteryDischarging = true;
        }
        return anyBatteryDischarging;
    }

    /// <summary>macOS <c>IOPSGetTimeRemainingEstimate</c>: finite non-negative seconds indicate discharging on battery.</summary>
    internal static bool IsMacBatteryDischargingFromEstimate(double seconds) =>
        double.IsFinite(seconds) && seconds >= 0;

    private static bool ReadLinuxBatteryState()
    {
        const string root = "/sys/class/power_supply";
        if (!Directory.Exists(root)) return false;

        List<(string Type, string? Online, string? Status)> supplies = [];
        try
        {
            foreach (string entry in Directory.EnumerateDirectories(root))
            {
                string? type = TryReadTrimmedFile(Path.Combine(entry, "type"));
                if (string.IsNullOrEmpty(type)) continue;
                string? online = TryReadTrimmedFile(Path.Combine(entry, "online"));
                string? status = TryReadTrimmedFile(Path.Combine(entry, "status"));
                supplies.Add((type, online, status));
            }
        }
        catch (Exception)
        {
            return false;
        }

        return EvaluateLinuxPowerSupplies(supplies);
    }

    private static string? TryReadTrimmedFile(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool ReadMacLowPowerMode()
    {
        try
        {
            IntPtr processInfoClass = objc_getClass("NSProcessInfo");
            if (processInfoClass == IntPtr.Zero) return false;
            IntPtr processInfo = SendObject(processInfoClass, sel_registerName("processInfo"));
            if (processInfo == IntPtr.Zero) return false;
            IntPtr selector = sel_registerName("isLowPowerModeEnabled");
            if (SendBoolWithArg(processInfo, sel_registerName("respondsToSelector:"), selector) == 0) return false;
            return SendBool(processInfo, selector) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ReadMacBatteryDischarging()
    {
        try
        {
            return IsMacBatteryDischargingFromEstimate(IOPSGetTimeRemainingEstimate());
        }
        catch (Exception)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("/usr/lib/libobjc.dylib")]
    private static extern IntPtr objc_getClass(string name);

    [DllImport("/usr/lib/libobjc.dylib")]
    private static extern IntPtr sel_registerName(string name);

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendObject(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    private static extern byte SendBool(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    private static extern byte SendBoolWithArg(IntPtr receiver, IntPtr selector, IntPtr arg);

    [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
    private static extern double IOPSGetTimeRemainingEstimate();
}
