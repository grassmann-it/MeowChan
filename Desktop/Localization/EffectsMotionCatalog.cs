namespace MeowChan.Desktop.Localization;

/// <summary>FX-09: Motion mode (Auto/Full/Reduced/Off) and battery/RDP suppression settings under Interface → Effects.</summary>
internal static class EffectsMotionCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.effects.title", "Effects", "Effekte"),
        ("settings.effects.motion", "Motion", "Bewegung"),
        ("settings.effects.motion.hint",
            "Controls composition transitions for thumbnails, tile hover, docks and image changes. \"Auto\" follows your operating system. \"Reduced\" keeps short fades without scaling or sliding. Progress bars and spinners always stay.",
            "Steuert Composition-Übergänge für Thumbnails, Kachel-Hover, Docks und Bildwechsel. „Auto“ folgt dem Betriebssystem. „Reduziert“ behält kurze Überblendungen ohne Skalierung oder Gleiten. Fortschrittsbalken und Spinner bleiben immer."),
        ("settings.effects.motion.auto", "Auto", "Auto"),
        ("settings.effects.motion.full", "Full", "Voll"),
        ("settings.effects.motion.reduced", "Reduced", "Reduziert"),
        ("settings.effects.motion.off", "Off", "Aus"),
        ("settings.effects.batteryRdp", "Disable effects on battery or Remote Desktop", "Effekte im Akkubetrieb/RDP aus"),
        ("settings.effects.batteryRdp.hint",
            "Automatically turns off motion and visual effects on battery power, in power-saver mode or in a Remote Desktop session. High contrast always turns effects off.",
            "Schaltet Bewegungs- und Design-Effekte im Akkubetrieb, im Energiesparmodus oder in einer Remotedesktop-Sitzung (RDP) automatisch aus. Bei Hochkontrast sind Effekte immer aus."),
    ];
}
