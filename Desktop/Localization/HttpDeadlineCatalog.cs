namespace MeowChan.Desktop.Localization;

internal static class HttpDeadlineCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("budgets.httpHeaderDeadline", "HTTP response header deadline",
            "Frist für HTTP-Antwortheader"),
        ("budgets.httpHeaderDeadlineHint", "Limits how long each attempt waits for response headers after it is sent. Default: {0} s. Range: {1}–{2} s.",
            "Begrenzt bei jedem Versuch die Wartezeit vom Senden der Anfrage bis zu den Antwortheadern. Standard: {0} s. Bereich: {1}–{2} s."),
        ("budgets.httpOverallDeadline", "Overall HTTP deadline",
            "HTTP-Gesamtfrist"),
        ("budgets.httpOverallDeadlineHint", "Limits the network and cooldown budget, including retries and original-media redirects, but excludes normal initial queuing. The same limit applies separately when reading legacy JSON bodies, not to the total duration of media downloads. Default: {0} s. Range: {1}–{2} s.",
            "Begrenzt die Zeit für Netzwerk und Abkühlpausen einschließlich Wiederholungen und Weiterleitungen für Originalmedien. Die normale Wartezeit vor dem ersten Versuch zählt nicht. Dieselbe Frist gilt separat beim Lesen älterer JSON-Antworten, nicht für die Gesamtdauer von Mediendownloads. Standard: {0} s. Bereich: {1}–{2} s."),
        ("budgets.httpBodyIdleDeadline", "HTTP body idle deadline",
            "Leerlauffrist für den HTTP-Antwortinhalt"),
        ("budgets.httpBodyIdleDeadlineHint", "Limits the wait for the response body to become available or for more data during media downloads and legacy JSON reads. Default: {0} s. Range: {1}–{2} s.",
            "Begrenzt bei Mediendownloads und älteren JSON-Antworten die Wartezeit auf den Antwortinhalt oder auf weitere Daten. Standard: {0} s. Bereich: {1}–{2} s."),
    ];
}
