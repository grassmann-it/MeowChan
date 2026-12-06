using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using static Avalonia.Controls.WindowTransparencyLevel;

namespace MeowChan.Desktop;

internal enum WindowMaterialMode { Off, Automatic, Mica, MicaAlt, Acrylic, Blur, Transparent }
internal enum WindowMaterialPlatform { Windows, Mac, Linux, Other }

[Flags]
internal enum WindowMaterialZones
{
    None = 0,
    TitleBar = 1 << 0,
    Navigation = 1 << 1,
    Docks = 1 << 2,
    Popups = 1 << 3,
    SettingsAndAbout = 1 << 4,
}

internal readonly record struct WindowMaterialPreferences(WindowMaterialMode Mode, int Opacity, bool Grain, bool DisableOnBatteryOrRdp,
    WindowMaterialZones Zones = WindowMaterialPreferences.DefaultZones)
{
    internal const int OpacityMinimum = 50, OpacityDefault = 80, OpacityMaximum = 100;
    internal const bool GrainDefault = true, DisableOnBatteryOrRdpDefault = true;
    internal const WindowMaterialZones DefaultZones = WindowMaterialZones.TitleBar | WindowMaterialZones.Navigation | WindowMaterialZones.Popups;
    internal const WindowMaterialZones AllZones = DefaultZones | WindowMaterialZones.Docks | WindowMaterialZones.SettingsAndAbout;

    internal bool WantsBackdrop => Mode != WindowMaterialMode.Off && Opacity < OpacityMaximum && (Zones & AllZones) != WindowMaterialZones.None;
    internal bool Includes(WindowMaterialZones zone) => (Zones & zone) != WindowMaterialZones.None;

    internal static WindowMaterialZones ParseZones(string? value)
    {
        if (string.Equals(value?.Trim(), nameof(WindowMaterialZones.None), StringComparison.OrdinalIgnoreCase))
            return WindowMaterialZones.None;

        WindowMaterialZones zones = WindowMaterialZones.None;
        foreach (string name in (value ?? "").Split(',', StringSplitOptions.TrimEntries))
        {
            zones |= name.ToUpperInvariant() switch
            {
                "TITLEBAR" => WindowMaterialZones.TitleBar,
                "NAVIGATION" => WindowMaterialZones.Navigation,
                "DOCKS" => WindowMaterialZones.Docks,
                "POPUPS" => WindowMaterialZones.Popups,
                "SETTINGSANDABOUT" => WindowMaterialZones.SettingsAndAbout,
                _ => WindowMaterialZones.None,
            };
        }
        return zones == WindowMaterialZones.None ? DefaultZones : zones;
    }

    internal static WindowMaterialMode Parse(string? value)
    {
        // Persist only named choices, not numeric enum values or flag lists.
        string? name = value?.Trim();
        foreach (WindowMaterialMode mode in WindowMaterialPolicy.Modes)
            if (string.Equals(name, mode.ToString(), StringComparison.OrdinalIgnoreCase)) return mode;
        return WindowMaterialMode.Off;
    }

    internal static WindowMaterialPreferences FromConfig(Config config) =>
        new(Parse(config.WindowMaterial), config.WindowMaterialOpacity, config.WindowMaterialGrain, config.DisableEffectsOnBatteryOrRdp,
            config.WindowMaterialZoneMask);

    internal void ApplyTo(Config config)
    {
        config.WindowMaterial = Mode.ToString();
        config.WindowMaterialOpacity = Opacity;
        config.WindowMaterialGrain = Grain;
        config.DisableEffectsOnBatteryOrRdp = DisableOnBatteryOrRdp;
        config.WindowMaterialZones = (Zones & AllZones).ToString();
    }
}

internal enum WindowMaterialUnavailable { None, Windows11Build22621, Windows11, WindowsComposition, MacVibrancyOnly, NeedsKWin, NeedsCompositor, Platform }
internal enum WindowMaterialPause { None, Fullscreen, HighContrast, ReducedTransparency, PowerSaver, Battery, RemoteSession, Video }

internal readonly record struct WindowMaterialEnvironment(bool HighContrast, bool PowerSaver, bool Battery, bool RemoteSession,
    bool ReducedTransparency = false)
{
    internal WindowMaterialPause Pause(WindowMaterialPreferences settings, bool fullscreen) => fullscreen ? WindowMaterialPause.Fullscreen
        : HighContrast ? WindowMaterialPause.HighContrast
        : ReducedTransparency ? WindowMaterialPause.ReducedTransparency
        : PowerSaver ? WindowMaterialPause.PowerSaver
        : settings.DisableOnBatteryOrRdp && Battery ? WindowMaterialPause.Battery
        : settings.DisableOnBatteryOrRdp && RemoteSession ? WindowMaterialPause.RemoteSession : WindowMaterialPause.None;
}

/// <summary>Why the effective tint is more opaque than the slider: the theme's <c>surface.tintHint</c> floor, or the worst-case legibility gate.</summary>
internal enum WindowMaterialTintReason { None, ThemeHint, Legibility }

/// <summary>The tint actually painted (whole percent, 0 = not applicable) and why it differs from the user's slider.</summary>
internal readonly record struct WindowMaterialTint(int Percent, WindowMaterialTintReason Reason, int HintPercent = 0);

internal readonly record struct WindowMaterialCapabilities(WindowMaterialPlatform Platform, bool Windows11 = false,
    bool WindowsAcrylic = false, bool KWinBlur = false, bool X11Composited = false, bool WindowsMicaAlt = false)
{
    internal WindowMaterialUnavailable Unavailable(WindowMaterialMode mode) => mode switch
    {
        WindowMaterialMode.Off or WindowMaterialMode.Automatic => WindowMaterialUnavailable.None,
        WindowMaterialMode.MicaAlt => Platform == WindowMaterialPlatform.Windows && WindowsMicaAlt
            ? WindowMaterialUnavailable.None : WindowMaterialUnavailable.Windows11Build22621,
        _ => Platform switch
        {
            WindowMaterialPlatform.Windows => mode switch
            {
                WindowMaterialMode.Mica when !Windows11 => WindowMaterialUnavailable.Windows11,
                WindowMaterialMode.Acrylic when !WindowsAcrylic => WindowMaterialUnavailable.WindowsComposition,
                _ => WindowMaterialUnavailable.None,
            },
            WindowMaterialPlatform.Mac => mode == WindowMaterialMode.Blur
                ? WindowMaterialUnavailable.None : WindowMaterialUnavailable.MacVibrancyOnly,
            WindowMaterialPlatform.Linux => mode switch
            {
                WindowMaterialMode.Blur => KWinBlur ? WindowMaterialUnavailable.None : WindowMaterialUnavailable.NeedsKWin,
                WindowMaterialMode.Transparent => X11Composited ? WindowMaterialUnavailable.None : WindowMaterialUnavailable.NeedsCompositor,
                _ => WindowMaterialUnavailable.WindowsComposition,
            },
            _ => WindowMaterialUnavailable.Platform,
        },
    };
}

internal static class WindowMaterialPolicy
{
    internal static readonly IReadOnlyList<WindowMaterialMode> Modes = Array.AsReadOnly(Enum.GetValues<WindowMaterialMode>());

    internal static readonly IReadOnlyList<WindowTransparencyLevel> Opaque = Array.AsReadOnly(new[] { None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> Plain = Array.AsReadOnly(new[] { Transparent, None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> Blurred = Array.AsReadOnly(new[] { Blur, None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> AutomaticChain = Array.AsReadOnly(new[] { Mica, AcrylicBlur, Blur });
    private static readonly IReadOnlyList<WindowTransparencyLevel> AcrylicChain = Array.AsReadOnly(new[] { AcrylicBlur, Blur, None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> MicaChain = Array.AsReadOnly(new[] { Mica, AcrylicBlur, Blur, None });

    internal static WindowMaterialPlatform Platform { get; } = OperatingSystem.IsWindows() ? WindowMaterialPlatform.Windows
        : OperatingSystem.IsMacOS() ? WindowMaterialPlatform.Mac : OperatingSystem.IsLinux() ? WindowMaterialPlatform.Linux : WindowMaterialPlatform.Other;

    internal static IReadOnlyList<WindowTransparencyLevel> Hints(WindowMaterialMode mode, WindowMaterialCapabilities capabilities) =>
        capabilities.Unavailable(mode) != WindowMaterialUnavailable.None ? Opaque : mode switch
        {
            WindowMaterialMode.Automatic => AutomaticChain,
            WindowMaterialMode.Mica => MicaChain,
            WindowMaterialMode.Acrylic => AcrylicChain,
            // Both choices select the same Vibrancy effect on macOS. Reapplying equivalent
            // hints to Avalonia.Native 12.2 can reset an already active AcrylicBlur to None.
            WindowMaterialMode.Blur => capabilities.Platform == WindowMaterialPlatform.Mac ? AutomaticChain : Blurred,
            WindowMaterialMode.Transparent or WindowMaterialMode.MicaAlt => Plain,
            _ => Opaque,
        };

    internal static WindowTransparencyLevel PreferredLevel(WindowMaterialMode mode, WindowMaterialPlatform platform,
        IReadOnlyList<WindowTransparencyLevel> hints) =>
        mode == WindowMaterialMode.Blur && platform == WindowMaterialPlatform.Mac ? AcrylicBlur : hints[0];

    // X11 can report Transparent even when None was requested. Never paint a
    // translucent surface unless the actual level is in the requested chain.
    internal static WindowTransparencyLevel EffectiveLevel(IReadOnlyList<WindowTransparencyLevel> hints, WindowTransparencyLevel actual)
    {
        foreach (WindowTransparencyLevel hint in hints)
            if (hint == actual) return actual;
        return None;
    }

    internal const double GrainOpacity = 0.02;

    // A theme's surface.tintHint (0.72..1.00) can only make the tint MORE opaque than the user's slider, never less, so a shared theme
    // cannot force clear glass. 1.00 (the default, also forced by reduced transparency/high contrast) states no preference.
    internal static int HintPercent(double tintHint) =>
        !double.IsFinite(tintHint) || tintHint >= Theming.DesignTokenBounds.SurfaceTintHintMax ? 0
            : (int)Math.Ceiling(Math.Max(tintHint, Theming.DesignTokenBounds.SurfaceTintHintMin) * 100 - 1e-9);

    internal static WindowMaterialPreferences WithThemeHint(WindowMaterialPreferences settings, double tintHint) =>
        settings with { Opacity = Math.Max(settings.Opacity, HintPercent(tintHint)) };

    internal static WindowMaterialTint DescribeTint(WindowMaterialPreferences user, double tintHint, byte alpha)
    {
        int percent = (int)Math.Round(alpha * 100 / 255d);
        int hint = HintPercent(tintHint);
        int slider = Math.Clamp(user.Opacity, WindowMaterialPreferences.OpacityMinimum, WindowMaterialPreferences.OpacityMaximum);
        int hinted = Math.Max(slider, hint);
        // The gate acts above the hinted floor; otherwise a floor above the slider is the reason.
        var reason = percent > hinted ? WindowMaterialTintReason.Legibility
            : hinted > slider ? WindowMaterialTintReason.ThemeHint : WindowMaterialTintReason.None;
        return new(percent, reason, hint);
    }

    // Monotone luminance bounds over every sRGB backdrop, including the lightest
    // and darkest grain pixels. Increase effective tint (never reduce it) when
    // necessary instead of changing theme text colours or exposing illegible text.
    internal static byte ContrastSafeAlpha(Color background, WindowMaterialPreferences settings, params Color[] foregrounds)
    {
        int lo = (int)Math.Round(Math.Clamp(settings.Opacity,
            WindowMaterialPreferences.OpacityMinimum, WindowMaterialPreferences.OpacityMaximum) * 255 / 100d);
        int hi = 255;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (HasTextContrast(background, (byte)mid, settings.Grain, foregrounds)) hi = mid;
            else lo = mid + 1;
        }
        return (byte)lo;
    }

    private static bool HasTextContrast(Color background, byte alpha, bool grain, ReadOnlySpan<Color> foregrounds)
    {
        double opacity = alpha / 255d;
        double noise = grain ? GrainOpacity : 0;
        double Bound(byte channel, int under) => (channel * opacity + under * (1 - opacity)) * (1 - noise) + under * noise;
        // A channel can round once during each of the two compositor blends.
        double Dark(byte channel) => Math.Max(0, Math.Floor(Bound(channel, 0)) - 1);
        double Light(byte channel) => Math.Min(255, Math.Ceiling(Bound(channel, 255)) + 1);
        double min = Luminance(Dark(background.R), Dark(background.G), Dark(background.B));
        double max = Luminance(Light(background.R), Light(background.G), Light(background.B));
        foreach (Color foreground in foregrounds)
        {
            double ink = Luminance(foreground.R, foreground.G, foreground.B);
            if ((min + 0.05) / (ink + 0.05) < 4.5 && (ink + 0.05) / (max + 0.05) < 4.5) return false;
        }
        return true;
    }

    private static double Luminance(double r, double g, double b)
    {
        static double Linear(double value) => value <= 255 * 0.04045 ? value / (255 * 12.92) : Math.Pow((value / 255 + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }
}
