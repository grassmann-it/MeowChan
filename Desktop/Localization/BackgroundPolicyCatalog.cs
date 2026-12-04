namespace MeowChan.Desktop.Localization;

/// <summary>P53-PERF-V3 operating limits: tray host control probe, host recovery, dirty budget and background profile.</summary>
internal static class BackgroundPolicyCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("budgets.trayHostProbeMinutes", "Tray host control check (minutes)", "Kontrollprüfung des Tray-Hosts (Minuten)"),
        ("budgets.trayHostProbeMinutesHint", "Linux only: while the window is in the tray, MeowChan keeps one connection to the desktop's tray service and reacts at once when the panel restarts or disappears. This control check runs in addition for panels that do not report changes. Default: {0} min. Range: {1}–{2} min.", "Nur Linux: Solange das Fenster im Tray liegt, hält MeowChan eine Verbindung zum Tray-Dienst des Desktops und reagiert sofort, wenn das Panel neu startet oder verschwindet. Diese Kontrollprüfung läuft zusätzlich für Panels, die Änderungen nicht melden. Standard: {0} Min. Bereich: {1}–{2} Min."),
        ("budgets.dirtyResourceBudget", "Changed watched threads per refresh", "Geänderte beobachtete Threads je Aktualisierung"),
        ("budgets.dirtyResourceBudgetHint", "How many different watched threads may change between two refreshes of the work list before MeowChan rereads the whole list once. Repeated changes of the same thread count once. Higher values avoid full rereads in large profiles and use a little more memory. Default: {0}. Range: {1}–{2}.", "Wie viele verschiedene beobachtete Threads sich zwischen zwei Aktualisierungen der Arbeitsliste ändern dürfen, bevor MeowChan die ganze Liste einmal neu liest. Wiederholte Änderungen desselben Threads zählen einmal. Höhere Werte vermeiden vollständiges Neulesen in großen Profilen und brauchen etwas mehr Arbeitsspeicher. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.hostRecoverySeconds", "Recovery after server errors (seconds)", "Erholung nach Serverfehlern (Sekunden)"),
        ("budgets.hostRecoverySecondsHint", "After a rate limit or server error, MeowChan sends at most one request per second to that server. Once the server has answered without errors for this long, and never before its own waiting time ends, the normal pace returns even while requests are still waiting. A new error starts the time again. Default: {0} s. Range: {1}–{2} s.", "Nach einer Ratenbegrenzung oder einem Serverfehler sendet MeowChan höchstens eine Anfrage pro Sekunde an diesen Server. Hat der Server so lange fehlerfrei geantwortet, und nie vor Ende seiner eigenen Wartezeit, gilt wieder das normale Tempo, auch wenn noch Anfragen warten. Ein neuer Fehler startet die Zeit erneut. Standard: {0} s. Bereich: {1}–{2} s."),
    ];
}
