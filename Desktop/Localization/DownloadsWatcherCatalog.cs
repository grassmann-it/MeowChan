namespace MeowChan.Desktop.Localization;

internal static class DownloadsWatcherCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("downloads.watcher.tab", "Booru Watchers", "Booru-Watcher"),
        ("downloads.watcher.filter", "Filter watchers by status", "Suchbeobachtungen nach Status filtern"),
        ("downloads.watcher.state.All", "All statuses", "Alle Zustände"),
        ("downloads.watcher.state.Waiting", "Waiting", "Wartend"),
        ("downloads.watcher.state.Checking", "Checking", "Wird geprüft"),
        ("downloads.watcher.state.Paused", "Paused", "Pausiert"),
        ("downloads.watcher.state.Blocked", "Blocked", "Blockiert"),
        ("downloads.watcher.filteredEmpty", "No watchers match this status.", "Keine Suchbeobachtung hat diesen Status."),
        ("downloads.watcher.empty", "Create a watcher from a tag search in Booru.", "Lege in Booru aus einer Tag-Suche eine Suchbeobachtung an."),
        ("downloads.watcher.openBooru", "Open in Booru", "In Booru öffnen"),
        ("downloads.watcher.navigationFailed", "Could not focus this watcher in Booru.", "Diese Suchbeobachtung konnte in Booru nicht fokussiert werden."),
        ("downloads.watcher.check", "Check once", "Einmal prüfen"),
        ("downloads.watcher.retryAt", "Retry possible from {0}", "Erneuter Versuch ab {0}"),
        ("downloads.watcher.pausedHelp", "Automatic checks are paused. A one-time check keeps the watcher paused.",
            "Automatische Prüfungen ruhen. Nach einer einmaligen Prüfung bleibt die Suchbeobachtung pausiert."),
        ("downloads.watcher.accountRequired", "This source needs its own watcher approval. Open Sources / Accounts and choose Allow for watchers.",
            "Diese Quelle braucht eine eigene Watcher-Freigabe. Öffne Quellen / Konten und wähle „Für Watcher freigeben“."),
        ("downloads.watcher.detailsLoading", "Reading local findings…", "Lokale Funde werden gelesen…"),
        ("downloads.watcher.detailsUnavailable", "Local findings could not be read.", "Lokale Funde konnten nicht gelesen werden."),
        ("downloads.watcher.counts", "Found: {0} · Pending: {1} · Cancelled: {2} · Saved locally: {3}",
            "Gefunden: {0} · Vorgemerkt: {1} · Abgebrochen: {2} · Lokal gespeichert: {3}"),
        ("downloads.watcher.openSearch", "Open search in MeowChan", "Suche in MeowChan öffnen"),
        ("downloads.watcher.openSearchFor", "Open search “{0}” in MeowChan", "Suche „{0}“ in MeowChan öffnen"),
        ("downloads.watcher.findings", "Local findings", "Lokale Funde"),
        ("downloads.watcher.findingsFor", "Show local findings for “{0}”", "Lokale Funde für „{0}“ anzeigen"),
        ("downloads.watcher.findingsPage", "{0}–{1} of {2}", "{0}–{1} von {2}"),
        ("downloads.watcher.findingRow", "Post #{0} · Found {1} · {2}", "Post #{0} · Gefunden am {1} · {2}"),
        ("downloads.watcher.finding.Found", "Found", "Gefunden"),
        ("downloads.watcher.finding.Pending", "Download pending", "Download vorgemerkt"),
        ("downloads.watcher.finding.Cancelled", "Download cancelled", "Download abgebrochen"),
        ("downloads.watcher.finding.Local", "Saved locally", "Lokal gespeichert"),
        ("downloads.watcher.finding.LocalUnavailable", "Local link, file unavailable", "Lokal verknüpft, Datei nicht verfügbar"),
        ("downloads.watcher.openPost", "Open post in MeowChan", "Post in MeowChan öffnen"),
        ("downloads.watcher.baselineSet", "Starting point set. Older matches stay outside this watcher’s downloads.",
            "Startpunkt gesetzt. Ältere Treffer bleiben außerhalb der Downloads dieser Suchbeobachtung."),
    ];
}
