namespace MeowChan.Desktop.Localization;

/// <summary>Settings texts for the intake limits: clipboard check interval, duplicate links after an Add and the reveal time.</summary>
internal static class IntakeLimitsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("budgets.clipboardPollIntervalSeconds", "Clipboard check interval (seconds)", "Abstand der Zwischenablage-Prüfung (Sekunden)"),
        ("budgets.clipboardPollIntervalSecondsHint", "How often MeowChan looks at the clipboard for thread links while clipboard monitoring is on. Lower values react faster; higher values save a little background CPU. Applies as soon as the settings are saved. Default: {0} s. Range: {1}–{2} s.", "Wie oft MeowChan die Zwischenablage auf Thread-Links prüft, solange die Überwachung der Zwischenablage aktiv ist. Niedrigere Werte reagieren schneller; höhere Werte sparen etwas Hintergrund-CPU. Gilt, sobald die Einstellungen gespeichert sind. Standard: {0} s. Bereich: {1}–{2} s."),
        ("budgets.admissionDuplicateLinkLimit", "Maximum \"Show in list\" links for duplicates", "Höchstzahl „In Liste zeigen“-Links für Duplikate"),
        ("budgets.admissionDuplicateLinkLimitHint", "How many \"Show in list\" links are offered after an Add when some of the links were already watched. Further duplicates are still reported in the result, just without a link. Default: {0}. Range: {1}–{2}.", "Wie viele „In Liste zeigen“-Links nach dem Hinzufügen angeboten werden, wenn einige Links bereits beobachtet wurden. Weitere Duplikate werden weiterhin im Ergebnis gemeldet, nur ohne Link. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.admissionRevealMilliseconds", "Highlight time for a newly added watch (ms)", "Hervorhebungsdauer nach dem Hinzufügen (ms)"),
        ("budgets.admissionRevealMillisecondsHint", "How long MeowChan keeps waiting to select and scroll to the row of a newly added watch while the list is still being built. After this time the list is left untouched. Default: {0} ms. Range: {1}–{2} ms.", "Wie lange MeowChan darauf wartet, die Zeile einer neu hinzugefügten Beobachtung auszuwählen und in Sicht zu scrollen, während die Liste noch aufgebaut wird. Danach bleibt die Liste unverändert. Standard: {0} ms. Bereich: {1}–{2} ms.")
    ];
}
