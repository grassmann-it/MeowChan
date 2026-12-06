using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using static Avalonia.Controls.WindowTransparencyLevel;

namespace MeowChan.Desktop;

internal enum WindowMaterialMode { Off, Automatic, Mica, MicaAlt, Acrylic, Blur, Transparent }
internal enum WindowMaterialPlatform { Windows, Mac, Linux, Other }

internal readonly record struct WindowMaterialPreferences(WindowMaterialMode Mode, int Opacity, bool Grain, bool DisableOnBatteryOrRdp)
{
    internal const int OpacityMinimum = 50, OpacityDefault = 80, OpacityMaximum = 100;
    internal const bool GrainDefault = true, DisableOnBatteryOrRdpDefault = true;

    internal bool WantsBackdrop => Mode != WindowMaterialMode.Off && Opacity < OpacityMaximum;

    internal static WindowMaterialMode Parse(string? value)
    {
        // Persist only named choices, not numeric enum values or flag lists.
        string? name = value?.Trim();
        foreach (WindowMaterialMode mode in WindowMaterialPolicy.Modes)
            if (string.Equals(name, mode.ToString(), StringComparison.OrdinalIgnoreCase)) return mode;
        return WindowMaterialMode.Off;
    }

    internal static WindowMaterialPreferences FromConfig(Config config) =>
        new(Parse(config.WindowMaterial), config.WindowMaterialOpacity, config.WindowMaterialGrain, config.DisableEffectsOnBatteryOrRdp);

    internal void ApplyTo(Config config)
    {
        config.WindowMaterial = Mode.ToString();
        config.WindowMaterialOpacity = Opacity;
        config.WindowMaterialGrain = Grain;
        config.DisableEffectsOnBatteryOrRdp = DisableOnBatteryOrRdp;
    }
}

internal enum WindowMaterialUnavailable { None, LaterRelease, Windows11, WindowsComposition, MacVibrancyOnly, NeedsKWin, NeedsCompositor, Platform }
internal enum WindowMaterialPause { None, Fullscreen, HighContrast, ReduceTransparency, PowerSaver, Battery, RemoteSession }

internal readonly record struct WindowMaterialEnvironment(bool HighContrast, bool PowerSaver, bool Battery, bool RemoteSession, bool ReduceTransparency = false)
{
    internal WindowMaterialPause Pause(WindowMaterialPreferences settings, bool fullscreen) => fullscreen ? WindowMaterialPause.Fullscreen
        : HighContrast ? WindowMaterialPause.HighContrast
        : ReduceTransparency ? WindowMaterialPause.ReduceTransparency
        : PowerSaver ? WindowMaterialPause.PowerSaver
        : settings.DisableOnBatteryOrRdp && Battery ? WindowMaterialPause.Battery
        : settings.DisableOnBatteryOrRdp && RemoteSession ? WindowMaterialPause.RemoteSession : WindowMaterialPause.None;
}

internal readonly record struct WindowMaterialCapabilities(WindowMaterialPlatform Platform, bool Windows11 = false,
    bool WindowsAcrylic = false, bool KWinBlur = false, bool X11Composited = false)
{
    internal WindowMaterialUnavailable Unavailable(WindowMaterialMode mode) => mode switch
    {
        WindowMaterialMode.Off => WindowMaterialUnavailable.None,
        WindowMaterialMode.MicaAlt => WindowMaterialUnavailable.LaterRelease,
        _ => Platform switch
        {
            WindowMaterialPlatform.Windows => mode switch
            {
                WindowMaterialMode.Mica when !Windows11 => WindowMaterialUnavailable.Windows11,
                WindowMaterialMode.Acrylic when !WindowsAcrylic => WindowMaterialUnavailable.WindowsComposition,
                _ => WindowMaterialUnavailable.None,
            },
            WindowMaterialPlatform.Mac => mode is WindowMaterialMode.Automatic or WindowMaterialMode.Blur
                ? WindowMaterialUnavailable.None : WindowMaterialUnavailable.MacVibrancyOnly,
            WindowMaterialPlatform.Linux => mode switch
            {
                WindowMaterialMode.Automatic or WindowMaterialMode.Blur => KWinBlur ? WindowMaterialUnavailable.None : WindowMaterialUnavailable.NeedsKWin,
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
    // Avalonia.Native 12.2 maps AcrylicBlur, not Blur, to the single NSVisualEffectView mode.
    private static readonly IReadOnlyList<WindowTransparencyLevel> Vibrancy = Array.AsReadOnly(new[] { AcrylicBlur, None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> AcrylicChain = Array.AsReadOnly(new[] { AcrylicBlur, Blur, None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> MicaChain = Array.AsReadOnly(new[] { Mica, AcrylicBlur, Blur, None });

    internal static WindowMaterialPlatform Platform { get; } = OperatingSystem.IsWindows() ? WindowMaterialPlatform.Windows
        : OperatingSystem.IsMacOS() ? WindowMaterialPlatform.Mac : OperatingSystem.IsLinux() ? WindowMaterialPlatform.Linux : WindowMaterialPlatform.Other;

    internal static IReadOnlyList<WindowTransparencyLevel> Hints(WindowMaterialMode mode, WindowMaterialCapabilities capabilities) =>
        capabilities.Unavailable(mode) != WindowMaterialUnavailable.None ? Opaque : mode switch
        {
            WindowMaterialMode.Automatic => capabilities.Platform switch
            {
                WindowMaterialPlatform.Windows when capabilities.Windows11 => MicaChain,
                WindowMaterialPlatform.Windows when capabilities.WindowsAcrylic => AcrylicChain,
                WindowMaterialPlatform.Mac => Vibrancy,
                _ => Blurred,
            },
            WindowMaterialMode.Mica => MicaChain,
            WindowMaterialMode.Acrylic => AcrylicChain,
            WindowMaterialMode.Blur => capabilities.Platform == WindowMaterialPlatform.Mac ? Vibrancy : Blurred,
            WindowMaterialMode.Transparent => Plain,
            _ => Opaque,
        };

    // X11 can report Transparent even when None was requested. Never paint a
    // translucent surface unless the actual level is in the requested chain.
    internal static WindowTransparencyLevel EffectiveLevel(IReadOnlyList<WindowTransparencyLevel> hints, WindowTransparencyLevel actual)
    {
        foreach (WindowTransparencyLevel hint in hints)
            if (hint == actual) return actual;
        return None;
    }

    internal const double GrainOpacity = 0.02;

    // Monotone luminance bounds over every sRGB backdrop, including the lightest
    // and darkest grain pixels. Increase effective tint (never reduce it) when
    // necessary instead of changing theme text colours or exposing illegible text.
    internal static byte ContrastSafeAlpha(Color background, WindowMaterialPreferences settings, params Color[] foregrounds)
    {
        int lo = (int)Math.Round(Math.Clamp(settings.Opacity, WindowMaterialPreferences.OpacityMinimum, WindowMaterialPreferences.OpacityMaximum) * 255 / 100d);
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
