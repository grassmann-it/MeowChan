namespace MeowChan.Desktop.Localization;

/// <summary>Texts for configurable archive list page size and reader thread-find limits.</summary>
internal static class ArchiveLimitsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("budgets.archivePageSize", "Archive list: threads per page", "Archivliste: Threads pro Seite"),
        ("budgets.archivePageSizeHint", "Number of threads loaded per page in the archive results list. Default: {0}. Range: {1}–{2}.", "Anzahl der pro Seite geladenen Threads in der Archiv-Ergebnisliste. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.readerFindMaxPosts", "Reader find: maximum posts scanned", "Reader-Suche: maximale geprüfte Posts"),
        ("budgets.readerFindMaxPostsHint", "Maximum number of visible posts scanned by Find in thread before stopping. Default: {0}. Range: {1}–{2}.", "Höchstzahl sichtbarer Posts, die „Im Thread suchen“ prüft, bevor die Suche anhält. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.readerFindMaxHits", "Reader find: maximum hits", "Reader-Suche: maximale Treffer"),
        ("budgets.readerFindMaxHitsHint", "Maximum number of matches collected by Find in thread before stopping. Default: {0}. Range: {1}–{2}.", "Höchstzahl gesammelter Treffer bei „Im Thread suchen“, bevor die Suche anhält. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.readerFindMaxTextMiB", "Reader find: maximum text scanned (MiB)", "Reader-Suche: maximale Textmenge (MiB)"),
        ("budgets.readerFindMaxTextMiBHint", "Maximum UTF-16 text budget scanned by Find in thread per search. Default: {0} MiB. Range: {1}–{2} MiB.", "Maximales UTF-16-Textbudget für „Im Thread suchen“ pro Suche. Standard: {0} MiB. Bereich: {1}–{2} MiB."),
    ];
}
