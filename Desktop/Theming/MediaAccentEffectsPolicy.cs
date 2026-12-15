using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;

namespace MeowChan.Desktop.Theming;

/// <summary>Why dynamic design effects (such as FX-06 media accent extraction) are currently suppressed.</summary>
internal enum MediaAccentEffectsBlockReason
{
    None,
    DisabledBySetting,
    SepiaTheme,
    HighContrast,
    BatteryOrPowerSaver,
    RemoteDesktop
}

/// <summary>Snapshot of OS power and remote-session signals probed off the UI thread.</summary>
internal readonly record struct MediaAccentPowerEnvironment(
    bool OnBattery,
    bool PowerSaver,
    bool RemoteDesktop)
{
    internal static readonly MediaAccentPowerEnvironment Normal = new(false, false, false);

    internal bool BlocksEffects => OnBattery || PowerSaver || RemoteDesktop;

    internal MediaAccentEffectsEnvironment WithHighContrast(bool highContrast) =>
        new(highContrast, OnBattery, PowerSaver, RemoteDesktop);
}

/// <summary>Snapshot of OS accessibility, power and remote-session signals relevant to design effects.</summary>
internal readonly record struct MediaAccentEffectsEnvironment(
    bool HighContrast,
    bool OnBattery,
    bool PowerSaver,
    bool RemoteDesktop);

/// <summary>Result of evaluating the FX-06 fallback chain for a given configuration and environment.</summary>
internal readonly record struct MediaAccentEffectsDecision(bool Allowed, MediaAccentEffectsBlockReason Reason);

/// <summary>
/// FX-06 fallback chain: respects the opt-in setting, Sepia's fixed palette, OS high-contrast mode (always off),
/// and battery / power-saver / Remote Desktop sessions when “Disable effects on battery or Remote Desktop” is enabled.
/// Probes run only when dynamic effects are actually requested so “System” and “Custom” incur zero overhead.
/// </summary>
internal static class MediaAccentEffectsPolicy
{
    /// <summary>Bounded cache window for off-UI OS power/remote probes while the battery/RDP rule is enabled.</summary>
    internal const int PowerProbeCacheTtlMsDefault = 5_000;
    internal const int PowerProbeCacheTtlMsMinimum = 0;
    internal const int PowerProbeCacheTtlMsMaximum = 60_000;

    internal static int ClampPowerProbeCacheTtlMs(int milliseconds) =>
        Math.Clamp(milliseconds, PowerProbeCacheTtlMsMinimum, PowerProbeCacheTtlMsMaximum);

    internal static MediaAccentEffectsDecision Evaluate(
        string? accentColorMode,
        bool disableOnBatteryOrRdp,
        bool isSepiaTheme,
        MediaAccentEffectsEnvironment environment)
    {
        if (!AccentColorMode.IsFromMedia(accentColorMode))
            return new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.DisabledBySetting);
        if (isSepiaTheme)
            return new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.SepiaTheme);
        if (environment.HighContrast)
            return new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.HighContrast);
        if (disableOnBatteryOrRdp && environment.RemoteDesktop)
            return new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.RemoteDesktop);
        if (disableOnBatteryOrRdp && (environment.OnBattery || environment.PowerSaver))
            return new MediaAccentEffectsDecision(false, MediaAccentEffectsBlockReason.BatteryOrPowerSaver);
        return new MediaAccentEffectsDecision(true, MediaAccentEffectsBlockReason.None);
    }

    internal static MediaAccentEffectsEnvironment ReadEnvironment()
    {
        bool highContrast = ReadHighContrast();
        return ReadPowerAndRemoteEnvironment().WithHighContrast(highContrast);
    }

    /// <summary>
    /// Reads OS battery, power-saver, and remote-session state without touching UI/Avalonia objects.
    /// Designed to run strictly off the UI dispatcher thread.
    /// </summary>
    internal static MediaAccentPowerEnvironment ReadPowerAndRemoteEnvironment()
    {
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
                onBattery = ReadMacOnBattery();
                remoteDesktop = IsRemoteDesktopEnvironment(Environment.GetEnvironmentVariable);
            }
        }
        catch (Exception)
        {
            // Best-effort probes must never crash the desktop UI.
        }

        return new MediaAccentPowerEnvironment(onBattery, powerSaver, remoteDesktop);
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

    [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
    private static extern nint IOPSCopyPowerSourcesInfo();

    [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
    private static extern nint IOPSGetProvidingPowerSourceType(nint sources);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern nint CFStringGetLength(nint value);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern ushort CFStringGetCharacterAtIndex(nint value, nint index);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint value);

    /// <summary>True when <c>pmset -g batt</c> output reports that the Mac currently draws from its battery.</summary>
    internal static bool ParseMacPmsetOnBattery(string? output) =>
        !string.IsNullOrEmpty(output) && output.Contains("'Battery Power'", StringComparison.OrdinalIgnoreCase);

    private static bool ReadMacOnBattery()
    {
        try
        {
            nint sources = IOPSCopyPowerSourcesInfo();
            if (sources == 0) return false;
            try
            {
                nint type = IOPSGetProvidingPowerSourceType(sources);
                return type != 0 && CFStringGetLength(type) == "Battery Power".Length
                    && CFStringGetCharacterAtIndex(type, 0) == 'B';
            }
            finally { CFRelease(sources); }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ReadMacLowPowerMode()
    {
        IntPtr processInfoClass = objc_getClass("NSProcessInfo");
        if (processInfoClass == IntPtr.Zero) return false;
        IntPtr processInfo = SendObject(processInfoClass, sel_registerName("processInfo"));
        return processInfo != IntPtr.Zero && SendBool(processInfo, sel_registerName("isLowPowerModeEnabled")) != 0;
    }
}
