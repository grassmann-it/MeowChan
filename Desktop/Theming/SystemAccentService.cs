using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop.Theming;

/// <summary>Effective runtime state of the opt-in system accent option (UIX-16).</summary>
internal enum SystemAccentState
{
    Off,
    Active,
    PausedHighContrast,
    Unavailable,
}

/// <summary>Snapshot of the live OS accent observation (no user paths or PII).</summary>
internal readonly record struct SystemAccentSnapshot(SystemAccentState State, Color? RawColor, string Source)
{
    internal static readonly SystemAccentSnapshot Off = new(SystemAccentState.Off, null, "off");
}

/// <summary>
/// Event-driven coordinator for the opt-in system accent color (UIX-16).
/// Does zero work and holds zero OS/portal subscriptions while disabled (<see cref="Config.UseSystemAccent"/> is false).
/// When enabled: observes <see cref="IPlatformSettings.ColorValuesChanged"/> on Windows, macOS and Linux, plus
/// <see cref="LinuxAppearancePortal"/> on Linux for portal RGB / GNOME 47 enum / KDE accent colors.
/// High contrast always suspends the decorative system accent override (design direction §4).
/// </summary>
internal static class SystemAccentService
{
    private static bool _enabled;
    private static IPlatformSettings? _platformSettings;
    private static LinuxAppearancePortal? _linuxPortal;
    private static Color? _portalAccent;
    private static SystemAccentSnapshot _snapshot = SystemAccentSnapshot.Off;

    /// <summary>Test seam overriding platform color values; production leaves this null.</summary>
    internal static Func<(Color? Accent, bool HighContrast, string Source)>? ProbeForTests { get; set; }

    /// <summary>Raised on the UI thread when the observed system accent snapshot changes.</summary>
    internal static event Action? Changed;

    internal static bool IsEnabled => _enabled;
    internal static SystemAccentSnapshot Snapshot => _snapshot;

    /// <summary>Enables or disables live system accent observation. Safe to call repeatedly on the UI thread.</summary>
    internal static void Configure(bool enabled)
    {
        if (!enabled)
        {
            Shutdown();
            return;
        }
        bool starting = !_enabled;
        _enabled = true;
        if (starting)
        {
            if (ProbeForTests == null)
            {
                _platformSettings = Application.Current?.PlatformSettings;
                if (_platformSettings != null) _platformSettings.ColorValuesChanged += OnColorValuesChanged;
                if (OperatingSystem.IsLinux())
                {
                    _linuxPortal = new LinuxAppearancePortal(readAccent: true, readFont: false, OnLinuxPortalUpdated);
                    _linuxPortal.Start();
                }
            }
        }
        Refresh();
    }

    /// <summary>Stops all OS/portal listeners and clears the system accent overlay on <see cref="ThemeRuntime"/>.</summary>
    internal static void Shutdown()
    {
        bool hadState = _enabled || _platformSettings != null || _linuxPortal != null || _snapshot != SystemAccentSnapshot.Off || ThemeRuntime.SystemAccent != null;
        _enabled = false;
        if (_platformSettings != null)
        {
            _platformSettings.ColorValuesChanged -= OnColorValuesChanged;
            _platformSettings = null;
        }
        _linuxPortal?.Dispose();
        _linuxPortal = null;
        _portalAccent = null;
        _snapshot = SystemAccentSnapshot.Off;
        if (ThemeRuntime.SystemAccent != null)
            MotionPolicy.WhileThemeChanges(() => ThemeRuntime.SetSystemAccent(null));
        if (hadState) Changed?.Invoke();
    }

    /// <summary>Re-reads the active platform accent signal (for tests or live platform events).</summary>
    internal static void Refresh()
    {
        if (!_enabled) return;
        SystemAccentSnapshot next = ReadCurrentSnapshot();
        bool snapshotChanged = next != _snapshot;
        _snapshot = next;
        Color? effectiveRaw = next.State == SystemAccentState.Active ? next.RawColor : null;
        if (ThemeRuntime.SystemAccent != effectiveRaw)
            MotionPolicy.WhileThemeChanges(() => ThemeRuntime.SetSystemAccent(effectiveRaw));
        if (snapshotChanged) Changed?.Invoke();
    }

    internal static SystemAccentSnapshot Evaluate(Color? rawAccent, bool highContrast, string source)
    {
        if (highContrast) return new(SystemAccentState.PausedHighContrast, null, source);
        if (rawAccent is { A: > 0 } color)
            return new(SystemAccentState.Active, Color.FromRgb(color.R, color.G, color.B), source);
        return new(SystemAccentState.Unavailable, null, source);
    }

    private static SystemAccentSnapshot ReadCurrentSnapshot()
    {
        if (ProbeForTests is { } probe)
        {
            var (accent, probeHighContrast, source) = probe();
            return Evaluate(accent, probeHighContrast, source);
        }

        PlatformColorValues? values = null;
        try { values = Application.Current?.PlatformSettings?.GetColorValues(); }
        catch (Exception) { values = null; }

        bool highContrast = values?.ContrastPreference == ColorContrastPreference.High;
        Color? platformAccent = values is { AccentColor1.A: > 0 } v ? v.AccentColor1 : null;

        if (OperatingSystem.IsLinux())
        {
            if (_portalAccent is { } portalColor)
                return Evaluate(portalColor, highContrast, "linux-portal");
            return Evaluate(platformAccent, highContrast, "avalonia-platform");
        }
        string sourceName = OperatingSystem.IsWindows() ? "windows-accent"
            : OperatingSystem.IsMacOS() ? "macos-controlAccentColor"
            : "avalonia-platform";
        return Evaluate(platformAccent, highContrast, sourceName);
    }

    private static void OnColorValuesChanged(object? sender, PlatformColorValues values)
    {
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }

    private static void OnLinuxPortalUpdated(LinuxPortalAppearance appearance)
    {
        if (!_enabled) return;
        _portalAccent = appearance.AccentColor;
        Refresh();
    }
}
