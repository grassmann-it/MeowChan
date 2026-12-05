namespace MeowChan.Desktop.Localization;

internal static class ReaderThreadInfoCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("readerThreadInfo.open", "Thread info", "Thread-Info"),
        ("readerThreadInfo.openDay", "Jump to day…", "Zum Datum…"),
        ("readerThreadInfo.days", "Jump to day ({0})", "Zum Datum springen ({0})"),
        ("readerThreadInfo.day", "{0} · Posts: {1}", "{0} · Beiträge: {1}"),
        ("readerThreadInfo.undated", "Unknown date", "Unbekanntes Datum"),
        ("readerThreadInfo.onePostDay", "{0} · 1 post", "{0} · 1 Beitrag"),
        ("readerThreadInfo.media", "Media ({0})", "Medien ({0})"),
        ("readerThreadInfo.images", "Images ({0})", "Bilder ({0})"),
        ("readerThreadInfo.videos", "Videos ({0})", "Videos ({0})"),
        ("readerThreadInfo.links", "External links ({0})", "Externe Links ({0})"),
        ("readerThreadInfo.domains", "Domains", "Domains"),
        ("readerThreadInfo.allDomains", "All domains", "Alle Domains"),
        ("readerThreadInfo.origin", "{0} · Post {1}", "{0} · Beitrag {1}"),
        ("readerThreadInfo.jump", "Go to post", "Zum Beitrag"),
        ("readerThreadInfo.loading", "Reading thread…", "Thread wird gelesen…"),
        ("readerThreadInfo.empty", "No visible entries.", "Keine sichtbaren Einträge."),
        ("readerThreadInfo.failed", "Thread info could not be loaded.", "Thread-Info konnte nicht geladen werden.")
    };
}
