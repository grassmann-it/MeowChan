namespace MeowChan.Desktop.Localization;

/// <summary>Texts for FX-05 viewer blurred backdrop, global effects battery/RDP guard, and backdrop cache bound.</summary>
internal static class ViewerBackdropCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.effects", "Effects", "Effekte"),
        ("settings.viewerBackdrop", "Viewer background", "Betrachter-Hintergrund"),
        ("settings.viewerBackdrop.hint",
            "Choose whether the gallery viewer keeps a solid letterbox or fills it with a blurred, darkened copy of the current medium. Viewer and video always remain opaque.",
            "Wählt, ob der Betrachter einen einfarbigen Letterbox-Hintergrund nutzt oder ihn mit einer stark weichgezeichneten, abgedunkelten Fassung des aktuellen Mediums füllt. Betrachter und Video bleiben immer opak."),
        ("settings.viewerBackdrop.solid", "Solid", "Einfarbig"),
        ("settings.viewerBackdrop.blurredMedia", "Blurred media", "Unscharfes Medium"),
        ("settings.viewerBackdropIntensity", "Blur intensity", "Intensität (Unschärfe)"),
        ("settings.viewerBackdropIntensity.hint",
            "Strength of the blurred viewer backdrop in the letterbox area (default {0} %, {1}–{2} %; 0 % hides the effect).",
            "Stärke des unscharfen Betrachter-Hintergrunds im Letterbox-Bereich (Standard {0} %, {1}–{2} %; 0 % blendet den Effekt aus)."),
        ("settings.effects.disableOnBatteryOrRdp", "Disable effects on battery or remote desktop", "Effekte im Akkubetrieb/RDP aus"),
        ("settings.effects.disableOnBatteryOrRdp.hint",
            "Turns off visual effects automatically on battery power, in power-saving mode, or during remote desktop (RDP) sessions.",
            "Schaltet optische Effekte im Akkubetrieb, im Energiesparmodus oder bei Remotedesktop-Sitzungen (RDP) automatisch ab."),
        ("budgets.viewerBackdropCacheEntries", "Blurred viewer backdrop cache", "Cache für unscharfen Betrachter-Hintergrund"),
        ("budgets.viewerBackdropCacheEntriesHint",
            "Maximum blurred preview backdrops kept in memory for quick switching (default {0}, {1}–{2}; 0 disables caching).",
            "Maximale Anzahl unscharfer Betrachter-Hintergründe im Arbeitsspeicher für schnelle Bildwechsel (Standard {0}, {1}–{2}; 0 deaktiviert den Cache)."),
    ];
}
