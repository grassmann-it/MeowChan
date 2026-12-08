namespace MeowChan.Desktop.Localization;

/// <summary>Texts for the immediate-start shell placeholders and early availability reasons. Registered in <see cref="BuiltInCatalog"/>.</summary>
internal static class StartupShellCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("startup.shell.preparing", "Preparing – {0}", "Wird vorbereitet – {0}"),
        ("startup.shell.phase.catalog", "Loading catalog", "Katalog wird geladen"),
        ("startup.shell.phase.plugins", "Checking plugins", "Plugins werden geprüft"),
        ("startup.shell.phase.downloads", "Restoring downloads", "Downloads werden wiederhergestellt"),
        ("startup.shell.phase.recoveryFailed", "Startup recovery required", "Startwiederherstellung erforderlich"),
        ("startup.shell.openStatus", "Open status", "Status öffnen"),
        ("startup.shell.placeholder.media", "The media library opens automatically once the session is ready.", "Die Medienbibliothek öffnet sich automatisch, sobald die Sitzung bereit ist."),
        ("startup.shell.placeholder.tagging", "The tagging queue opens automatically once the session is ready.", "Die Tagging-Warteschlange öffnet sich automatisch, sobald die Sitzung bereit ist."),
        ("startup.shell.placeholder.booru", "Booru sources and saved tabs appear only after plugins and content settings are verified.", "Booru-Quellen und gespeicherte Tabs erscheinen erst, sobald Plugins und Inhaltsregeln geprüft sind."),
        ("startup.shell.placeholder.sources", "Sources and plugins open automatically once plugin checks finish.", "Quellen und Plugins öffnen sich automatisch, sobald die Pluginprüfung abgeschlossen ist."),
        ("startup.shell.placeholder.rules", "Media rules appear automatically once the local profile catalog has loaded.", "Medienregeln erscheinen automatisch, sobald der lokale Profilkatalog geladen ist."),
        ("startup.shell.settings.loading", "Loading settings…", "Einstellungen werden geladen …"),
        ("startup.shell.booruDraft.watermark", "Draft search tags (not submitted automatically)", "Suchentwurf eingeben (wird nicht automatisch abgesendet)"),
        ("startup.shell.booruDraft.searchAction", "Search", "Suchen"),
        ("startup.shell.reason.booruPending", "Available once Booru sources are ready.", "Verfügbar, sobald die Booru-Quellen bereit sind."),
    };
}
