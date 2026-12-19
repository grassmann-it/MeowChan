namespace MeowChan.Desktop.Localization;

/// <summary>Links and release highlights for the startup dialog.</summary>
internal static class StartupSplashCatalog
{
    // The English texts are the titles of the featured entries in the bundled changelog.
    internal static readonly (string Key, string English, string German)[] Highlights =
    [
        ("startup.splash.highlight.browserLinks", "Browser links for threads and boards", "Browserlinks für Threads und Boards"),
        ("startup.splash.highlight.appImageRepair", "Automatic AppImage plugin repair", "Automatische Plugin-Reparatur im AppImage"),
        ("startup.splash.highlight.videoPreviews", "Steady video previews", "Ruhige Videovorschau"),
        ("startup.splash.highlight.appIcon", "Mila as the app icon", "Mila als App-Symbol")
    ];

    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("startup.splash.support", "Support development", "Entwicklung unterstützen"),
        ("startup.splash.reportBug", "Report a bug", "Fehler melden"),
        ("startup.splash.whatsNew", "New in {0}", "Neu in {0}"),
        .. Highlights
    ];
}
