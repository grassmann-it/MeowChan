namespace MeowChan.Desktop.Localization;

/// <summary>Settings rows for the download target folder check: recheck interval and tracked folder cap.</summary>
internal static class TargetGateLimitsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("budgets.targetGateRecheckSeconds", "Recheck interval for blocked download folders", "Prüfintervall für blockierte Download-Ordner"),
        ("budgets.targetGateRecheckSecondsHint", "How long to wait before a download folder that is full or unavailable is checked again. Default: {0} s; range: {1}–{2} s.", "Wie lange gewartet wird, bis ein voller oder nicht erreichbarer Download-Ordner erneut geprüft wird. Standard: {0} s; Bereich: {1}–{2} s."),
        ("budgets.targetGateMaximumTargets", "Download folders tracked at once", "Gleichzeitig verfolgte Download-Ordner"),
        ("budgets.targetGateMaximumTargetsHint", "How many different download folders are remembered for the free-space check. Default: {0}; range: {1}–{2}.", "Wie viele verschiedene Download-Ordner für die Speicherplatzprüfung gemerkt werden. Standard: {0}; Bereich: {1}–{2}."),
    };
}
