namespace MeowChan.Desktop.Localization;

internal static class PerformanceCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("nav.performance", "Performance", "Leistung"),
        ("status.performanceUnavailable", "Performance monitoring becomes available once the session has finished loading.", "Die Leistungsüberwachung ist verfügbar, sobald die Sitzung vollständig geladen ist."),

        ("perf.settings.sampleInterval", "Performance sample interval (ms)", "Leistungs-Abtastintervall (ms)"),
        ("perf.settings.sampleInterval.hint", "How often Status › Performance samples process, disk, queue and worker counters while open or in the tray.", "Wie oft Status › Leistung Prozess-, Datenträger-, Warteschlangen- und Worker-Werte erfasst, solange der Reiter geöffnet oder im Tray aktiv ist."),
        ("perf.settings.sampleInterval.help", "Smaller intervals draw smoother curves with slightly more polling while Performance is open. Sampling stops completely when you switch away from the Performance tab.", "Kürzere Intervalle zeichnen glattere Kurven bei etwas häufigerer Abfrage, solange der Reiter Leistung offen ist. Sobald du den Reiter verlässt, stoppt die Messung vollständig."),
        ("perf.settings.historySamples", "Performance graph history (samples)", "Leistungs-Verlauf (Messpunkte)"),
        ("perf.settings.historySamples.hint", "How many live samples the bounded ring buffer keeps for the mini-graphs, including while hidden in the tray.", "Wie viele Live-Messpunkte der Ringpuffer für die Mini-Graphen behält, auch im Tray."),
        ("perf.settings.historySamples.help", "Multiplied by the sample interval, this sets the visible time span of the mini-graphs. Older samples drop off the ring buffer automatically.", "Zusammen mit dem Abtastintervall ergibt sich daraus die sichtbare Zeitspanne der Mini-Graphen. Ältere Messpunkte fallen automatisch aus dem Ringpuffer."),
        ("perf.settings.exportMinutes", "Performance TSV export history (minutes)", "Leistungs-TSV-Verlauf (Minuten)"),
        ("perf.settings.exportMinutes.hint", "How many completed 1-minute rows are retained in memory for TSV export.", "Wie viele abgeschlossene 1-Minuten-Zeilen im Speicher für den TSV-Export vorgehalten werden."),
        ("perf.settings.exportMinutes.help", "Each completed minute uses the same TSV format as the performance minute log. Older minutes drop off once the limit is reached.", "Jede abgeschlossene Minute nutzt das TSV-Format des Leistungs-Minutenprotokolls. Ältere Minuten werden nach Erreichen der Grenze verdrängt."),
        ("perf.settings.unattributedRead", "Unattributed read warning threshold (MiB/min)", "Hinweisschwelle für nicht zugeordnete Lesezugriffe (MiB/min)"),
        ("perf.settings.unattributedRead.hint", "Show a note in Performance diagnostics after consecutive minutes at or above this rate.", "Zeigt in der Leistungsdiagnose einen Hinweis, wenn der Wert mehrere Minuten in Folge mindestens so hoch ist."),
        ("perf.settings.unattributedReadMinutes", "Sustained unattributed disk read duration (min)", "Dauer für nicht zugeordnete Lesezugriffe (Min.)"),
        ("perf.settings.unattributedReadMinutes.hint", "Consecutive full minutes at or above the rate threshold before the note appears (default {0}, range {1}–{2}).", "Aufeinanderfolgende volle Minuten ab dem Schwellenwert, bevor der Hinweis erscheint (Standard {0}, Bereich {1}–{2})."),

        ("perf.subtitle", "Live process, memory, disk, verification, worker and queue metrics while this tab is open.", "Live-Messwerte zu Prozess, Speicher, Datenträger, Nachprüfung, Workern und Warteschlange, solange dieser Reiter offen ist."),
        ("perf.footnote", "Sampling runs only while Status › Performance is open (including while minimized to the tray, without rendering) and stops completely when you leave this tab. TSV exports use the performance minute log format.", "Die Messung läuft nur, solange Status › Leistung geöffnet ist (auch im Tray ohne Zeichnen) und stoppt vollständig, sobald du den Reiter verlässt. TSV-Exporte nutzen das Format des Leistungs-Minutenprotokolls."),
        ("perf.recording.waiting", "Collecting first baseline sample…", "Erster Ausgangswert wird erfasst…"),
        ("perf.recording.active", "Recording every {0} ms · {1}/{2} samples · {3} min ready for TSV · Uptime {4}", "Aufzeichnung alle {0} ms · {1}/{2} Messpunkte · {3} Min. für TSV bereit · Laufzeit {4}"),
        ("perf.recording.trayNote", "History continues recording in the tray without rendering.", "Verlauf wird im Tray ohne Zeichnen weiter aufgezeichnet."),
        ("perf.export", "Export TSV", "TSV exportieren"),
        ("perf.export.title", "Export performance history", "Leistungsverlauf exportieren"),
        ("perf.export.fileType", "TSV performance log", "TSV-Leistungsprotokoll"),
        ("perf.export.done", "Exported {0} rows to TSV.", "{0} Zeilen als TSV exportiert."),
        ("perf.export.empty", "No performance samples recorded yet.", "Noch keine Leistungsdaten aufgezeichnet."),
        ("perf.export.failed", "TSV export failed: {0}", "TSV-Export fehlgeschlagen: {0}"),
        ("perf.export.unavailable", "File save dialog is not available.", "Dateispeicherdialog ist nicht verfügbar."),
        ("perf.clear", "Clear history", "Verlauf leeren"),
        ("perf.clear.done", "Performance history cleared.", "Leistungsverlauf geleert."),
        ("perf.now", "Now", "Jetzt"),
        ("perf.scale", "Scale {0}", "Skala {0}"),
        ("perf.graph.name", "{0} history, scale {1}", "Verlauf {0}, Skala {1}"),

        ("perf.cpu.title", "Main process CPU", "CPU des Hauptprozesses"),
        ("perf.cpu.caption", "CPU usage", "CPU-Auslastung"),
        ("perf.cpu.peak", "Peak: {0}", "Spitze: {0}"),
        ("perf.windowMaterial.hint", "While window material was active, CPU usage stayed higher during rendering. To compare, set Window material to Off in Settings.", "Bei aktivem Fenster-Material war die CPU-Auslastung während des Renderns anhaltend höher. Wähle zum Vergleich in den Einstellungen unter Fenster-Material die Option „Aus“."),
        ("perf.windowMaterial.help", "With this tab visible, the app compares CPU usage during rendering with quieter periods while window material is active. The app shows a note when CPU usage stays higher during rendering. Your material choice stays active.", "Bei sichtbarem Reiter und aktivem Fenster-Material vergleicht die App die CPU-Auslastung beim Rendern mit ruhigeren Phasen. Bleibt die Auslastung beim Rendern erhöht, erscheint hier ein Hinweis. Das gewählte Material bleibt aktiv."),

        ("perf.memory.title", "Memory (RSS / Managed Heap)", "Speicher (RSS / Managed Heap)"),
        ("perf.memory.rss", "Resident (RSS)", "Arbeitsspeicher (RSS)"),
        ("perf.memory.heap", "Managed heap", "Managed Heap"),
        ("perf.memory.peakRss", "Peak RSS: {0}", "Spitzen-RSS: {0}"),
        ("perf.memory.details", "Live {0} · Committed {1} · LOH {2} · GC {3}/{4}/{5}", "Live {0} · Reserviert {1} · LOH {2} · GC {3}/{4}/{5}"),

        ("perf.disk.title", "Disk I/O per minute", "Datenträger-I/O pro Minute"),
        ("perf.disk.read", "App reads / min", "Lesen (App) / Min."),
        ("perf.disk.process", "Total disk read (process): {0}", "Disk-Read gesamt (Prozess): {0}"),
        ("perf.disk.unattributed", "Unattributed: {0}", "Davon nicht zugeordnet: {0}"),
        ("perf.disk.unavailable", "Not available", "Nicht verfügbar"),
        ("perf.disk.source.storage", "OS disk counter; cached reads may be missing.", "Datenträgerzähler des Betriebssystems; Cache-Lesezugriffe können fehlen."),
        ("perf.disk.source.transfer", "OS read counter; may include non-disk I/O.", "Lesezähler des Betriebssystems; kann auch I/O ohne Datenträgerzugriff enthalten."),
        ("perf.disk.diagnostic", "Unattributed read activity has stayed high. Native playback or database I/O can contribute.", "Nicht zugeordnete Leseaktivität ist anhaltend hoch. Native Wiedergabe oder Datenbank-I/O können dazu beitragen."),
        ("perf.disk.write", "Write / min", "Schreiben / Min."),
        ("perf.disk.peak", "Peak read: {0}", "Spitze Lesen: {0}"),

        ("perf.recheck.title", "Background verification", "Nachprüfung"),
        ("perf.recheck.state.active", "Active", "Aktiv"),
        ("perf.recheck.state.idle", "Idle", "Leerlauf"),
        ("perf.recheck.state.deferredTray", "Deferred in tray", "Im Tray zurückgestellt"),
        ("perf.recheck.state.paused", "Paused", "Pausiert"),
        ("perf.recheck.state.delayed", "Next in {0}", "Nächste in {0}"),
        ("perf.recheck.rate", "Throughput", "Durchsatz"),
        ("perf.recheck.rateDetail", "This session: files {0} · size {1}", "Diese Sitzung: Dateien {0} · Größe {1}"),
        ("perf.recheck.pending", "Pending receipts", "Ausstehende Quittungen"),
        ("perf.recheck.pendingDetail", "Scheduled {0} · Provisional {1} · Legacy {2} · Due soon {3}", "Geplant {0} · Vorläufig {1} · Altbestand {2} · Bald fällig {3}"),
        ("perf.recheck.round", "Receipt round", "Quittungsrunde"),
        ("perf.recheck.roundIdle", "No active round", "Keine aktive Runde"),
        ("perf.recheck.roundDetail", "{0} verified originals in session", "{0} geprüfte Originale in dieser Sitzung"),
        ("perf.recheck.budget", "Byte budget", "Byte-Budget"),
        ("perf.recheck.budgetUnlimited", "Unlimited", "Unbegrenzt"),
        ("perf.recheck.budgetDetail", "{0} of {1} · File limit {2}/min", "{0} von {1} · Dateilimit {2}/Min."),
        ("perf.recheck.budgetDetailUnlimited", "Limit disabled · File limit {0}/min", "Limit aus · Dateilimit {0}/Min."),

        ("perf.workers.title", "Plugin workers", "Plugin-Worker"),
        ("perf.workers.count", "Workers", "Worker"),
        ("perf.workers.ram", "Worker RAM", "Worker-RAM"),
        ("perf.workers.details", "Active slots: {0} · Temp files: {1}", "Aktive Slots: {0} · Temp-Dateien: {1}"),

        ("perf.downloads.title", "Active downloads", "Aktive Downloads"),
        ("perf.downloads.active", "Active", "Aktiv"),
        ("perf.downloads.details", "Queued: {0} · Waiting admission: {1}", "In Warteschlange: {0} · Warten auf Zulassung: {1}"),

        ("perf.threads.title", "Process threads", "Prozess-Threads"),
        ("perf.threads.process", "OS threads", "OS-Threads"),
        ("perf.threads.details", "ThreadPool: {0} · Queue: {1}", "ThreadPool: {0} · Warteschlange: {1}"),

        ("perf.phases.none", "Diagnostics phases: no events recorded yet.", "Diagnose-Phasen: noch keine Ereignisse erfasst."),
        ("perf.phases.summary", "Diagnostics phases: {0} events · Top: {1}", "Diagnose-Phasen: {0} Ereignisse · Top: {1}")
    };
}
