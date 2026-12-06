using Avalonia.Controls;
using static Avalonia.Controls.WindowTransparencyLevel;

namespace MeowChan.Desktop.Localization;

internal static class WindowMaterialTexts
{
    internal const string Prefix = "settings.windowMaterial.";

    internal static string Choice(WindowMaterialMode mode) => Texts.T(Prefix + (mode == WindowMaterialMode.MicaAlt ? "micaAlt" : mode.ToString().ToLowerInvariant()));

    internal static string PlatformHint => Texts.T(Prefix + (WindowMaterialPolicy.Platform switch
    {
        WindowMaterialPlatform.Windows => "windows",
        WindowMaterialPlatform.Mac => "mac",
        WindowMaterialPlatform.Linux => "linux",
        _ => "other",
    }));

    internal static string Status(WindowMaterialMode mode, WindowTransparencyLevel actual, bool hasVideo)
    {
        string level = actual == Mica ? Texts.T(Prefix + "micaActual")
            : actual == AcrylicBlur ? (WindowMaterialPolicy.Platform == WindowMaterialPlatform.Mac
                ? Texts.T(Prefix + "macActual") : Choice(WindowMaterialMode.Acrylic))
            : actual == Blur ? Choice(WindowMaterialMode.Blur)
            : actual == Transparent ? Choice(WindowMaterialMode.Transparent)
            : Texts.T(Prefix + "opaque");
        string suffix = mode == WindowMaterialMode.Off ? "offActual" : hasVideo ? "video"
            : WindowMaterialPolicy.IsFallback(mode, WindowMaterialPolicy.Platform, actual) ? "fallback" : "actual";
        return Texts.T(Prefix + suffix, level);
    }
}
