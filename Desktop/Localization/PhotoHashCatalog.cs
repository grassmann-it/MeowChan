namespace MeowChan.Desktop.Localization;

/// <summary>Texts for local photo similarity search (pHash): context menus, results window, index status and settings.</summary>
internal static class PhotoHashCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("settings.unitBits", "Bits", "Bit"),
        ("settings.unitMegapixels", "Megapixels (MP)", "Megapixel (MP)"),

        ("phash.menu.findSimilar", "Find similar…", "Ähnliche finden…"),
        ("phash.menu.reason.notPhoto", "Only available for locally saved original photos and videos.", "Nur für lokal gespeicherte Originalfotos und -videos verfügbar."),

        ("phash.window.title", "Find similar: {0}", "Ähnliche finden: {0}"),
        ("phash.window.titleUnnamed", "Find similar", "Ähnliche finden"),
        ("phash.status.searching", "Searching for similar media…", "Ähnliche Medien werden gesucht…"),
        ("phash.status.ready", "{0} of {1} photos indexed", "{0} von {1} Fotos indiziert"),
        ("phash.status.indexing", "Building index: {0} of {1} photos indexed", "Index wird aufgebaut: {0} von {1} Fotos indiziert"),
        ("phash.status.disabled", "Photo similarity search is turned off in Settings.", "Die Foto-Ähnlichkeitssuche ist in den Einstellungen ausgeschaltet."),
        ("phash.status.sourceUnavailable", "This medium is currently unavailable for similarity search.", "Dieses Medium ist für die Ähnlichkeitssuche derzeit nicht verfügbar."),
        ("phash.status.noPoster", "No poster image", "Kein Posterbild"),
        ("phash.status.videoPostersDisabled", "Video poster indexing is turned off in Settings.", "Die Indizierung von Video-Posterbildern ist in den Einstellungen ausgeschaltet."),
        ("phash.status.videoCoverage", "{0} of {1} videos with a poster image indexed · no poster image: {2}", "{0} von {1} Videos mit Posterbild indiziert · kein Posterbild: {2}"),
        ("phash.status.indexUnavailable", "The photo similarity index is currently unavailable.", "Der Foto-Ähnlichkeitsindex ist derzeit nicht verfügbar."),
        ("phash.status.withdrawn", "Content rules changed. Displayed results were withdrawn; choose Refresh to search again.", "Inhaltsregeln wurden geändert. Angezeigte Ergebnisse wurden zurückgezogen; „Aktualisieren“ sucht erneut."),
        ("phash.status.failed", "Similarity search could not be completed.", "Die Ähnlichkeitssuche konnte nicht abgeschlossen werden."),

        ("phash.results.count", "{0} matches found", "{0} Treffer gefunden"),
        ("phash.results.count.one", "{0} match found", "{0} Treffer gefunden"),
        ("phash.results.partial", "{0} matches so far (index is still building)", "Bisher {0} Treffer (Index wird noch aufgebaut)"),
        ("phash.results.partial.one", "{0} match so far (index is still building)", "Bisher {0} Treffer (Index wird noch aufgebaut)"),
        ("phash.results.empty", "No matches found.", "Keine Treffer gefunden."),
        ("phash.results.indexingEmpty", "No matches yet — the index is still building.", "Noch keine Treffer – der Index wird noch aufgebaut."),
        ("phash.results.disabledHint", "Turn on the local photo similarity index in Settings to compare photos by visual similarity. Existing files are indexed gradually in the background.", "Schalte den lokalen Foto-Ähnlichkeitsindex in den Einstellungen ein, um Fotos nach visueller Ähnlichkeit zu vergleichen. Vorhandene Dateien werden schrittweise im Hintergrund indiziert."),

        ("phash.match.distance", "Distance: {0} bits · {1}% similar", "Abstand: {0} Bit · {1} % ähnlich"),
        ("phash.match.distance.one", "Distance: {0} bit · {1}% similar", "Abstand: {0} Bit · {1} % ähnlich"),
        ("phash.match.occurrences", "{0} identical occurrences", "{0} identische Fundstellen"),
        ("phash.match.occurrences.one", "{0} occurrence", "{0} Fundstelle"),
        ("phash.match.videoPoster", "Video (poster image)", "Video (Posterbild)"),

        ("phash.action.open", "Open in gallery", "In Galerie öffnen"),
        ("phash.action.compare", "Compare", "Vergleichen"),
        ("phash.action.refresh", "Refresh", "Aktualisieren"),
        ("phash.action.openSettings", "Open settings…", "Einstellungen öffnen…"),
        ("phash.action.entryUnavailable", "This match is no longer available under the current rules or files.", "Dieser Treffer ist unter den aktuellen Regeln oder Dateien nicht mehr verfügbar."),

        ("budgets.photoHashEnabled", "Local photo similarity index", "Lokaler Foto-Ähnlichkeitsindex"),
        ("budgets.photoHashEnabledHint", "Off by default. Gradually computes perceptual hashes for locally saved static photos in the background so “Find similar…” can compare them offline. Shares the background read budget with media folder hashing and respects the tray pause profile.", "Standardmäßig aus. Berechnet im Hintergrund schrittweise Wahrnehmungs-Hashes für lokal gespeicherte statische Fotos, damit „Ähnliche finden…“ sie offline vergleichen kann. Teilt sich das Lesebudget im Hintergrund mit dem Medienordner-Hashing und folgt dem Tray-Pausenprofil."),
        ("budgets.photoHashVideoPostersEnabled", "Include saved video poster images", "Gespeicherte Video-Posterbilder einbeziehen"),
        ("budgets.photoHashVideoPostersEnabledHint", "Requires the local photo similarity index. Uses only poster files already in the cache; videos without one are skipped. Does not generate posters.", "Erfordert den lokalen Foto-Ähnlichkeitsindex. Verwendet nur bereits im Cache gespeicherte Posterdateien; Videos ohne Posterbild werden übersprungen. Erstellt keine Posterbilder."),
        ("budgets.photoHashDistance", "Photo similarity: maximum bit distance", "Foto-Ähnlichkeit: maximaler Bit-Abstand"),
        ("budgets.photoHashDistanceHint", "Maximum Hamming distance (out of 64 bits) for a photo to appear as a match. 0 finds only matching perceptual hashes; higher values allow larger visual differences. Default: {0} bits. Range: {1}–{2} bits.", "Maximaler Hamming-Abstand (von 64 Bit), bis zu dem ein Foto als Treffer erscheint. 0 findet nur übereinstimmende Hashes; höhere Werte lassen größere visuelle Abweichungen zu. Standard: {0} Bit. Bereich: {1}–{2} Bit."),
        ("budgets.photoHashMaxResults", "Photo similarity: maximum results", "Foto-Ähnlichkeit: maximale Ergebniszahl"),
        ("budgets.photoHashStartupSeconds", "Photo similarity: startup delay", "Foto-Ähnlichkeit: Wartezeit nach dem Start"),
        ("budgets.photoHashStartupSecondsHint", "Seconds before background indexing starts. Manual searches do not wait. Default: {0}. Range: {1}–{2}.", "Sekunden bis zum Beginn der Hintergrundindizierung. Manuelle Suchen warten nicht. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.photoHashBatchSize", "Photo similarity: write batch size", "Foto-Ähnlichkeit: Schreibstapelgröße"),
        ("budgets.photoHashBatchSizeHint", "Maximum number of photo hashes written per background transaction. Default: {0}. Range: {1}–{2}.", "Höchstzahl der Foto-Hashes pro Hintergrundtransaktion. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.photoHashFailureEntries", "Photo similarity: remembered file failures", "Foto-Ähnlichkeit: gemerkte Dateifehler"),
        ("budgets.photoHashFailureEntriesHint", "Maximum number of failed file checks remembered to avoid rereading unchanged files in the background. Default: {0}. Range: {1}–{2}.", "Höchstzahl gemerkter fehlgeschlagener Dateiprüfungen, damit unveränderte Dateien im Hintergrund nicht erneut gelesen werden. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.photoHashMaxResultsHint", "Maximum number of similar photos shown per search, ordered by smallest distance first. Default: {0}. Range: {1}–{2}.", "Höchstzahl angezeigter ähnlicher Fotos je Suche, sortiert nach dem kleinsten Abstand zuerst. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.photoHashCpuPercent", "Photo similarity: background CPU target (%)", "Foto-Ähnlichkeit: CPU-Ziel im Hintergrund (%)"),
        ("budgets.photoHashCpuPercentHint", "Target process CPU budget (percentage of one core) for background photo indexing; pauses new indexing jobs when the app is busy with downloads or the gallery. Disk reads also share the background read budget above. Default: {0}%. Range: {1}–{2}%.", "Zielwert der Prozess-CPU (Prozent eines Kerns) für die Hintergrund-Indizierung von Fotos; stellt neue Indexaufträge zurück, wenn Downloads oder Galerie die App auslasten. Datenträger-Lesevorgänge teilen sich zusätzlich das Lesebudget im Hintergrund weiter oben. Standard: {0} %. Bereich: {1}–{2} %."),
        ("budgets.photoHashParallelism", "Photo similarity: concurrent indexing jobs", "Foto-Ähnlichkeit: gleichzeitige Indexaufträge"),
        ("budgets.photoHashParallelismHint", "How many photos may be decoded and hashed at the same time in the background. Keep at 1 for quiet background operation. Default: {0}. Range: {1}–{2}.", "Wie viele Fotos gleichzeitig im Hintergrund dekodiert und gehasht werden dürfen. Für ruhigen Hintergrundbetrieb bei 1 belassen. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.photoHashFileMiB", "Photo similarity: maximum file size (MiB)", "Foto-Ähnlichkeit: maximale Dateigröße (MiB)"),
        ("budgets.photoHashFileMiBHint", "Largest photo file size processed by the background similarity indexer; larger files are skipped. Default: {0} MiB. Range: {1}–{2} MiB.", "Maximale Dateigröße eines Fotos für die Hintergrund-Indizierung; größere Dateien werden übersprungen. Standard: {0} MiB. Bereich: {1}–{2} MiB."),
        ("budgets.photoHashMegapixels", "Photo similarity: maximum source resolution (MP)", "Foto-Ähnlichkeit: maximale Quellauflösung (MP)"),
        ("budgets.photoHashMegapixelsHint", "Maximum pixel count of a source photo accepted by the similarity indexer; larger images are skipped to bound decoder memory. Default: {0} MP. Range: {1}–{2} MP.", "Maximale Pixelzahl eines Quellfotos für die Ähnlichkeitsindizierung; größere Bilder werden übersprungen, um den Decoder-Speicher zu begrenzen. Standard: {0} MP. Bereich: {1}–{2} MP."),
        ("budgets.photoHashDecodeMiB", "Photo similarity: decoder buffer budget (MiB)", "Foto-Ähnlichkeit: Decoder-Pufferbudget (MiB)"),
        ("budgets.photoHashDecodeMiBHint", "Maximum estimated native decoder buffer memory reserved across running photo similarity jobs. Default: {0} MiB. Range: {1}–{2} MiB.", "Maximaler geschätzter nativer Decoder-Pufferspeicher über laufende Foto-Ähnlichkeitsaufträge hinweg. Standard: {0} MiB. Bereich: {1}–{2} MiB."),
        ("budgets.photoHashCacheMiB", "Photo similarity: index cache limit (MiB)", "Foto-Ähnlichkeit: Index-Cache-Grenze (MiB)"),
        ("budgets.photoHashCacheMiBHint", "Maximum disk size of the derived local photo similarity database in this profile; original media files are unaffected. Default: {0} MiB. Range: {1}–{2} MiB.", "Maximale Größe der abgeleiteten lokalen Foto-Ähnlichkeitsdatenbank auf dem Datenträger in diesem Profil; Originalmedien bleiben unverändert. Standard: {0} MiB. Bereich: {1}–{2} MiB."),
    ];
}
