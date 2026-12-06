using System;
using Avalonia;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace MeowChan.Desktop.Motion;

/// <summary>Effective motion tier after environment, setting, OS signal, high-contrast and battery/RDP rules.</summary>
internal enum MotionLevel
{
    /// <summary>No animations or composition transitions run; zero visual/composition cost.</summary>
    Off,
    /// <summary>Calm opacity fades only; no hover scaling, slide/translation offsets or animated sidebar playback.</summary>
    Reduced,
    /// <summary>Full motion: opacity fades plus composition hover scale, dock transitions and image crossfades.</summary>
    Full
}

/// <summary>
/// D1 / FX-09: the one answer to "may the interface move, and how much?".
/// <list type="bullet">
/// <item><b>Environment</b>: <c>MEOWCHAN_MOTION=off|reduced|on|full</c> or <c>MEOWCHAN_REDUCED_MOTION=1|0</c>. Read live, so tests and the harness
/// (which runs every capture and smoke with motion off) need no restart.</item>
/// <item><b>Setting</b>: Settings → Interface → Effects → Motion: Auto (<c>System</c>, default), Full (<c>On</c>), Reduced (<c>Reduced</c>), Off (<c>Off</c>).</item>
/// <item><b>OS &amp; environment signals</b>: the system's reduced-motion setting (<see cref="OsMotionSignal"/>), high-contrast mode,
/// and battery/power-saver/RDP suppression (<see cref="EffectsEnvironmentSignal"/>) when enabled.</item>
/// </list>
/// "Off" puts the class <c>motion-off</c> on every TopLevel (windows at once, popups through <see cref="Apply"/>); the transition
/// styles in WorkspaceStyles.axaml only apply below a TopLevel without that class, so toggling at run time needs no restart.
/// "Reduced" puts <c>motion-reduced</c> on every TopLevel and keeps only short non-spatial opacity fades.
/// Progress and spinners are state, not decoration, and are never switched off.
/// </summary>
internal static class MotionPolicy
{
    internal const string OffClass = "motion-off";
    internal const string ReducedClass = "motion-reduced";
    internal const string System = "System", On = "On", ReducedMode = "Reduced", Off = "Off";
    internal const string Auto = System, Full = On;

    private static string _setting = System;
    private static bool _osReduced;
    private static bool _highContrast;
    private static bool _batteryOrRdpConstrained;
    private static bool _disableEffectsOnBatteryOrRdp = true;
    private static bool _installed;
    private static int _themeChanges, _subscribers;
    private static readonly ConditionalWeakTable<TopLevel, object> Attached = new();

    /// <summary>Raised on the UI thread whenever the effective answer may have changed.</summary>
    internal static event EventHandler? Changed;

    /// <summary>Effective motion tier right now (Off, Reduced or Full).</summary>
    internal static MotionLevel Level => _themeChanges > 0
        ? MotionLevel.Off
        : ResolveLevel(LevelFromEnvironment(Environment.GetEnvironmentVariable), _setting, _osReduced, _highContrast, _batteryOrRdpConstrained, _disableEffectsOnBatteryOrRdp);

    /// <summary>True when nothing may animate right now (environment, high-contrast/battery/RDP, setting, or the operating system).</summary>
    internal static bool IsOff => Level == MotionLevel.Off;

    /// <summary>True when spatial micro-animations (scale/slide) are off and only calm opacity fades run.</summary>
    internal static bool IsReduced => Level == MotionLevel.Reduced;

    /// <summary>True when full motion (including composition hover scale and dock slide) may run.</summary>
    internal static bool IsFull => Level == MotionLevel.Full;

    /// <summary>True when motion is either Reduced or Off (suppresses spatial motion and auto-looping decoration).</summary>
    internal static bool Reduced => Level != MotionLevel.Full;

    internal static bool DecorationsOff => IsOff || Theming.DesignTokenRuntime.PersonalMotionOff;

    /// <summary>Live <see cref="Changed"/> subscriptions made by <see cref="Attach"/> (one per window or popup root, never more).</summary>
    internal static int Subscribers => _subscribers;

    internal static string Setting => _setting;
    internal static bool OsReduced => _osReduced;
    internal static bool HighContrast => _highContrast;
    internal static bool BatteryOrRdpConstrained => _batteryOrRdpConstrained;
    internal static bool DisableEffectsOnBatteryOrRdp => _disableEffectsOnBatteryOrRdp;

    /// <summary><c>Environment ?? Setting ?? OsSignal</c>; <paramref name="environment"/> is true for off, false for on, null for no say.</summary>
    internal static bool Resolve(bool? environment, string setting, bool osReduced) =>
        environment ?? NormalizeSetting(setting) switch { Off => true, On => false, ReducedMode => false, _ => osReduced };

    /// <summary>
    /// Full FX-09 resolution: environment override wins; otherwise high contrast and (when enabled) battery/power-saver/RDP
    /// force <see cref="MotionLevel.Off"/>; otherwise the setting (<c>Auto/System</c>, <c>Full/On</c>, <c>Reduced</c>, <c>Off</c>)
    /// and the OS reduced-motion signal decide.
    /// </summary>
    internal static MotionLevel ResolveLevel(
        MotionLevel? environment,
        string setting,
        bool osReduced,
        bool highContrast,
        bool batteryOrRdpConstrained,
        bool disableEffectsOnBatteryOrRdp)
    {
        if (environment is { } forced) return forced;
        if (highContrast) return MotionLevel.Off;
        if (disableEffectsOnBatteryOrRdp && batteryOrRdpConstrained) return MotionLevel.Off;
        return NormalizeSetting(setting) switch
        {
            Off => MotionLevel.Off,
            ReducedMode => MotionLevel.Reduced,
            On => MotionLevel.Full,
            _ => osReduced ? MotionLevel.Off : MotionLevel.Full
        };
    }

    /// <summary>
    /// The environment's say: <c>MEOWCHAN_MOTION=off</c> and <c>MEOWCHAN_REDUCED_MOTION=1|true|yes|on</c> mean off (the reader's two
    /// original names keep working); <c>MEOWCHAN_MOTION=on</c> and <c>MEOWCHAN_REDUCED_MOTION=0|false|no|off</c> force motion on; null otherwise.
    /// Off wins when both are set.
    /// </summary>
    internal static bool? FromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? motion = environment("MEOWCHAN_MOTION")?.Trim().ToLowerInvariant();
        string? reduced = environment("MEOWCHAN_REDUCED_MOTION")?.Trim().ToLowerInvariant();
        if (motion == "off" || reduced is "1" or "true" or "yes" or "on") return true;
        if (motion is "on" or "full" || reduced is "0" or "false" or "no" or "off") return false;
        return null;
    }

    /// <summary>Environment override with 3-tier support (<c>off</c>, <c>reduced</c>, <c>on</c>/<c>full</c>); <c>off</c> wins when conflicting.</summary>
    internal static MotionLevel? LevelFromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? motion = environment("MEOWCHAN_MOTION")?.Trim().ToLowerInvariant();
        string? reduced = environment("MEOWCHAN_REDUCED_MOTION")?.Trim().ToLowerInvariant();
        if (motion == "off" || reduced is "1" or "true" or "yes" or "on") return MotionLevel.Off;
        if (motion == "reduced") return MotionLevel.Reduced;
        if (motion is "on" or "full" || reduced is "0" or "false" or "no" or "off") return MotionLevel.Full;
        return null;
    }

    internal static string NormalizeSetting(string? value)
    {
        string? trimmed = value?.Trim();
        if (string.Equals(trimmed, Off, StringComparison.OrdinalIgnoreCase)) return Off;
        if (string.Equals(trimmed, ReducedMode, StringComparison.OrdinalIgnoreCase)) return ReducedMode;
        if (string.Equals(trimmed, On, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Full", StringComparison.OrdinalIgnoreCase)) return On;
        return System;
    }

    /// <summary>Applies the saved "Motion / Animations" setting; a change re-evaluates every open window.</summary>
    internal static void SetSetting(string? value)
    {
        string normalized = NormalizeSetting(value);
        if (normalized == _setting) return;
        bool wasOff = _setting == Off;
        _setting = normalized;
        if (wasOff && normalized != Off && _disableEffectsOnBatteryOrRdp)
            EffectsEnvironmentSignal.RefreshNow();
        Raise();
    }

    /// <summary>Applies the saved "Disable effects on battery or Remote Desktop" setting.</summary>
    internal static void SetDisableEffectsOnBatteryOrRdp(bool value)
    {
        if (value == _disableEffectsOnBatteryOrRdp) return;
        _disableEffectsOnBatteryOrRdp = value;
        if (value && _setting != Off)
            EffectsEnvironmentSignal.RefreshNow();
        Raise();
    }

    /// <summary>Records what the operating system says; a change re-evaluates every open window.</summary>
    internal static void SetOsReduced(bool reduced)
    {
        if (reduced == _osReduced) return;
        _osReduced = reduced;
        Raise();
    }

    /// <summary>Records OS high-contrast state; a change re-evaluates every open window.</summary>
    internal static void SetHighContrast(bool highContrast)
    {
        if (highContrast == _highContrast) return;
        _highContrast = highContrast;
        Raise();
    }

    /// <summary>Records battery/power-saver/RDP suppression state; a change re-evaluates every open window.</summary>
    internal static void SetBatteryOrRdpConstrained(bool constrained)
    {
        if (constrained == _batteryOrRdpConstrained) return;
        _batteryOrRdpConstrained = constrained;
        Raise();
    }

    /// <summary>
    /// Who decides right now, for the start-up summary: <c>animations OFF, decided by the environment (MEOWCHAN_MOTION=off)</c>,
    /// <c>... by high contrast</c>, <c>... by battery/RDP</c>, <c>... by the setting (Off)</c> or <c>... by the OS signal (detected OFF)</c>.
    /// </summary>
    internal static string DescribeSource() =>
        DescribeSource(Environment.GetEnvironmentVariable, _setting, _osReduced, OsMotionSignal.Status,
            _highContrast, _batteryOrRdpConstrained, _disableEffectsOnBatteryOrRdp);

    internal static string DescribeSource(Func<string, string?> environment, string setting, bool osReduced, OsMotionStatus os) =>
        DescribeSource(environment, setting, osReduced, os, highContrast: false, batteryOrRdpConstrained: false, disableEffectsOnBatteryOrRdp: false);

    internal static string DescribeSource(
        Func<string, string?> environment,
        string setting,
        bool osReduced,
        OsMotionStatus os,
        bool highContrast,
        bool batteryOrRdpConstrained,
        bool disableEffectsOnBatteryOrRdp)
    {
        MotionLevel? fromEnvironment = LevelFromEnvironment(environment);
        MotionLevel effective = ResolveLevel(fromEnvironment, setting, osReduced, highContrast, batteryOrRdpConstrained, disableEffectsOnBatteryOrRdp);
        string state = effective switch
        {
            MotionLevel.Off => "animations OFF",
            MotionLevel.Reduced => "animations REDUCED",
            _ => "animations ON"
        };
        if (fromEnvironment != null)
            return state + ", decided by the environment (" + (environment("MEOWCHAN_MOTION") is { Length: > 0 } motion
                ? "MEOWCHAN_MOTION=" + motion : "MEOWCHAN_REDUCED_MOTION=" + environment("MEOWCHAN_REDUCED_MOTION")) + ")";
        if (highContrast) return state + ", decided by high contrast";
        if (disableEffectsOnBatteryOrRdp && batteryOrRdpConstrained) return state + ", decided by battery/RDP";
        string normalized = NormalizeSetting(setting);
        if (normalized != System) return state + ", decided by the setting (" + normalized + ")";
        return state + ", decided by the OS signal (" + PlatformDiagnostics.MotionSummary(os) + ")";
    }

    /// <summary>Re-evaluates now, for example after the environment changed in a test.</summary>
    internal static void Refresh() => Raise();

    /// <summary>
    /// Puts or removes <c>motion-off</c> and <c>motion-reduced</c> on the TopLevel that hosts <paramref name="element"/>
    /// (the element itself when it is one), so a popup's own root follows the policy too. Safe to call repeatedly.
    /// </summary>
    internal static void Apply(StyledElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        StyledElement target = element is Visual visual && TopLevel.GetTopLevel(visual) is { } top ? top : element;
        MotionLevel level = Level;
        target.Classes.Set(OffClass, DecorationsOff);
        target.Classes.Set(ReducedClass, level == MotionLevel.Reduced);
        MotionRuntime.ApplyClasses(target);
    }

    /// <summary>
    /// Runs a theme change (RequestedThemeVariant) with motion off, so the buttons and chips switch their brushes at once instead of
    /// cross-fading between the two themes (spec: no theme crossfade). Motion comes back after the next background pass, when the new
    /// values are in place; nothing is left to animate.
    /// </summary>
    internal static void WhileThemeChanges(Action change)
    {
        ArgumentNullException.ThrowIfNull(change);
        BeginThemeChange();
        try { change(); }
        finally { EndThemeChange(); }
    }

    private static void BeginThemeChange()
    {
        _themeChanges++;
        Raise();
    }

    private static void EndThemeChange() =>
        Dispatcher.UIThread.Post(() => { _themeChanges--; Raise(); }, DispatcherPriority.Background);

    /// <summary>Follows the policy for the lifetime of <paramref name="top"/> (windows and popup roots).</summary>
    internal static void Attach(TopLevel top)
    {
        ArgumentNullException.ThrowIfNull(top);
        if (Attached.TryGetValue(top, out _)) return;
        Attached.Add(top, top);
        // Weak: a popup root that never raises Closed must not be kept alive by the static event.
        WeakReference<TopLevel> weak = new(top);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (weak.TryGetTarget(out TopLevel? alive)) Apply(alive);
            else { Changed -= handler; _subscribers--; }
        };
        Changed += handler;
        _subscribers++;
        top.Closed += (_, _) => { Changed -= handler; _subscribers--; };
        Apply(top);
    }

    /// <summary>
    /// Once per process, on the UI thread: every window that opens follows the policy, and the OS signal is read and watched.
    /// Not called by unit tests, which never open windows.
    /// </summary>
    internal static void Install()
    {
        if (_installed) return;
        _installed = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Attach(window));
        // Popups (menus, flyouts, drop-downs, tooltips) live in their own native root on desktop and do not inherit the window's
        // class, so each popup root follows the policy as soon as it has its template.
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<PopupRoot>((root, _) => Attach(root));
        Control.LoadedEvent.AddClassHandler<PopupRoot>((root, _) => Attach(root));
        if (Application.Current is { } app)
        {
            // An operating-system theme change (theme Default) cannot be wrapped by the caller; best effort, same suppression.
            app.ActualThemeVariantChanged += (_, _) => { if (_themeChanges == 0) { BeginThemeChange(); EndThemeChange(); } };
        }
        OsMotionSignal.Start(SetOsReduced);
        EffectsEnvironmentSignal.Start(
            shouldReadPowerOrRdp: static () => _setting != Off && _disableEffectsOnBatteryOrRdp,
            changed: ApplyEnvironmentStatus);
    }

    private static void ApplyEnvironmentStatus(EffectsEnvironmentStatus status)
    {
        bool highContrast = status.HighContrast;
        bool constrained = status.BatteryOrRdpConstrained;
        if (highContrast == _highContrast && constrained == _batteryOrRdpConstrained) return;
        _highContrast = highContrast;
        _batteryOrRdpConstrained = constrained;
        Raise();
    }

    private static void Raise()
    {
        if (Dispatcher.UIThread.CheckAccess()) Changed?.Invoke(null, EventArgs.Empty);
        else Dispatcher.UIThread.Post(() => Changed?.Invoke(null, EventArgs.Empty));
    }
}
