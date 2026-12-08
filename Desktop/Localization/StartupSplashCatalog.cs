namespace MeowChan.Desktop.Localization;

/// <summary>
/// Texts for the upgraded 1.2.0 startup dialog: subtle support link and one-line tips / "New in 1.2.0" highlights.
/// </summary>
internal static class StartupSplashCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("startup.splash.support", "Support development", "Entwicklung unterstützen"),
        ("startup.splash.hint.toolbars",
            "New in 1.2.0: Right-click any toolbar to customize and pin actions.",
            "Neu in 1.2.0: Per Rechtsklick lässt sich jede Werkzeugleiste anpassen."),
        ("startup.splash.hint.themes",
            "New in 1.2.0: Theme Studio, theme imports and optional window materials.",
            "Neu in 1.2.0: Theme-Studio, Theme-Importe und optionale Fenster-Materialien."),
        ("startup.splash.hint.dragDrop",
            "New in 1.2.0: Drag links, files and folders directly into MeowChan.",
            "Neu in 1.2.0: Links, Dateien und Ordner direkt in MeowChan ziehen."),
        ("startup.splash.hint.markDelete",
            "New in 1.2.0: Mark saved files for deletion and review them later.",
            "Neu in 1.2.0: Gespeicherte Dateien zum Löschen vormerken und später prüfen."),
        ("startup.splash.hint.whatsNew",
            "Tip: Open About → What’s new anytime for offline release notes.",
            "Tipp: Unter Über → Neu in dieser Version stehen die Versionshinweise offline."),
        ("startup.splash.hint.notifications",
            "New in 1.2.0: Background notifications with optional quiet hours in Settings.",
            "Neu in 1.2.0: Hintergrund-Benachrichtigungen mit optionalen Ruhezeiten in den Einstellungen."),
    ];
}
