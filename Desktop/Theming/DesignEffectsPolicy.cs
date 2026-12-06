using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;

namespace MeowChan.Desktop.Theming;

/// <summary>Why dynamic design effects (such as FX-06 media accent extraction) are currently suppressed.</summary>
internal enum DesignEffectsBlockReason
{
    None,
    DisabledBySetting,
    SepiaTheme,
    HighContrast,
    BatteryOrPowerSaver,
    RemoteDesktop
}

/// <summary>Snapshot of OS accessibility, power and remote-session signals relevant to design effects.</summary>
internal readonly record struct DesignEffectsEnvironment(
    bool HighContrast,
    bool OnBattery,
    bool PowerSaver,
    bool RemoteDesktop);

/// <summary>Result of evaluating the FX-06 fallback chain for a given configuration and environment.</summary>
internal readonly record struct DesignEffectsDecision(bool Allowed, DesignEffectsBlockReason Reason);

/// <summary>
/// FX-06 fallback chain: respects the opt-in setting, Sepia's fixed palette, OS high-contrast mode (always off),
/// and battery / power-saver / Remote Desktop sessions when “Disable effects on battery or Remote Desktop” is enabled.
/// Probes run only when dynamic effects are actually requested so “System” and “Custom” incur zero overhead.
/// </summary>
internal static class DesignEffectsPolicy
{
    internal static DesignEffectsDecision Evaluate(
        string? accentColorMode,
        bool disableOnBatteryOrRdp,
        bool isSepiaTheme,
        DesignEffectsEnvironment environment)
    {
        if (!AccentColorMode.IsFromMedia(accentColorMode))
            return new DesignEffectsDecision(false, DesignEffectsBlockReason.DisabledBySetting);
        if (isSepiaTheme)
            return new DesignEffectsDecision(false, DesignEffectsBlockReason.SepiaTheme);
        if (environment.HighContrast)
            return new DesignEffectsDecision(false, DesignEffectsBlockReason.HighContrast);
        if (disableOnBatteryOrRdp && environment.RemoteDesktop)
            return new DesignEffectsDecision(false, DesignEffectsBlockReason.RemoteDesktop);
        if (disableOnBatteryOrRdp && (environment.OnBattery || environment.PowerSaver))
            return new DesignEffectsDecision(false, DesignEffectsBlockReason.BatteryOrPowerSaver);
        return new DesignEffectsDecision(true, DesignEffectsBlockReason.None);
    }

    internal static DesignEffectsEnvironment ReadEnvironment()
    {
        bool highContrast = ReadHighContrast();
        bool onBattery = false;
        bool powerSaver = false;
        bool remoteDesktop = false;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                remoteDesktop = GetSystemMetrics(SmRemoteSession) != 0;
                if (GetSystemPowerStatus(out SystemPowerStatus status))
                    (onBattery, powerSaver) = EvaluateWindowsPowerStatus(status.ACLineStatus, status.SystemStatusFlag);
            }
            else if (OperatingSystem.IsLinux())
            {
                onBattery = DetectLinuxBattery("/sys/class/power_supply");
                remoteDesktop = IsRemoteDesktopEnvironment(Environment.GetEnvironmentVariable);
            }
            else if (OperatingSystem.IsMacOS())
            {
                powerSaver = ReadMacLowPowerMode();
                remoteDesktop = IsRemoteDesktopEnvironment(Environment.GetEnvironmentVariable);
            }
        }
        catch (Exception)
        {
            // Best-effort probes must never crash the desktop UI.
        }

        return new DesignEffectsEnvironment(highContrast, onBattery, powerSaver, remoteDesktop);
    }

    internal static (bool OnBattery, bool PowerSaver) EvaluateWindowsPowerStatus(byte acLineStatus, byte systemStatusFlag) =>
        (acLineStatus == 0, systemStatusFlag == 1);

    /// <summary>
    /// Reads Linux sysfs power supply entries: on battery when a battery reports <c>Discharging</c>
    /// and no mains adapter reports <c>online = 1</c>. Desktops without batteries return false.
    /// </summary>
    internal static bool DetectLinuxBattery(string powerSupplyRoot)
    {
        if (string.IsNullOrWhiteSpace(powerSupplyRoot) || !Directory.Exists(powerSupplyRoot)) return false;
        bool anyBatteryDischarging = false;
        bool anyMainsOnline = false;
        try
        {
            foreach (string entry in Directory.EnumerateDirectories(powerSupplyRoot))
            {
                string typePath = Path.Combine(entry, "type");
                if (!File.Exists(typePath)) continue;
                string type = File.ReadAllText(typePath).Trim();
                if (string.Equals(type, "Mains", StringComparison.OrdinalIgnoreCase))
                {
                    string onlinePath = Path.Combine(entry, "online");
                    if (File.Exists(onlinePath) && File.ReadAllText(onlinePath).Trim() == "1")
                        anyMainsOnline = true;
                }
                else if (string.Equals(type, "Battery", StringComparison.OrdinalIgnoreCase))
                {
                    string statusPath = Path.Combine(entry, "status");
                    if (File.Exists(statusPath)
                        && string.Equals(File.ReadAllText(statusPath).Trim(), "Discharging", StringComparison.OrdinalIgnoreCase))
                    {
                        anyBatteryDischarging = true;
                    }
                }
            }
        }
        catch (Exception)
        {
            return false;
        }
        return anyBatteryDischarging && !anyMainsOnline;
    }

    /// <summary>Detects RDP/VNC/X2Go/remote-X11 sessions from standard Unix session environment variables.</summary>
    internal static bool IsRemoteDesktopEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (!string.IsNullOrWhiteSpace(environment("XRDP_SESSION"))
            || !string.IsNullOrWhiteSpace(environment("XRDP_SOCKET_PATH"))
            || !string.IsNullOrWhiteSpace(environment("X2GO_SESSION"))
            || !string.IsNullOrWhiteSpace(environment("VNCDESKTOP")))
            return true;

        if (!string.IsNullOrWhiteSpace(environment("SSH_CONNECTION"))
            || !string.IsNullOrWhiteSpace(environment("SSH_CLIENT")))
        {
            string? display = environment("DISPLAY")?.Trim();
            // Local X11 displays start with ':'; SSH X11 forwarding uses localhost:10.0 or host:N.
            if (!string.IsNullOrEmpty(display) && !display.StartsWith(':'))
                return true;
        }
        return false;
    }

    private static bool ReadHighContrast()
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

    private const int SmRemoteSession = 0x1000;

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

    [DllImport("kernel32.dll")]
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

    private static bool ReadMacLowPowerMode()
    {
        IntPtr processInfoClass = objc_getClass("NSProcessInfo");
        if (processInfoClass == IntPtr.Zero) return false;
        IntPtr processInfo = SendObject(processInfoClass, sel_registerName("processInfo"));
        return processInfo != IntPtr.Zero && SendBool(processInfo, sel_registerName("isLowPowerModeEnabled")) != 0;
    }
}
