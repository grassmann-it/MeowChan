namespace MeowChan.Desktop.Localization;

/// <summary>Texts for the dialog page size limits (Settings › Storage & limits › Archive & media index): rows per page of the
/// file-name search, the SHA-256 media hash search and the media conflicts list.</summary>
internal static class DialogPageLimitsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("budgets.filenameSearchPageSize", "File name search: rows per page", "Dateinamenssuche: Zeilen pro Seite"),
        ("budgets.filenameSearchPageSizeHint", "How many original-name hits the archive file-name search shows at once before paging. Larger pages need more memory while scrolling. Default: {0}. Range: {1}–{2}.",
            "Wie viele Treffer für Originalnamen die Archiv-Dateinamenssuche auf einmal zeigt, bevor geblättert wird. Größere Seiten brauchen beim Blättern mehr Speicher. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.mediaHashSearchPageSize", "Media hash search: rows per page", "Medien-Hash-Suche: Zeilen pro Seite"),
        ("budgets.mediaHashSearchPageSizeHint", "Rows the SHA-256 media hash search shows at once before paging. Default: {0}. Range: {1}–{2}.",
            "Zeilen, die die SHA-256-Medien-Hash-Suche auf einmal zeigt, bevor geblättert wird. Standard: {0}. Bereich: {1}–{2}."),
        ("budgets.mediaConflictsPageSize", "Media alternatives: entries per page", "Medienalternativen: Einträge pro Seite"),
        ("budgets.mediaConflictsPageSizeHint", "How many recorded media alternatives (conflicts) the dialog loads per page. Larger pages load more rows at once. Default: {0}. Range: {1}–{2}.",
            "Wie viele gespeicherte Medienalternativen (Konflikte) der Dialog je Seite lädt. Größere Seiten laden mehr Zeilen auf einmal. Standard: {0}. Bereich: {1}–{2}."),
    ];
}
