namespace MeowChan.Desktop.Localization;

internal static class WarmstartCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("warmstart.cacheLimit", "Warm-start files", "Warmstart-Dateien"),
        ("warmstart.cacheLimitHint", "Disk space per profile. Default {0} MiB. Range {1}–{2} MiB. Set to 0 to clear and disable the cache.", "Speicherplatz je Profil. Standard {0} MiB. Bereich {1}–{2} MiB. Mit 0 wird der Cache geleert und deaktiviert."),
        ("warmstart.sectionLimit", "Warm-start data per page", "Warmstart-Ausschnitt je Seite"),
        ("warmstart.sectionLimitHint", "Maximum size of the saved data for one page. Default {0} KiB. Range {1}–{2} KiB.", "Maximale Größe der gespeicherten Daten einer Seite. Standard {0} KiB. Bereich {1}–{2} KiB."),
        ("warmstart.memoryLimit", "Warm-start models in memory", "Warmstart-Modelle im Arbeitsspeicher"),
        ("warmstart.memoryLimitHint", "Memory for warm-start models per profile. Default {0} MiB. Range {1}–{2} MiB.", "Arbeitsspeicher für Warmstart-Modelle je Profil. Standard {0} MiB. Bereich {1}–{2} MiB."),
    ];
}
