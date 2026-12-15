namespace MeowChan.Desktop.Localization;

internal static class DownloadsStartInTrayCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.startInTray", "Start in system tray", "Im Infobereich starten"),
        ("settings.startInTrayHint",
            "Start hidden in the system tray when a tray host is available (same as --minimized). Startup dialogs still show the window.",
            "Startet versteckt im Infobereich, sobald ein Tray-Host verfügbar ist (wie --minimized). Startdialoge zeigen das Fenster weiterhin an.")
    ];
}
