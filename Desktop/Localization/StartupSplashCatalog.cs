namespace MeowChan.Desktop.Localization;

/// <summary>Links and release highlights for the startup dialog.</summary>
internal static class StartupSplashCatalog
{
    // The English texts are the titles of the featured entries in the bundled changelog.
    internal static readonly (string Key, string English, string German)[] Highlights =
    [
        ("startup.splash.highlight.toolbars", "Customizable toolbars", "Anpassbare Werkzeugleisten"),
        ("startup.splash.highlight.themes", "Theme Studio and theme packs", "Theme-Studio und Theme-Pakete"),
        ("startup.splash.highlight.dragDrop", "Drag and drop across the app", "Drag-and-drop in der ganzen App")
    ];

    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("startup.splash.support", "Support development", "Entwicklung unterstützen"),
        ("startup.splash.reportBug", "Report a bug", "Fehler melden"),
        ("startup.splash.whatsNew", "New in {0}", "Neu in {0}"),
        .. Highlights
    ];
}
