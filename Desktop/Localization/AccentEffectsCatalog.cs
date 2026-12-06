namespace MeowChan.Desktop.Localization;

// FX-06 (“Accent color: From medium”) and design-effects safeguard settings in Settings › Interface.
internal static class AccentEffectsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("settings.effects.heading", "Design effects", "Design-Effekte"),
        ("settings.effects.accentMode.label", "Accent color", "Akzentfarbe"),
        ("settings.effects.accentMode.hint",
            "Choose whether the accent stays with the active theme (System), adapts to the image or video thumbnail shown in the gallery (From medium), or stays pinned to your saved theme colors (Custom). Never runs during gallery scrolling, in High Contrast, or in Sepia.",
            "Wähle, ob der Akzent beim aktiven Theme bleibt (System), sich an das im Betrachter gezeigte Bild oder Video-Vorschaubild anpasst (Aus Medium) oder fest auf deinen gespeicherten Theme-Farben bleibt (Eigene). Läuft nie beim Scrollen der Galerie, bei hohem Kontrast oder in Sepia."),
        ("settings.effects.accentMode.system", "System", "System"),
        ("settings.effects.accentMode.media", "From medium", "Aus Medium"),
        ("settings.effects.accentMode.custom", "Custom", "Eigene"),
        ("settings.effects.disableBatteryRdp.label", "Disable effects on battery or remote desktop", "Effekte im Akkubetrieb/RDP aus"),
        ("settings.effects.disableBatteryRdp.hint",
            "Turns dynamic effects off while running on battery, in power-saver mode, or in a remote desktop session (RDP, VNC, X2Go, or remote X11). High Contrast always turns them off.",
            "Schaltet dynamische Effekte im Akkubetrieb, im Energiesparmodus und in Remotedesktop-Sitzungen (RDP, VNC, X2Go oder entferntes X11) ab. Hoher Kontrast schaltet sie immer aus."),
        ("settings.effects.accentTransitionMs.label", "Media accent transition duration (ms)", "Akzent-Übergangsdauer (ms)"),
        ("settings.effects.accentTransitionMs.hint",
            "How long the accent takes to blend when switching media in the gallery; 0 applies immediately. Ignored when reduced motion is active. Default: {0} ms (allowed: {1} to {2}).",
            "Wie lange der Akzent beim Medienwechsel im Betrachter überblendet; 0 übernimmt sofort. Bei reduzierter Bewegung wird sofort umgeschaltet. Standard: {0} ms (erlaubt: {1} bis {2})."),
        ("settings.effects.accentCacheEntries.label", "Media accent color cache", "Akzent-Farbzwischenspeicher"),
        ("settings.effects.accentCacheEntries.hint",
            "How many extracted media accent colors are kept in memory so revisiting an image or video applies immediately without re-sampling. Default: {0} (allowed: {1} to {2}).",
            "Wie viele ermittelte Medien-Akzentfarben im Speicher bleiben, damit ein erneutes Ansehen ohne Neuberechnung wirkt. Standard: {0} (erlaubt: {1} bis {2})."),
    };
}
