using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using static Avalonia.Controls.WindowTransparencyLevel;

namespace MeowChan.Desktop;

internal enum WindowMaterialMode { Off, Automatic, Mica, MicaAlt, Acrylic, Blur, Transparent }
internal enum WindowMaterialPlatform { Windows, Mac, Linux, Other }

internal readonly record struct WindowMaterialPreferences(WindowMaterialMode Mode, int Opacity, int Tint)
{
    internal const int OpacityMinimum = 80, OpacityDefault = 90, OpacityMaximum = 100;
    internal const int TintMinimum = 0, TintDefault = 8, TintMaximum = 30;

    internal static WindowMaterialMode Parse(string? value)
    {
        // Persist only named choices, not numeric enum values or flag lists.
        string? name = value?.Trim();
        foreach (WindowMaterialMode mode in WindowMaterialPolicy.Modes)
            if (string.Equals(name, mode.ToString(), StringComparison.OrdinalIgnoreCase)) return mode;
        return WindowMaterialMode.Off;
    }

    internal static WindowMaterialPreferences FromConfig(Config config) =>
        new(Parse(config.WindowMaterial), config.WindowMaterialOpacity, config.WindowMaterialTint);

    internal void ApplyTo(Config config)
    {
        config.WindowMaterial = Mode.ToString();
        config.WindowMaterialOpacity = Opacity;
        config.WindowMaterialTint = Tint;
    }
}

internal static class WindowMaterialPolicy
{
    internal static readonly IReadOnlyList<WindowMaterialMode> Modes = Array.AsReadOnly(Enum.GetValues<WindowMaterialMode>());

    private static readonly IReadOnlyList<WindowTransparencyLevel> Opaque = Array.AsReadOnly(new[] { None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> Plain = Array.AsReadOnly(new[] { Transparent, None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> Blurred = Array.AsReadOnly(new[] { Blur, Transparent, None });
    // Avalonia.Native 12.2 maps AcrylicBlur, not Blur, to the single NSVisualEffectView mode.
    private static readonly IReadOnlyList<WindowTransparencyLevel> Vibrancy = Array.AsReadOnly(new[] { AcrylicBlur, Transparent, None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> AcrylicChain = Array.AsReadOnly(new[] { AcrylicBlur, Blur, Transparent, None });
    private static readonly IReadOnlyList<WindowTransparencyLevel> MicaChain = Array.AsReadOnly(new[] { Mica, AcrylicBlur, Blur, Transparent, None });

    internal static WindowMaterialPlatform Platform { get; } = OperatingSystem.IsWindows() ? WindowMaterialPlatform.Windows
        : OperatingSystem.IsMacOS() ? WindowMaterialPlatform.Mac : OperatingSystem.IsLinux() ? WindowMaterialPlatform.Linux : WindowMaterialPlatform.Other;

    internal static IReadOnlyList<WindowTransparencyLevel> Hints(WindowMaterialMode mode, WindowMaterialPlatform platform, bool hasVideo) =>
        hasVideo ? Opaque : mode switch
        {
            // Avalonia 12.2 has no public Mica Alt level. Do not manufacture an unrecognised
            // hint or set native DWM attributes behind Avalonia's back (wrong Actual level).
            WindowMaterialMode.Automatic or WindowMaterialMode.Mica or WindowMaterialMode.MicaAlt => platform switch
            {
                WindowMaterialPlatform.Windows => MicaChain,
                WindowMaterialPlatform.Mac => Vibrancy,
                WindowMaterialPlatform.Linux => Blurred,
                _ => Plain,
            },
            WindowMaterialMode.Acrylic => platform switch
            {
                WindowMaterialPlatform.Windows => AcrylicChain,
                WindowMaterialPlatform.Mac => Vibrancy,
                _ => Blurred,
            },
            WindowMaterialMode.Blur => platform == WindowMaterialPlatform.Mac ? Vibrancy : Blurred,
            WindowMaterialMode.Transparent => Plain,
            _ => Opaque,
        };

    internal static bool IsTranslucent(WindowTransparencyLevel level) =>
        level == Mica || level == AcrylicBlur || level == Blur || level == Transparent;

    internal static bool IsFallback(WindowMaterialMode mode, WindowMaterialPlatform platform, WindowTransparencyLevel actual) => mode switch
    {
        WindowMaterialMode.Off => false,
        WindowMaterialMode.MicaAlt => true,
        WindowMaterialMode.Mica => actual != Mica,
        WindowMaterialMode.Acrylic => platform == WindowMaterialPlatform.Mac || actual != AcrylicBlur,
        WindowMaterialMode.Blur => actual != (platform == WindowMaterialPlatform.Mac ? AcrylicBlur : Blur),
        WindowMaterialMode.Transparent => actual != Transparent,
        _ => actual != Hints(mode, platform, hasVideo: false)[0],
    };

    internal static Color ShellTint(Color background, Color accent, WindowMaterialPreferences settings)
    {
        double mix = Math.Clamp(settings.Tint, WindowMaterialPreferences.TintMinimum, WindowMaterialPreferences.TintMaximum) / 100d;
        int opacity = Math.Clamp(settings.Opacity, WindowMaterialPreferences.OpacityMinimum, WindowMaterialPreferences.OpacityMaximum);
        byte Blend(byte from, byte to) => (byte)Math.Round(from + (to - from) * mix);
        return Color.FromArgb((byte)Math.Round(255 * opacity / 100d), Blend(background.R, accent.R),
            Blend(background.G, accent.G), Blend(background.B, accent.B));
    }
}
