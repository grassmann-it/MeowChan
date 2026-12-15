namespace MeowChan.Desktop.Localization;

/// <summary>
/// FX-10: Localized Linux compositor names, blur guidance (including the GNOME "no blur" warning)
/// and compositor configuration recipes referencing <c>WM_CLASS</c> (<c>MeowChan</c>).
/// Registered in <see cref="BuiltInCatalog"/> and all bundled language packs.
/// </summary>
internal static class LinuxEffectsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("effects.linux.compositor.kwin", "KDE / KWin", "KDE / KWin"),
        ("effects.linux.compositor.hyprland", "Hyprland", "Hyprland"),
        ("effects.linux.compositor.sway", "Sway / SwayFX", "Sway / SwayFX"),
        ("effects.linux.compositor.niri", "niri", "niri"),
        ("effects.linux.compositor.wayfire", "Wayfire", "Wayfire"),
        ("effects.linux.compositor.picom", "picom (X11)", "picom (X11)"),
        ("effects.linux.compositor.gnome", "GNOME (Mutter)", "GNOME (Mutter)"),
        ("effects.linux.compositor.unknown", "Unknown compositor", "Unbekannter Compositor"),
        ("effects.linux.guidance.kwin", "KWin detected: Blur uses KWin’s native blur-behind support. The media viewer and video remain opaque.", "KWin erkannt: „Blur“ nutzt die native Hintergrundunschärfe von KWin. Medienbetrachter und Video bleiben opak."),
        ("effects.linux.guidance.rule", "{0} detected: choose Transparent and add a compositor rule for WM_CLASS “{1}” (see Help). The media viewer and video remain opaque.", "{0} erkannt: Wähle „Transparent“ und ergänze eine Compositor-Regel für WM_CLASS „{1}“ (siehe Hilfe). Medienbetrachter und Video bleiben opak."),
        ("effects.linux.guidance.gnome", "GNOME detected (no blur): Mutter provides no background blur on X11/XWayland. Transparent shows unblurred desktop content and can reduce readability.", "GNOME erkannt (kein Blur): Mutter bietet unter X11/XWayland keine Hintergrundunschärfe. „Transparent“ zeigt den Desktop unweichgezeichnet durch und kann die Lesbarkeit beeinträchtigen."),
        ("effects.linux.guidance.unknown", "No supported blur compositor detected. Window material falls back to an opaque theme surface; Transparent is never enabled automatically.", "Kein unterstützter Blur-Compositor erkannt. Das Fenstermaterial fällt auf eine opake Theme-Fläche zurück; „Transparent“ wird nie automatisch aktiviert."),
        ("effects.linux.recipe.kwin", "KWin: choose Blur in MeowChan; KWin blurs behind the shell automatically via _KDE_NET_WM_BLUR_BEHIND_REGION.", "KWin: Wähle in MeowChan „Blur“; KWin zeichnet den Bereich hinter der Oberfläche automatisch über _KDE_NET_WM_BLUR_BEHIND_REGION weich."),
        ("effects.linux.recipe.hyprland", "Hyprland: choose Transparent and match WM_CLASS “{0}” (for example: windowrule = opacity 0.90 0.85, match:class ^({0})$ or windowrulev2 = opacity 0.90 0.85, class:^({0})$).", "Hyprland: Wähle „Transparent“ und passe die Regel auf WM_CLASS „{0}“ an (z. B. windowrule = opacity 0.90 0.85, match:class ^({0})$ bzw. windowrulev2 = opacity 0.90 0.85, class:^({0})$)."),
        ("effects.linux.recipe.sway", "SwayFX: choose Transparent and enable blur in your Sway config with for_window [class=\"^{0}$\"] opacity 0.92 (plain Sway without SwayFX has no blur).", "SwayFX: Wähle „Transparent“ und aktiviere Blur in der Sway-Konfiguration mit for_window [class=\"^{0}$\"] opacity 0.92 (normales Sway ohne SwayFX hat keinen Blur)."),
        ("effects.linux.recipe.niri", "niri (≥ 26.04): choose Transparent and add a window-rule matching app-id=\"^{0}$\" with background-effect blur enabled (see Help).", "niri (≥ 26.04): Wähle „Transparent“ und ergänze eine window-rule für app-id=\"^{0}$\" mit aktiviertem background-effect Blur (siehe Hilfe)."),
        ("effects.linux.recipe.wayfire", "Wayfire: choose Transparent and enable the blur plugin in wayfire.ini; translucent windows with WM_CLASS “{0}” are blurred automatically.", "Wayfire: Wähle „Transparent“ und aktiviere das blur-Plugin in wayfire.ini; durchscheinende Fenster mit WM_CLASS „{0}“ werden automatisch weichgezeichnet."),
        ("effects.linux.recipe.picom", "picom (X11): choose Transparent and enable blur-method = \"dual_kawase\" (matching class_g = '{0}' if needed).", "picom (X11): Wähle „Transparent“ und aktiviere blur-method = \"dual_kawase\" (bei Bedarf mit class_g = '{0}')."),
        ("effects.linux.recipe.gnome", "GNOME: no blur on X11/XWayland. Keep window material Off unless you use a Wayland blur extension such as Blur my Shell.", "GNOME: Kein Blur unter X11/XWayland. Belasse das Fenstermaterial auf „Aus“, außer du nutzt eine Wayland-Erweiterung wie Blur my Shell."),
        ("effects.linux.recipe.unknown", "Check the user guide for KWin, Hyprland, SwayFX, niri, Wayfire and picom recipes using WM_CLASS “{0}”.", "Sieh in der Anleitung die Rezepte für KWin, Hyprland, SwayFX, niri, Wayfire und picom mit WM_CLASS „{0}“ nach.")
    };
}
