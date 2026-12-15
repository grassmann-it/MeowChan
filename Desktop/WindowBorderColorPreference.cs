using Avalonia.Media;

namespace MeowChan.Desktop;

internal static class WindowBorderColorPreference
{
    internal const string Standard = "Standard", Accent = "Accent", None = "None";
    internal const uint DwmDefault = 0xFFFFFFFF, DwmNone = 0xFFFFFFFE;

    internal static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "accent" => Accent,
        "none" => None,
        _ => Standard,
    };

    internal static bool IsSupported(bool windows, int build) => windows && build >= 22000;

    internal static uint Resolve(string preference, bool active, Color accent, bool fullscreen, bool highContrast,
        bool suppressOnBatteryOrRemote, bool onBatteryOrSaver, bool remote)
    {
        if (fullscreen || highContrast || (suppressOnBatteryOrRemote && (onBatteryOrSaver || remote))) return DwmDefault;
        return preference switch
        {
            None => DwmNone,
            // Inactive windows use the native inactive border, not a hard-coded grey.
            Accent when active => accent.R | ((uint)accent.G << 8) | ((uint)accent.B << 16), // COLORREF: 0x00BBGGRR
            _ => DwmDefault,
        };
    }
}
