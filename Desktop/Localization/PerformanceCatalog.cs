using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace MeowChan.Desktop.Localization;

internal static class PerformanceCatalog
{
    // Settings binds to LanguageChoices to refresh the hint whenever it rebuilds its localized labels.
    public static IValueConverter AppearanceHelp { get; } = new AppearanceHelpConverter();

    private sealed class AppearanceHelpConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            parameter is string key ? Texts.T(key) : Avalonia.AvaloniaProperty.UnsetValue;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("settings.icons.hint", "Choose the symbols used by the app. Follow the active theme, use Feather, or select an installed icon set.", "Wähle die Symbole der App. Folge dem aktiven Theme, verwende Feather oder wähle einen installierten Symbolsatz."),
        ("settings.windowMaterial.pauseDuringActivity.hint", "The window effect returns after the delay set below when scrolling or video playback stops.", "Nach dem Scrollen oder der Wiedergabe kehrt der Fenstereffekt nach der unten eingestellten Wartezeit zurück."),
        ("settings.titleBar.elements.graph.hint", "Show transfer graphs in the title bar when there is enough room.", "Zeigt die Transferdiagramme bei ausreichend Platz in der Titelleiste."),
        ("settings.titleBar.elements.network.hint", "Show download and upload rates in the title bar.", "Zeigt Download- und Uploadraten in der Titelleiste."),
        ("settings.titleBar.elements.disk.hint", "Show disk read and write rates in the title bar.", "Zeigt Lese- und Schreibraten des Datenträgers in der Titelleiste."),
        ("settings.titleBar.elements.downloads.hint", "Show the active download count in the title bar.", "Zeigt die Anzahl aktiver Downloads in der Titelleiste."),
        ("settings.titleBar.elements.problems.hint", "Show the problem count in the title bar.", "Zeigt die Anzahl der Probleme in der Titelleiste."),

        ("nav.performance", "Performance", "Leistung"),
        ("status.performanceUnavailable", "Performance monitoring becomes available once the session has finished loading.", "Die Leistungsüberwachung ist verfügbar, sobald die Sitzung vollständig geladen ist."),

        ("perf.settings.sampleInterval", "Performance sample interval (ms)", "Leistungs-Abtastintervall (ms)"),
        ("perf.settings.sampleInterval.hint", "How often Status › Performance samples process, disk, queue and worker counters while open or in the tray.", "Wie oft Status › Leistung Prozess-, Datenträger-, Warteschlangen- und Worker-Werte erfasst, solange der Reiter geöffnet oder im Tray aktiv ist."),
        ("perf.settings.sampleInterval.help", "Smaller intervals draw smoother curves with slightly more polling while Performance is open. Sampling stops completely when you switch away from the Performance tab.", "Kürzere Intervalle zeichnen glattere Kurven bei etwas häufigerer Abfrage, solange der Reiter Leistung offen ist. Sobald du den Reiter verlässt, stoppt die Messung vollständig."),
        ("perf.settings.historySamples", "Performance graph history (samples)", "Leistungs-Verlauf (Messpunkte)"),
        ("perf.settings.historySamples.hint", "Minimum number of live readings to keep, including in the tray.", "Mindestzahl der gespeicherten Live-Messpunkte, auch im Tray."),
        ("perf.settings.historySamples.help", "The buffer grows when the chart window needs more readings. Older readings drop out as the buffer fills.", "Der Puffer wächst, wenn das Diagrammfenster mehr Messpunkte benötigt. Ist der Puffer voll, fallen die ältesten Messpunkte heraus."),
        ("perf.settings.exportMinutes", "Performance TSV export history (minutes)", "Leistungs-TSV-Verlauf (Minuten)"),
        ("perf.settings.exportMinutes.hint", "How many completed 1-minute rows are retained in memory for TSV export.", "Wie viele abgeschlossene 1-Minuten-Zeilen im Speicher für den TSV-Export vorgehalten werden."),
        ("perf.settings.exportMinutes.help", "Each completed minute uses the same TSV format as the performance minute log. Older minutes drop off once the limit is reached.", "Jede abgeschlossene Minute nutzt das TSV-Format des Leistungs-Minutenprotokolls. Ältere Minuten werden nach Erreichen der Grenze verdrängt."),
        ("perf.settings.unattributedRead", "Unattributed read warning threshold (MiB/min)", "Hinweisschwelle für nicht zugeordnete Lesezugriffe (MiB/min)"),
        ("perf.settings.unattributedRead.hint", "Show a note in Performance diagnostics after consecutive minutes at or above this rate.", "Zeigt in der Leistungsdiagnose einen Hinweis, wenn der Wert mehrere Minuten in Folge mindestens so hoch ist."),
        ("perf.settings.unattributedReadMinutes", "Sustained unattributed disk read duration (min)", "Dauer für nicht zugeordnete Lesezugriffe (Min.)"),
        ("perf.settings.unattributedReadMinutes.hint", "Consecutive full minutes at or above the rate threshold before the note appears (default {0}, range {1}–{2}).", "Aufeinanderfolgende volle Minuten ab dem Schwellenwert, bevor der Hinweis erscheint (Standard {0}, Bereich {1}–{2})."),

        ("perf.subtitle", "Live process, memory, disk, verification, worker and queue metrics while this tab is open.", "Live-Messwerte zu Prozess, Speicher, Datenträger, Nachprüfung, Workern und Warteschlange, solange dieser Reiter offen ist."),
        ("perf.footnote", "Sampling runs only while Status › Performance is open (including while minimized to the tray, without rendering) and stops completely when you leave this tab. TSV exports include the selected CPU percentage and its reference. The original proc_cpu_pct column uses one core.", "Die Messung läuft nur, solange Status › Leistung geöffnet ist (auch im Tray ohne Zeichnen) und stoppt vollständig, sobald du den Reiter verlässt. Der TSV-Export enthält den gewählten CPU-Prozentwert samt Bezugsbasis. Die bestehende Spalte proc_cpu_pct bezieht sich auf einen Kern."),
        ("perf.recording.waiting", "Collecting first baseline sample…", "Erster Ausgangswert wird erfasst…"),
        ("perf.recording.active", "Recording every {0}\u00A0ms · {1}/{2} samples · {3}\u00A0min ready for TSV · Uptime {4}", "Aufzeichnung alle {0}\u00A0ms · {1}/{2} Messpunkte · {3}\u00A0Min. für TSV bereit · Laufzeit {4}"),
        ("perf.recording.trayNote", "The sample count shows stored readings and the capacity of the history buffer. Recording pauses when Performance is deselected. With Performance selected, recording continues in the tray.", "Die Messpunktzahl zeigt die gespeicherten Werte und die Kapazität des Verlaufspuffers. Beim Verlassen von Leistung pausiert die Aufzeichnung. Bleibt Leistung ausgewählt, läuft sie im Tray weiter."),
        ("perf.recording.gapLegend", "Hatched areas show gaps in recording", "Schraffiert sind Zeiten ohne Aufzeichnung"),
        ("perf.recording.gapInactive", "No recording while the Performance page was deselected.", "Keine Aufzeichnung, während Leistung nicht ausgewählt war."),
        ("perf.recording.gapDelayed", "No recording during this sampling interruption.", "Keine Aufzeichnung während dieser Messunterbrechung."),
        ("perf.export", "Export TSV", "TSV exportieren"),
        ("perf.export.title", "Export performance history", "Leistungsverlauf exportieren"),
        ("perf.export.fileType", "TSV performance log", "TSV-Leistungsprotokoll"),
        ("perf.export.done", "TSV export complete. Rows exported: {0}.", "TSV-Export abgeschlossen. Exportierte Zeilen: {0}."),
        ("perf.export.empty", "No performance samples recorded yet.", "Noch keine Leistungsdaten aufgezeichnet."),
        ("perf.export.failed", "TSV export failed: {0}", "TSV-Export fehlgeschlagen: {0}"),
        ("perf.export.unavailable", "File save dialog is not available.", "Dateispeicherdialog ist nicht verfügbar."),
        ("perf.clear", "Clear history", "Verlauf leeren"),
        ("perf.clear.done", "Performance history cleared.", "Leistungsverlauf geleert."),
        ("perf.now", "Now", "Jetzt"),
        ("perf.unit.perMinute", "/min", "/min"),
        ("perf.span.minutes", "\u2212{0}\u00A0min", "\u2212{0}\u00A0min"),
        ("perf.span.seconds", "\u2212{0}\u00A0s", "\u2212{0}\u00A0s"),
        ("perf.duration.hoursMinutes", "{0}\u00A0h\u00A0{1}\u00A0min", "{0}\u00A0h\u00A0{1}\u00A0min"),
        ("perf.duration.minutesSeconds", "{0}\u00A0min\u00A0{1}\u00A0s", "{0}\u00A0min\u00A0{1}\u00A0s"),
        ("perf.duration.seconds", "{0}\u00A0s", "{0}\u00A0s"),
        ("perf.graph.name", "{0} history, scale {1}", "Verlauf {0}, Skala {1}"),

        ("perf.settings.cpuDisplay", "CPU display", "CPU-Anzeige"),
        ("perf.settings.allCores", "% of all cores (Task Manager)", "% aller Kerne (Task-Manager)"),
        ("perf.settings.oneCore", "% of one core (top)", "% eines Kerns (top)"),
        ("perf.settings.graphMinutes", "Chart time window", "Zeitfenster der Diagramme"),
        ("perf.settings.graphMinutes.hint", "Choose how many minutes of history the charts show. The window grows as readings arrive.", "Wähle, wie viele Minuten Verlauf die Diagramme zeigen. Das Fenster wächst mit den verfügbaren Messwerten."),
        ("perf.settings.graphMinutes.preset", "{0} min", "{0} Min."),
        ("perf.recording.firstInterval", "Collecting the first measurement interval…", "Erstes Messintervall läuft…"),
        ("perf.cpu.value.allCores", "{0} of total CPU ({1} logical cores)", "{0} der Gesamt-CPU ({1} logische Kerne)"),
        ("perf.cpu.value.oneCore", "{0} of one core ({1} logical cores)", "{0} eines Kerns ({1} logische Kerne)"),
        ("perf.cpu.compact.allCores", "CPU {0} of all cores", "CPU {0} aller Kerne"),
        ("perf.cpu.compact.oneCore", "CPU {0} of one core", "CPU {0} eines Kerns"),
        ("perf.cpu.cores", "≈ {0} cores in use", "≈ {0} Kerne ausgelastet"),
        ("perf.cpu.explanation", "CPU is the time MeowChan’s main process used during the last interval. On 10 logical cores, 20% of total CPU equals two fully occupied cores on average. In one-core mode the same load reads 200%. The equivalent is an average over the interval.", "Die CPU-Anzeige misst die Rechenzeit des MeowChan-Hauptprozesses im letzten Intervall. Bei 10 logischen Kernen entsprechen 20 % der Gesamt-CPU im Mittel zwei voll ausgelasteten Kernen. Bezogen auf einen Kern sind das 200 %. Die Kernäquivalente sind ein Mittelwert über das Intervall."),
        ("perf.explanation.title", "What do these values mean?", "Was bedeuten die Werte?"),
        ("perf.explanation.memory", "RSS is the main process’s memory currently in RAM. The managed heap is memory for objects managed by .NET. Plugin worker memory is shown separately.", "RSS ist der Arbeitsspeicher, den der Hauptprozess gerade im RAM belegt. Der Managed Heap enthält von .NET verwaltete Objekte. Den Speicher der Plugin-Worker siehst du separat."),
        ("perf.explanation.activity", "Disk and verification rates estimate the amount per minute. Active downloads count running jobs. Process threads include threads waiting for work.", "Die Raten für Datenträger und Nachprüfung geben die geschätzte Menge pro Minute an. Aktive Downloads zählen laufende Aufträge. Zu den Prozess-Threads zählen auch Threads, die auf Arbeit warten."),

        ("perf.cpu.title", "Main process CPU", "CPU des Hauptprozesses"),
        ("perf.cpu.caption", "CPU usage", "CPU-Auslastung"),
        ("perf.cpu.peak", "Peak: {0}", "Spitze: {0}"),
        ("perf.windowMaterial.hint", "While window material was active, CPU usage stayed higher during rendering. To compare, set Window material to Off in Settings.", "Bei aktivem Fenster-Material war die CPU-Auslastung während des Renderns anhaltend höher. Wähle zum Vergleich in den Einstellungen unter Fenster-Material die Option „Aus“."),
        ("perf.windowMaterial.help", "With this tab visible, the app compares CPU usage during rendering with quieter periods while window material is active. The app shows a note when CPU usage stays higher during rendering. Your material choice stays active.", "Bei sichtbarem Reiter und aktivem Fenster-Material vergleicht die App die CPU-Auslastung beim Rendern mit ruhigeren Phasen. Bleibt die Auslastung beim Rendern erhöht, erscheint hier ein Hinweis. Das gewählte Material bleibt aktiv."),

        ("perf.memory.title", "Memory (RSS / Managed Heap)", "Speicher (RSS / Managed Heap)"),
        ("perf.memory.rss", "Resident (RSS)", "Arbeitsspeicher (RSS)"),
        ("perf.memory.heap", "Managed heap", "Managed Heap"),
        ("perf.memory.peakRss", "Peak RSS: {0}", "Spitzen-RSS: {0}"),
        ("perf.memory.details", "Live {0} · Committed {1} · LOH\u00A0{2} · GC\u00A0{3}/{4}/{5}", "Live {0} · Reserviert {1} · LOH\u00A0{2} · GC\u00A0{3}/{4}/{5}"),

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
        ("perf.recheck.roundDetail", "Originals verified this session: {0}", "In dieser Sitzung geprüfte Originale: {0}"),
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
