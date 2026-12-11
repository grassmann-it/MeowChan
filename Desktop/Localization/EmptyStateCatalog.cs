namespace MeowChan.Desktop.Localization;

/// <summary>UIX-15 titles, one-line explanations and actions for the themed empty states.</summary>
internal static class EmptyStateCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("emptyState.downloads.title", "No downloads yet", "Noch keine Downloads"),
        ("emptyState.downloads.noWatchedThreads", "No threads watched yet", "Noch keine Threads in Beobachtung"),
        ("emptyState.media.noQueryMatches", "No media match “{0}”", "Keine Medien passen zu „{0}“"),
        ("emptyState.media.noPicture", "No picture selected", "Kein Bild ausgewählt"),
        ("emptyState.downloads.description", "Add a thread or board URL to start watching.", "Füge eine Thread- oder Board-URL hinzu, um sie zu beobachten."),
        ("emptyState.downloads.searchTitle", "No matching downloads", "Keine passenden Downloads"),
        ("emptyState.downloads.searchDescription", "Try another search or clear the current query.", "Versuche eine andere Suche oder leere die aktuelle Abfrage."),
        ("emptyState.archive.title", "Open a thread", "Thread öffnen"),
        ("emptyState.archive.description", "Select a thread on the left or open an archived post by link.", "Wähle links einen Thread oder öffne einen archivierten Post per Link."),
        ("emptyState.archive.openReader", "Open reader", "Reader öffnen"),
        ("emptyState.archive.noMediaTitle", "No saved media", "Keine gespeicherten Medien"),
        ("emptyState.archive.noMediaDescription", "This thread has no saved media yet.", "Dieser Thread hat noch keine gespeicherten Medien."),
        ("emptyState.archive.showPosts", "Show posts", "Posts anzeigen"),
        ("emptyState.media.title", "No medium selected", "Kein Medium ausgewählt"),
        ("emptyState.media.description", "Choose a saved image to preview it here.", "Wähle ein gespeichertes Bild, um es hier anzusehen."),
        ("emptyState.media.selectFirst", "Select first image", "Erstes Bild auswählen"),
        ("emptyState.welcome.title", "Welcome to MeowChan", "Willkommen bei MeowChan"),
        ("emptyState.welcome.description", "Choose a download folder to get started.", "Wähle zum Start einen Download-Ordner."),
        ("emptyState.welcome.action", "Enter folder path", "Ordnerpfad eingeben"),
        ("emptyState.readerSidebar.title", "No post selected", "Kein Post ausgewählt"),
        ("emptyState.tags.title", "No tag selected", "Kein Tag ausgewählt"),
        ("emptyState.tags.description", "Select a tag to view or edit its details.", "Wähle einen Tag, um seine Details anzuzeigen oder zu bearbeiten."),
        ("emptyState.details.title", "No item selected", "Kein Eintrag ausgewählt"),
        ("emptyState.details.watcherTitle", "No watcher selected", "Keine Suchbeobachtung ausgewählt"),
        ("emptyState.details.watcherDescription", "Select a watcher to see its details.", "Wähle eine Suchbeobachtung, um ihre Details anzuzeigen."),
        ("emptyState.booru.searchTitle", "Search Booru", "Booru durchsuchen"),
        ("emptyState.booru.emptyTitle", "No results", "Keine Ergebnisse"),
        ("emptyState.booru.restoredTitle", "Search not loaded yet", "Suche noch nicht geladen"),
        ("emptyState.booru.restoredDescription", "Start the search to load results for this restored tab.", "Starte die Suche, um die Ergebnisse für diesen wiederhergestellten Tab zu laden."),
        ("emptyState.tagging.title", "Tagging queue is empty", "Tagging-Warteschlange leer"),
        ("emptyState.tagging.reviewedTitle", "Queue reviewed", "Warteschlange durchgesehen"),
        ("emptyState.tagging.groupTitle", "Group is empty", "Gruppe ist leer"),
        ("emptyState.watchers.title", "No watchers yet", "Noch keine Suchbeobachtungen"),
        ("emptyState.diagnostics.title", "No current problems", "Keine aktuellen Probleme"),
        ("emptyState.plugins.title", "No plugins to show", "Keine Plugins zum Anzeigen"),
        ("emptyState.filtered.title", "No matches", "Keine Treffer"),
    };
}
