using static Avalonia.Controls.WindowTransparencyLevel;

namespace MeowChan.Desktop.Localization;

internal static class WindowMaterialTexts
{
    internal const string Prefix = "settings.windowMaterial.";

    internal static string Choice(WindowMaterialMode mode) => Texts.T(Prefix + (mode == WindowMaterialMode.MicaAlt ? "micaAlt" : mode.ToString().ToLowerInvariant()));

    internal static string Zone(WindowMaterialZones zone) => Texts.T(Prefix + "zone." + zone);

    internal static string PlatformHint => Texts.T(Prefix + (WindowMaterialPolicy.Platform switch
    {
        WindowMaterialPlatform.Windows => "windows",
        WindowMaterialPlatform.Mac => "mac",
        WindowMaterialPlatform.Linux => "linux",
        _ => "other",
    }));

    internal static string Reason(WindowMaterialUnavailable reason) => Texts.T(Prefix + "unavailable." + reason);

    internal static string Status(WindowMaterialPreferences settings, WindowMaterialState state)
    {
        if (settings.Mode == WindowMaterialMode.Off) return Choice(WindowMaterialMode.Off);
        if (state.Unavailable != WindowMaterialUnavailable.None) return Texts.T(Prefix + "fallback", Texts.T(Prefix + "opaque")) + " · " + Reason(state.Unavailable);
        if (state.Pause != WindowMaterialPause.None) return Texts.T(Prefix + "opaque") + " · " + Texts.T(Prefix + "pause." + state.Pause);
        if (!settings.WantsBackdrop) return Texts.T(Prefix + "opaque");

        string level = state.MicaAlt ? Choice(WindowMaterialMode.MicaAlt)
            : state.Level == Mica ? Texts.T(Prefix + "micaActual")
            : state.Level == AcrylicBlur ? (WindowMaterialPolicy.Platform == WindowMaterialPlatform.Mac
                ? Texts.T(Prefix + "macActual") : Choice(WindowMaterialMode.Acrylic))
            : state.Level == Blur ? Choice(WindowMaterialMode.Blur)
            : state.Level == Transparent ? Choice(WindowMaterialMode.Transparent)
            : Texts.T(Prefix + "opaque");
        return Texts.T(Prefix + (state.Fallback ? "fallback" : "actual"), level);
    }
}
