namespace MeowChan.Desktop.Localization;

/// <summary>Links and release highlights for the startup dialog.</summary>
internal static class StartupSplashCatalog
{
    // The English texts are the titles of the featured entries in the bundled changelog.
    internal static readonly (string Key, string English, string German)[] Highlights =
    [
        ("startup.splash.highlight.miniReader", "Downloads dock and mini reader", "Downloads-Dock und Mini-Reader"),
        ("startup.splash.highlight.booru", "Booru sources and search watchers", "Booru-Quellen und Suchbeobachtungen"),
        ("startup.splash.highlight.similarPhotos", "Offline photo similarity", "Ähnliche Fotos offline finden"),
        ("startup.splash.highlight.performance", "Fewer checks of unchanged media", "Weniger Prüfungen unveränderter Medien")
    ];

    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("startup.splash.support", "Support development", "Entwicklung unterstützen"),
        ("startup.splash.reportBug", "Report a bug", "Fehler melden"),
        ("startup.splash.whatsNew", "New in {0}", "Neu in {0}"),
        .. Highlights
    ];
}
