namespace MeowChan.Desktop.Localization;

// Data only: the labels and hints of the short/long video jump and the volume wheel step settings (next to the seek step).
internal static class VideoStepLimitsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("settings.videoSeekShortSeconds", "Short gallery jump (Alt+Left / Alt+Right)", "Kurzer Galeriesprung (Alt+Links / Alt+Rechts)"),
        ("settings.videoSeekShortSecondsHint", "How many seconds the short jump commands go back and forward in a video of the gallery. The keys can be changed in the shortcuts window. Default {0}, from {1} to {2}.", "Wie viele Sekunden die Befehle für den kurzen Sprung in einem Video der Galerie zurück- und vorspringen. Die Tasten lassen sich im Fenster „Tastenkürzel“ ändern. Standard {0}, von {1} bis {2}."),
        ("settings.videoSeekFarSeconds", "Long video jump", "Langer Videosprung"),
        ("settings.videoSeekFarSecondsHint", "How many seconds the long jump commands go back and forward in a video of the gallery. The keys can be changed in the shortcuts window. Default {0}, from {1} to {2}.", "Wie viele Sekunden die Befehle für den langen Sprung in einem Video der Galerie zurück- und vorspringen. Die Tasten lassen sich im Fenster „Tastenkürzel“ ändern. Standard {0}, von {1} bis {2}."),
        ("settings.videoVolumeWheelStep", "Volume step of the mouse wheel", "Lautstärkeschritt des Mausrads"),
        ("settings.videoVolumeWheelStepHint", "How many percent one mouse-wheel notch over the speaker of a video changes the volume. Default {0}, from {1} to {2}.", "Um wie viel Prozent ein Rasten des Mausrads über dem Lautsprecher eines Videos die Lautstärke ändert. Standard {0}, von {1} bis {2}."),
    };
}
