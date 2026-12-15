namespace MeowChan.Desktop.Localization;

/// <summary>
/// Texts of the statistics settings (block "Statistics" on the Behavior page): label and hint of each row, the units and
/// the reason shown while a row is unavailable. English and German are built in; Spanish, French and Russian are in the
/// bundled packs. Every limit's hint states its range.
/// </summary>
internal static class IoStatsSettingsTexts
{
    internal static string TrayTooltipHint(bool isLinux) =>
        Texts.T(isLinux ? "stats.settings.trayTooltipLinuxHint" : "stats.settings.trayTooltipHint");

    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("stats.settings.title", "Statistics", "Statistik"),
        ("stats.settings.intro", "MeowChan counts the network and disk traffic of its own media (downloads, imports, integrity reads) itself. Thumbnails and archive files are not counted. Everything stays in your profile on this computer.", "MeowChan zählt den Netzwerk- und Datenträgerverkehr seiner eigenen Medien (Downloads, Importe, Prüf-Lesevorgänge) selbst. Vorschaubilder und Archivdateien werden nicht mitgezählt. Alles bleibt in deinem Profil auf diesem Rechner."),
        ("stats.settings.sampleInterval", "Statistics update interval", "Aktualisierungstakt der Statistik"),
        ("stats.settings.sampleIntervalHint", "How often the network and disk counters are read for graph history, even while the window is hidden. A shorter interval makes the graph react faster and uses slightly more processor time; 1000 is one reading per second. Allowed: {0} to {1} milliseconds.", "Wie oft die Netzwerk- und Datenträgerzähler für die Diagrammhistorie gelesen werden, auch bei verstecktem Fenster. Ein kürzerer Takt lässt den Verlauf schneller reagieren und braucht etwas mehr Rechenzeit; 1000 ist eine Messung pro Sekunde. Erlaubt: {0} bis {1} Millisekunden."),
        ("stats.settings.historySamples", "Graph length", "Länge des Verlaufs"),
        ("stats.settings.historySamplesHint", "How many readings the graph keeps, which is also its width. The time span shown is this number times the update interval above (120 readings at 1000 milliseconds are 2 minutes). Lowering it drops only the oldest readings; the newest stay. Allowed: {0} to {1} readings.", "Wie viele Messwerte der Verlauf behält; das ist auch seine Breite. Die gezeigte Zeitspanne ist diese Zahl mal der Aktualisierungstakt oben (120 Messwerte bei 1000 Millisekunden sind 2 Minuten). Wird sie verkleinert, entfallen nur die ältesten Werte, die neuesten bleiben. Erlaubt: {0} bis {1} Messwerte."),
        ("stats.settings.backgroundInterval", "Update interval in the tray", "Aktualisierungstakt im Infobereich"),
        ("stats.settings.backgroundIntervalHint", "How often the tray tooltip updates while the window is hidden, the header graph is off, and downloads are active. An enabled header graph keeps the statistics update interval. Allowed: {0} to {1} milliseconds.", "Wie oft der Tooltip im Infobereich aktualisiert wird, wenn das Fenster versteckt, das Diagramm in der Titelleiste ausgeschaltet und Downloads aktiv sind. Bei eingeschaltetem Diagramm gilt der Aktualisierungstakt der Statistik. Erlaubt: {0} bis {1} Millisekunden."),
        ("stats.settings.trayTooltip", "Show statistics in the tray tooltip", "Statistik im Tooltip des Infobereichs zeigen"),
        ("stats.settings.trayTooltipHint", "The tooltip of the tray icon shows the current rates and the number of running downloads. It is only refreshed while downloads are running.", "Der Tooltip des Infobereich-Symbols zeigt die aktuellen Raten und die Zahl der laufenden Downloads. Er wird nur aktualisiert, solange Downloads laufen."),
        ("stats.settings.trayTooltipLinuxHint", "On Linux, see the current rates and the number of running downloads in the title bar or under Status › Statistics.", "Unter Linux findest du die aktuellen Raten und die Zahl der laufenden Downloads in der Titelleiste oder unter Status › Statistik."),
        ("stats.settings.trayMenu", "Show statistics in the tray menu", "Statistik im Menü des Infobereichs zeigen"),
        ("stats.settings.trayMenuHint", "On Linux, the “Statistics” menu entry opens Status › Statistics. On Windows and macOS, three lines show download activity, totals and available network and disk rates. Windows updates the values while the menu is open. macOS loads the values when the menu opens and keeps them fixed until it closes. Each line opens the same page.", "Unter Linux öffnet der Menüeintrag „Statistik“ die Seite Status › Statistik. Unter Windows und macOS zeigen drei Zeilen den Downloadstatus, Summen und verfügbare Netzwerk- und Datenträgerraten. Windows aktualisiert die Werte, solange das Menü geöffnet ist. macOS lädt die Werte beim Öffnen des Menüs und zeigt sie bis zum Schließen unverändert an. Jede Zeile öffnet dieselbe Seite."),
        ("stats.settings.persist", "Keep statistics on this computer", "Statistik auf diesem Rechner speichern"),
        ("stats.settings.persistHint", "Keeps the daily totals in your profile (io-stats.json), so “today” and the longer totals survive a restart. When this is off, the totals exist only until you close MeowChan; an existing file stays untouched.", "Behält die Tagessummen in deinem Profil (io-stats.json), damit „Heute“ und die längeren Summen einen Neustart überstehen. Ist das ausgeschaltet, gelten die Summen nur, bis du MeowChan schließt; eine vorhandene Datei bleibt unangetastet."),
        ("stats.settings.retentionDays", "Days of statistics kept", "Aufbewahrte Tage der Statistik"),
        ("stats.settings.retentionDaysHint", "How many days of totals are kept, today included. Older days are dropped when the statistics load and at midnight. Allowed: {0} to {1} days.", "Wie viele Tage an Summen aufbewahrt werden, heute eingeschlossen. Ältere Tage entfallen beim Laden der Statistik und um Mitternacht. Erlaubt: {0} bis {1} Tage."),
        ("stats.settings.persistInterval", "Statistics saving interval", "Speicherintervall der Statistik"),
        ("stats.settings.persistIntervalHint", "How often changed totals are written to disk, in minutes. They are also written when you close MeowChan. Nothing is written while nothing has changed. Allowed: {0} to {1} minutes.", "Wie oft geänderte Summen auf den Datenträger geschrieben werden, in Minuten. Sie werden auch beim Schließen von MeowChan geschrieben. Solange sich nichts geändert hat, wird nichts geschrieben. Erlaubt: {0} bis {1} Minuten."),
        ("stats.settings.maxSources", "Most sources in the statistics", "Höchstzahl der Quellen in der Statistik"),
        ("stats.settings.maxSourcesHint", "How many sources get their own row in the statistics and in each saved day. Further sources are added up in one row called Other. Allowed: {0} to {1} sources.", "Wie viele Quellen eine eigene Zeile in der Statistik und in jedem gespeicherten Tag bekommen. Weitere Quellen werden in einer Zeile „Sonstige“ zusammengezählt. Erlaubt: {0} bis {1} Quellen."),
        ("stats.settings.errorHistory", "Request error history", "Verlauf der Anfragefehler"),
        ("stats.settings.errorHistoryHint", "How many recent request errors to keep in memory for Diagnostics. Range {0}–{1}.", "Anzahl der letzten Anfragefehler, die für die Diagnose im Speicher bleiben. Bereich {0}–{1}."),
        ("stats.settings.unitErrors", "Errors", "Fehler"),
        ("stats.settings.unitMs", "milliseconds", "Millisekunden"),
        ("stats.settings.unitDays", "days", "Tage"),
        ("stats.settings.unitReadings", "readings", "Messwerte"),
        ("stats.settings.unitSources", "sources", "Quellen"),
        ("stats.settings.needsOption", "Not available while “{0}” is turned off.", "Nicht verfügbar, solange „{0}“ ausgeschaltet ist."),
    ];
}
