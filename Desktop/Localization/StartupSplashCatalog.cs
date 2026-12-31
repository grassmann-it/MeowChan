namespace MeowChan.Desktop.Localization;

/// <summary>Links and release highlights for the startup dialog.</summary>
internal static class StartupSplashCatalog
{
    // The English texts are the titles of the featured entries in the bundled changelog.
    internal static readonly (string Key, string English, string German)[] Highlights =
    [
        ("startup.splash.highlight.fullscreen", "F for fullscreen, M and U for favorites", "F für Vollbild, M und U für Favoriten"),
        ("startup.splash.highlight.videoSpeed", "X and C change the video speed", "X und C ändern die Videogeschwindigkeit"),
        ("startup.splash.highlight.wideSidebars", "Sidebars open on wide pages", "Seitenleisten öffnen sich auf breiten Seiten"),
        ("startup.splash.highlight.fixes", "Fixes for gallery, favorites and settings", "Korrekturen an Galerie, Favoriten und Einstellungen")
    ];

    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("startup.splash.support", "Support development", "Entwicklung unterstützen"),
        ("startup.splash.reportBug", "Report a bug", "Fehler melden"),
        ("startup.splash.whatsNew", "New in {0}", "Neu in {0}"),
        .. Highlights
    ];
}
