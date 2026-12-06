namespace MeowChan.Desktop.Localization;

/// <summary>Worker-budget settings for plugin start failures and the exit drain grace period.</summary>
internal static class PluginLimitsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("budgets.pluginConsecutiveFailedStartLimit", "Failed plugin starts before manual retry", "Fehlgeschlagene Plugin-Starts bis zum manuellen Neuversuch"),
        ("budgets.pluginConsecutiveFailedStartLimitHint", "After this many failed automatic starts in a row, a plugin stops restarting on its own and waits for you to retry. It never exceeds the automatic restart limit. Changes apply after restarting the app. Default: {0}. Range: {1}–{2}.", "Nach so vielen aufeinanderfolgenden fehlgeschlagenen automatischen Starts startet ein Plugin nicht mehr von selbst neu und wartet auf einen manuellen Neuversuch. Das automatische Neustartlimit wird dabei nie überschritten. Änderungen gelten nach einem Neustart der App. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.pluginExitDrainGraceSeconds", "Wait for plugin output after exit", "Wartezeit auf Plugin-Ausgabe nach Beenden"),
        ("budgets.pluginExitDrainGraceSecondsHint", "How long to wait for the remaining output of a plugin process that has already exited before it is treated as failed. Changes apply after restarting the app. Default: {0} s. Range: {1}–{2} s.", "Wie lange auf die restliche Ausgabe eines bereits beendeten Plugin-Prozesses gewartet wird, bevor er als fehlgeschlagen gilt. Änderungen gelten nach einem Neustart der App. Standard: {0} s. Bereich: {1}–{2} s."),
    ];
}
