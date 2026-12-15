namespace MeowChan.Desktop.Localization;

internal static class DownloadsEarlyCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("downloads.early.scope", "Searching loaded entries ({0}). Full search follows.", "Suche in den geladenen Einträgen ({0}). Die vollständige Suche folgt."),
        ("downloads.early.snapshotStatus", "Status as of {0}. Verification in progress.", "Stand vom {0}. Wird abgeglichen."),
        ("downloads.early.gone", "The selected entry is no longer available.", "Der ausgewählte Eintrag ist nicht mehr verfügbar."),
        ("downloads.early.awaiting", "Available when downloads are ready.", "Verfügbar, sobald die Downloads bereit sind."),
        ("downloads.early.pausePending", "Pause requested", "Pause angefordert"),
        ("downloads.early.pauseUnconfirmed", "Downloads are paused for this session. The pause could not be saved for the next start.", "Die Downloads sind für diese Sitzung pausiert. Die Pause konnte für den nächsten Start nicht gespeichert werden."),
        ("downloads.early.paused", "Paused", "Pausiert"),
    ];

    internal static string T(string key, params object?[] arguments)
    {
        string fullKey = "downloads.early." + key;
        string localized = Texts.T(fullKey, arguments);
        if (localized != fullKey) return localized;
        foreach (var entry in Entries)
            if (entry.Key == fullKey)
                return string.Format(Texts.Culture, Texts.Language == "de" ? entry.German : entry.English, arguments);
        return fullKey;
    }
}
