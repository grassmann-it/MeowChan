using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// FX-11 runtime gate for opt-in elevation shadows (Dock, Popup, Dialog) and focus/hover glow.
/// Default is off in 1.2.0 so disabled installations incur zero shadow/style overhead.
/// Automatically suppresses effects in fullscreen, high contrast, and on battery or RDP when configured.
/// </summary>
internal static class DesignEffectsPolicy
{
    internal const string ActiveClass = "effects-elevation-glow";
    internal const bool DefaultElevationAndFocusGlow = false;
    internal const bool DefaultDisableEffectsOnBatteryOrRdp = true;

    private const int SmRemoteSession = 0x1000;
    private const byte BatteryFlagNoSystemBattery = 128;

    private static bool _elevationAndFocusGlow = DefaultElevationAndFocusGlow;
    private static bool _disableOnBatteryOrRdp = DefaultDisableEffectsOnBatteryOrRdp;
    private static bool _onBattery;
    private static bool _rdpSession;
    private static bool _highContrast;
    private static bool _installed;
    private static int _subscribers;
    private static bool _observing;
    private static EventHandler<PlatformColorValues>? _colorHandler;
    private static readonly ConditionalWeakTable<TopLevel, object> Attached = new();

    internal static event EventHandler? Changed;

    internal static bool ElevationAndFocusGlowEnabled => _elevationAndFocusGlow;
    internal static bool DisableOnBatteryOrRdp => _disableOnBatteryOrRdp;
    internal static bool IsOnBatterySignal => _onBattery;
    internal static bool IsRdpSignal => _rdpSession;
    internal static bool IsHighContrastSignal => _highContrast;
    internal static int Subscribers => _subscribers;
    internal static bool IsObservingSystemSignals => _observing;

    /// <summary>
    /// True when elevation and focus-glow effects may apply to non-fullscreen windows right now.
    /// </summary>
    internal static bool IsAllowed => Resolve(
        _elevationAndFocusGlow,
        _disableOnBatteryOrRdp,
        _onBattery,
        _rdpSession,
        _highContrast,
        isFullScreen: false,
        FromEnvironment(Environment.GetEnvironmentVariable));

    internal static bool ShouldApply(TopLevel top)
    {
        ArgumentNullException.ThrowIfNull(top);
        bool fullScreen = top is Window { WindowState: WindowState.FullScreen };
        return Resolve(
            _elevationAndFocusGlow,
            _disableOnBatteryOrRdp,
            _onBattery,
            _rdpSession,
            _highContrast,
            fullScreen,
            FromEnvironment(Environment.GetEnvironmentVariable));
    }

    internal static bool Resolve(
        bool optInEnabled,
        bool disableOnBatteryOrRdp,
        bool isOnBattery,
        bool isRdpSession,
        bool isHighContrast,
        bool isFullScreen,
        bool? environmentOverride = null)
    {
        if (environmentOverride == false) return false;
        if (isFullScreen || isHighContrast) return false;
        if (disableOnBatteryOrRdp && (isOnBattery || isRdpSession)) return false;
        return environmentOverride ?? optInEnabled;
    }

    internal static bool? FromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? raw = environment("MEOWCHAN_EFFECTS")?.Trim().ToLowerInvariant();
        if (raw is "off" or "0" or "false" or "no") return false;
        if (raw is "on" or "1" or "true" or "yes") return true;
        return null;
    }

    internal static void SetSettings(bool elevationAndFocusGlow, bool disableOnBatteryOrRdp)
    {
        bool changed = _elevationAndFocusGlow != elevationAndFocusGlow
            || _disableOnBatteryOrRdp != disableOnBatteryOrRdp;
        _elevationAndFocusGlow = elevationAndFocusGlow;
        _disableOnBatteryOrRdp = disableOnBatteryOrRdp;
        UpdateObservers();
        if (elevationAndFocusGlow) RefreshSignals(raiseIfUnchanged: changed);
        else if (changed) Raise();
    }

    internal static void SetSignalsForTests(bool onBattery, bool rdpSession, bool highContrast)
    {
        bool changed = _onBattery != onBattery || _rdpSession != rdpSession || _highContrast != highContrast;
        _onBattery = onBattery;
        _rdpSession = rdpSession;
        _highContrast = highContrast;
        if (changed) Raise();
    }

    internal static void ResetForTests()
    {
        _elevationAndFocusGlow = DefaultElevationAndFocusGlow;
        _disableOnBatteryOrRdp = DefaultDisableEffectsOnBatteryOrRdp;
        _onBattery = false;
        _rdpSession = false;
        _highContrast = false;
        UpdateObservers();
    }

    internal static void RefreshSignals(bool raiseIfUnchanged = false)
    {
        bool battery = ReadOnBattery();
        bool rdp = ReadRdpSession();
        bool highContrast = ReadHighContrast();
        bool changed = _onBattery != battery || _rdpSession != rdp || _highContrast != highContrast;
        _onBattery = battery;
        _rdpSession = rdp;
        _highContrast = highContrast;
        if (changed || raiseIfUnchanged) Raise();
    }

    internal static void Apply(TopLevel top)
    {
        ArgumentNullException.ThrowIfNull(top);
        top.Classes.Set(ActiveClass, ShouldApply(top));
    }

    internal static void Attach(TopLevel top)
    {
        ArgumentNullException.ThrowIfNull(top);
        if (Attached.TryGetValue(top, out _)) return;
        Attached.Add(top, top);
        WeakReference<TopLevel> weak = new(top);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (weak.TryGetTarget(out TopLevel? alive)) Apply(alive);
            else { Changed -= handler; Interlocked.Decrement(ref _subscribers); }
        };
        Changed += handler;
        Interlocked.Increment(ref _subscribers);
        top.Loaded += (_, _) => MarkElevationHost(top);

        EventHandler<AvaloniaPropertyChangedEventArgs>? stateHandler = null;
        Window? window = top as Window;
        if (window != null)
        {
            stateHandler = (_, e) =>
            {
                if (e.Property == Window.WindowStateProperty && weak.TryGetTarget(out TopLevel? alive))
                    Apply(alive);
            };
            window.PropertyChanged += stateHandler;
        }

        top.Closed += (_, _) =>
        {
            Changed -= handler;
            Interlocked.Decrement(ref _subscribers);
            if (window != null && stateHandler != null) window.PropertyChanged -= stateHandler;
        };
        Apply(top);
    }

    internal static void Install()
    {
        if (_installed) return;
        _installed = true;
        if (_elevationAndFocusGlow) RefreshSignals();
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            Attach(window);
            if (_elevationAndFocusGlow) RefreshSignals();
        });
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<PopupRoot>((root, _) => Attach(root));
        Control.LoadedEvent.AddClassHandler<PopupRoot>((root, _) => Attach(root));
        UpdateObservers();
    }

    /// <summary>
    /// Couples the system-signal observer (and with it all battery/sysfs/RDP/contrast reads) to the opt-in:
    /// nothing is subscribed or read while the effect is off.
    /// </summary>
    private static void UpdateObservers()
    {
        if (!_installed) return;
        bool want = _elevationAndFocusGlow;
        if (want == _observing) return;
        if (Application.Current?.PlatformSettings is not { } platform) return;
        if (want)
        {
            _colorHandler = (_, _) => { if (_elevationAndFocusGlow) RefreshSignals(); };
            platform.ColorValuesChanged += _colorHandler;
        }
        else if (_colorHandler != null)
        {
            platform.ColorValuesChanged -= _colorHandler;
            _colorHandler = null;
        }
        _observing = want;
    }

    private static void MarkElevationHost(TopLevel top)
    {
        // Popups and dialogs have no XAML-declared Border; tag the template border of the real host so the
        // elevation styles reach it. Done once per host; classes are inert unless the policy class is set.
        try
        {
            if (top is PopupRoot)
            {
                Border? border = top.GetVisualDescendants().OfType<Border>().FirstOrDefault();
                border?.Classes.Add("workspace-elevation-popup");
            }
            else if (top is Window { Owner: not null } dialog)
            {
                Border? border = dialog.GetVisualDescendants().OfType<Border>().FirstOrDefault();
                border?.Classes.Add("workspace-elevation-dialog");
            }
        }
        catch (Exception) { /* purely decorative */ }
    }

    internal static bool ReadOnBattery()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (GetSystemPowerStatus(out SystemPowerStatus status))
                    return status.ACLineStatus == 0 && (status.BatteryFlag & BatteryFlagNoSystemBattery) == 0;
                return false;
            }
            if (OperatingSystem.IsLinux()) return ReadLinuxOnBattery("/sys/class/power_supply");
            if (OperatingSystem.IsMacOS()) return ReadMacOnBattery();
            return false;
        }
        catch (Exception) { return false; }
    }

    internal static bool ReadMacOnBattery()
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo("pmset", "-g batt")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process == null) return false;
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(1500)) { process.Kill(); return false; }
            return ParseMacPowerSource(output);
        }
        catch (Exception) { return false; }
    }

    /// <summary>True when `pmset -g batt` reports that the Mac currently draws from its battery (not AC).</summary>
    internal static bool ParseMacPowerSource(string? pmsetOutput) =>
        pmsetOutput != null && pmsetOutput.Contains("drawing from 'Battery Power'", StringComparison.OrdinalIgnoreCase);

    internal static bool ReadLinuxOnBattery(string powerSupplyRoot)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(powerSupplyRoot) || !Directory.Exists(powerSupplyRoot)) return false;
            bool batteryDischarging = false;
            foreach (string entry in Directory.EnumerateDirectories(powerSupplyRoot))
            {
                string typePath = Path.Combine(entry, "type");
                if (!File.Exists(typePath)) continue;
                string type = File.ReadAllText(typePath).Trim();
                if (string.Equals(type, "Mains", StringComparison.OrdinalIgnoreCase))
                {
                    string onlinePath = Path.Combine(entry, "online");
                    if (File.Exists(onlinePath) && File.ReadAllText(onlinePath).Trim() == "1")
                        return false;
                }
                else if (string.Equals(type, "Battery", StringComparison.OrdinalIgnoreCase))
                {
                    string statusPath = Path.Combine(entry, "status");
                    if (File.Exists(statusPath)
                        && string.Equals(File.ReadAllText(statusPath).Trim(), "Discharging", StringComparison.OrdinalIgnoreCase))
                        batteryDischarging = true;
                }
            }
            return batteryDischarging;
        }
        catch (Exception) { return false; }
    }

    internal static bool ReadRdpSession()
    {
        try
        {
            if (IsRdpFromEnvironment(Environment.GetEnvironmentVariable)) return true;
            if (OperatingSystem.IsWindows()) return GetSystemMetrics(SmRemoteSession) != 0;
            return false;
        }
        catch (Exception) { return false; }
    }

    internal static bool IsRdpFromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? sessionName = environment("SESSIONNAME")?.Trim();
        if (!string.IsNullOrEmpty(sessionName) && sessionName.StartsWith("RDP-", StringComparison.OrdinalIgnoreCase))
            return true;
        return !string.IsNullOrWhiteSpace(environment("XRDP_SESSION"));
    }

    internal static bool ReadHighContrast()
    {
        try
        {
            return Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;
        }
        catch (Exception) { return false; }
    }

    private static void Raise()
    {
        if (Dispatcher.UIThread.CheckAccess()) Changed?.Invoke(null, EventArgs.Empty);
        else Dispatcher.UIThread.Post(() => Changed?.Invoke(null, EventArgs.Empty));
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
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
