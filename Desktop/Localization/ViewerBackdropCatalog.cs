namespace MeowChan.Desktop.Localization;

/// <summary>Texts for FX-05 blurred backdrop, FX-07 ambient glow, global effects battery/RDP guard, and backdrop cache bound.</summary>
internal static class ViewerBackdropCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.effects", "Effects", "Effekte"),
        ("settings.viewerBackdrop", "Viewer background", "Betrachter-Hintergrund"),
        ("settings.viewerBackdrop.hint",
            "Choose whether the gallery viewer keeps a solid letterbox, fills it with a blurred copy, or radiates an ambient color glow past the medium's edges. Viewer and video always remain opaque.",
            "Wählt, ob der Betrachter einen einfarbigen Letterbox-Hintergrund nutzt, ihn mit einer weichgezeichneten Fassung füllt oder einen Ambient-Farbschein über den Rand strahlen lässt. Betrachter und Video bleiben immer opak."),
        ("settings.viewerBackdrop.solid", "Solid", "Einfarbig"),
        ("settings.viewerBackdrop.blurredMedia", "Blurred media", "Unscharfes Medium"),
        ("settings.viewerBackdrop.ambient", "Ambient glow", "Ambient-Glühen"),
        ("settings.viewerBackdropIntensity", "Intensity (blur / ambient)", "Intensität (Unschärfe/Ambient)"),
        ("settings.viewerBackdropIntensity.hint",
            "Strength of the blurred backdrop or ambient glow in the letterbox area (default {0} %, {1}–{2} %; 0 % hides the effect; ambient glow is damped in light themes).",
            "Stärke von unscharfem Betrachter-Hintergrund oder Ambient-Glühen im Letterbox-Bereich (Standard {0} %, {1}–{2} %; 0 % blendet den Effekt aus; im hellen Theme wird Ambient-Glühen gedämpft)."),
        ("settings.effects.disableOnBatteryOrRdp", "Disable effects on battery or remote desktop", "Effekte im Akkubetrieb/RDP aus"),
        ("settings.effects.disableOnBatteryOrRdp.hint",
            "Turns off visual effects automatically on battery power, in power-saving mode, or during remote desktop (RDP) sessions.",
            "Schaltet optische Effekte im Akkubetrieb, im Energiesparmodus oder bei Remotedesktop-Sitzungen (RDP) automatisch ab."),
        ("budgets.viewerBackdropCacheEntries", "Viewer backdrop cache", "Cache für Betrachter-Hintergründe"),
        ("budgets.viewerBackdropCacheEntriesHint",
            "Maximum blurred or ambient viewer backdrops kept in memory for quick switching (default {0}, {1}–{2}; 0 disables caching).",
            "Maximale Anzahl unscharfer oder Ambient-Betrachter-Hintergründe im Arbeitsspeicher für schnelle Bildwechsel (Standard {0}, {1}–{2}; 0 deaktiviert den Cache)."),
    ];
}
