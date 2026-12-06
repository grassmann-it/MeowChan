namespace MeowChan.Desktop.Localization;

/// <summary>Visible limits and their scope, defaults and bounds; arguments are supplied from Config constants.</summary>
internal static class SettingsLimitsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("budgets.hostBackoffStart", "Initial download pause after HTTP 429", "Erste Downloadpause nach HTTP 429"),
        ("budgets.hostBackoffStartHint", "Per host when the server does not give a retry time. Default: {0} s; range: {1}–{2} s.", "Je Host, wenn der Server keine Wartezeit vorgibt. Standard: {0} s; Bereich: {1}–{2} s."),
        ("budgets.hostBackoffCap", "Maximum download pause after repeated HTTP 429", "Maximale Downloadpause nach wiederholtem HTTP 429"),
        ("budgets.hostBackoffCapHint", "Caps the calculated pause only, not Retry-After. Default: {0} s; range: {1}–{2} s.", "Begrenzt nur die berechnete Pause, nicht Retry-After. Standard: {0} s; Bereich: {1}–{2} s."),
        ("budgets.hostBackoffQuiet", "Quiet period for resetting the HTTP 429 counter", "Ruhezeit zum Zurücksetzen des HTTP-429-Zählers"),
        ("budgets.hostBackoffQuietHint", "How long the HTTP 429 history is kept after the host pause ends. Default: {0} min; range: {1}–{2} min.", "So lange bleibt der HTTP-429-Zähler nach Ablauf der Host-Sperre erhalten. Standard: {0} Min.; Bereich: {1}–{2} Min."),
        ("budgets.archiveTagFilterTagsPerList", "Archive tag filters per list", "Archiv-Tagfilter: Tags je Liste"),
        ("budgets.archiveTagFilterTagsPerListHint", "Maximum tags in each include/exclude filter list. Default: {0}; allowed: {1}–{2}. Lowering this does not truncate stored filters.", "Höchstzahl der Tags je Einschluss-/Ausschlussliste. Standard: {0}; erlaubt: {1}–{2}. Ein niedrigerer Wert kürzt gespeicherte Filter nicht."),
        ("budgets.urlTextExportLimitMiB", "URL text export size (MiB)", "Größe des URL-Textexports (MiB)"),
        ("budgets.urlTextExportLimitMiBHint", "Maximum size of a new URL text export. Default: {0} MiB; allowed: {1}–{2} MiB.", "Maximale Größe eines neuen URL-Textexports. Standard: {0} MiB; erlaubt: {1}–{2} MiB."),
        ("budgets.exportHistorySizeMiB", "Export history file size (MiB)", "Dateigröße der Exporthistorie (MiB)"),
        ("budgets.exportHistorySizeMiBHint", "Read and write limit for each export history file. Default: {0} MiB. Range: {1}–{2} MiB.", "Lese- und Schreibgrenze je Datei der Exporthistorie. Standard: {0} MiB. Bereich: {1}–{2} MiB."),
        ("budgets.exportHistoryEntryLimit", "Export history entries", "Einträge in der Exporthistorie"),
        ("budgets.exportHistoryEntryLimitHint", "Read and write limit for entries in each export history file. Default: {0}. Range: {1}–{2}.", "Lese- und Schreibgrenze für Einträge je Datei der Exporthistorie. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.boardAdmissionSizeMiB", "Board rules file size (MiB)", "Dateigröße der Board-Regeln (MiB)"),
        ("budgets.boardAdmissionSizeMiBHint", "Size limit for the board rules file and its backup. Default: {0} MiB. Range: {1}–{2} MiB.", "Größengrenze für die Board-Regeldatei und ihre Sicherung. Standard: {0} MiB. Bereich: {1}–{2} MiB."),
        ("budgets.boardArchiveCacheLimit", "Cached board archives", "Board-Archive im Cache"),
        ("budgets.boardArchiveCacheLimitHint", "Maximum number of board archives cached in memory per source. Default: {0}. Range: {1}–{2}.", "Höchstzahl der Board-Archive je Quelle im Arbeitsspeicher. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.booruHiddenTagTooltipLimit", "Hidden Booru tags named in the tooltip", "Verdeckte Booru-Tags im Tooltip"),
        ("budgets.booruHiddenTagTooltipLimitHint", "Maximum number of hidden tag names listed in the Booru results list tooltip. Default: {0}. Range: {1}–{2}.", "Höchstzahl der verdeckten Tags, die der Tooltip in der Booru-Trefferliste namentlich nennt. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.deletionMarkLimit", "Deletion marks", "Löschvormerkungen"),
        ("budgets.deletionMarkLimitHint", "Maximum number of media marked for deletion. Lowering it keeps existing marks and only stops new ones; unmarking always works. Default: {0}. Range: {1}–{2}.", "Höchstzahl der zum Löschen vorgemerkten Medien. Ein niedrigerer Wert behält vorhandene Vormerkungen und stoppt nur neue; Aufheben geht immer. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.deletionMarkFileLimitMiB", "Deletion marks file size (MiB)", "Dateigröße der Löschvormerkungen (MiB)"),
        ("budgets.deletionMarkFileLimitMiBHint", "Size limit for new deletion marks. A write that does not grow the file is always allowed. Default: {0} MiB. Range: {1}–{2} MiB.", "Größengrenze für neue Löschvormerkungen. Ein Schreibvorgang, der die Datei nicht vergrößert, ist immer erlaubt. Standard: {0} MiB. Bereich: {1}–{2} MiB."),
        ("budgets.slashTagSuggestionCount", "Slash-tag suggestions", "Slash-Tagvorschläge"),
        ("budgets.slashTagSuggestionCountHint", "Maximum suggestions shown while entering a slash tag. Default: {0}; allowed: {1}–{2}.", "Höchstzahl angezeigter Vorschläge bei der Eingabe eines Slash-Tags. Standard: {0}; erlaubt: {1}–{2}."),
        ("budgets.videoScrubCacheMiB", "Video scrub preview cache size (MiB)", "Größe des Video-Scrub-Vorschau-Caches (MiB)"),
        ("budgets.videoScrubCacheMiBHint", "Disk budget for video timeline previews in this profile; original media is unaffected. Default: {0} MiB; allowed: {1}–{2} MiB.", "Speicherbudget für Video-Zeitleistenvorschauen in diesem Profil; Originalmedien bleiben unverändert. Standard: {0} MiB; erlaubt: {1}–{2} MiB."),
        ("settings.shrinkWindowForBarebones", "Shrink the window when switching to Minimal", "Fenster beim Wechsel zu Minimal verkleinern"),
        ("settings.shrinkWindowForBarebonesHint", "On by default. When off, switching to Minimal keeps the current window size. Save to apply; the unsaved view selection does not resize the window.", "Standardmäßig an. Wenn ausgeschaltet, bleibt beim Wechsel zu Minimal die aktuelle Fenstergröße erhalten. Zum Übernehmen speichern; die ungespeicherte Ansichtsauswahl ändert die Fenstergröße nicht."),
    ];
}
