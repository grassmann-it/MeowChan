namespace MeowChan.Desktop.Localization;

internal static class BooruWatcherCheckReportCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("booru.ui.watcher.checkReport.title", "Last check report", "Bericht der letzten Prüfung"),
        ("booru.ui.watcher.checkReport.finished", "{0} · {1}", "{0} · {1}"),
        ("booru.ui.watcher.checkReport.empty", "No visible new findings in this check.", "Keine sichtbaren neuen Funde in dieser Prüfung."),
        ("booru.ui.watcher.checkReport.missing", "No report has been saved for this watcher yet.", "Für diese Suchbeobachtung wurde noch keine Fundbilanz gespeichert."),
        ("booru.ui.watcher.checkReport.row", "Post {0} · {1}", "Post {0} · {1}"),
        ("booru.ui.watcher.checkReport.kindCompleted", "Completed", "Abgeschlossen"),
        ("booru.ui.watcher.checkReport.kindBaselineEstablished", "Starting point set", "Ausgangspunkt gesetzt"),
        ("booru.ui.watcher.checkReport.kindPartialBudgetLimited", "Page limit reached", "Seitenlimit erreicht"),
        ("booru.ui.watcher.checkReport.kindDeferred", "Deferred", "Zurückgestellt"),
        ("booru.ui.watcher.checkReport.kindFailed", "Check failed", "Prüfung fehlgeschlagen"),
        ("booru.ui.watcher.checkReport.kindCancelled", "Check stopped", "Prüfung angehalten"),
        ("booru.ui.watcher.checkReport.kindRejected", "Check rejected", "Prüfung abgelehnt"),
        ("booru.ui.watcher.checkReport.kindSourceUnavailable", "Source unavailable", "Quelle nicht verfügbar"),
        ("booru.ui.watcher.checkReport.stateQueued", "Newly queued at check", "Bei der Prüfung neu eingereiht"),
        ("booru.ui.watcher.checkReport.stateAlreadyQueued", "Already queued at check", "Bei der Prüfung bereits eingereiht"),
        ("booru.ui.watcher.checkReport.stateAlreadyLocal", "Already saved locally at check", "Bei der Prüfung bereits lokal gespeichert"),
        ("booru.ui.watcher.checkReport.stateSaved", "Newly queued and now saved locally", "Neu eingereiht und inzwischen lokal gespeichert"),
        ("booru.ui.watcher.checkReport.stateAlreadyQueuedSaved", "Already queued and now saved locally", "Bereits eingereiht und inzwischen lokal gespeichert"),
        ("booru.ui.watcher.checkReport.stateLocalUnavailable", "Local link, file unavailable", "Lokal verknüpft, Datei nicht verfügbar"),
        ("booru.ui.watcher.checkReport.stateOriginalUnavailable", "Skipped · no downloadable original available", "Übersprungen · kein herunterladbares Original verfügbar"),
        ("booru.ui.watcher.checkReport.stateNotAdmitted", "Skipped · queue admission declined", "Übersprungen · Aufnahme in die Warteschlange abgelehnt"),
        ("booru.ui.watcher.checkReport.stateKeptCancelled", "Skipped · original was previously cancelled", "Übersprungen · Original-Download zuvor abgebrochen"),
        ("booru.ui.watcher.checkReport.stateCancelledAfterQueue", "Queued and later cancelled", "Eingereiht und später abgebrochen"),
        ("booru.ui.watcher.checkReport.stateTargetUnconfirmed", "Skipped · save destination unconfirmed", "Übersprungen · Speicherziel nicht bestätigt"),
        ("booru.ui.watcher.checkReport.stateInMediaTrash", "Skipped · original in Media Trash", "Übersprungen · Original im Medienpapierkorb")
    };
}
