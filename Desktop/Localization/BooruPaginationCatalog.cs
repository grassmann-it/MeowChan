namespace MeowChan.Desktop.Localization;

internal static class BooruPaginationCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("booru.toolbar.page", "Page {0}", "Seite {0}"),
        ("booru.toolbar.pageShort", "P. {0}", "S. {0}"),
        ("booru.toolbar.postCounter", "{0}/{1}", "{0}/{1}"),
        ("booru.toolbar.changePage", "Change page", "Seite wechseln"),
        ("booru.toolbar.firstPage", "First page", "Erste Seite"),
        ("booru.toolbar.pageOf", "Page {0} of {1}", "Seite {0} von {1}"),
        ("booru.toolbar.pageTotal", "of {0}", "von {0}"),
        ("booru.toolbar.pageOptions", "Page options", "Seitenoptionen"),
        ("booru.toolbar.pageNumberHint", "Type a page number and press Enter", "Seitenzahl eingeben, Enter springt"),
        ("booru.toolbar.loadMorePage", "Load more (next page)", "Weitere laden (nächste Seite)"),
        ("booru.selection.download", "Download {0} selected originals", "{0} ausgewählte Originale herunterladen"),
        ("booru.selection.download.one", "Download {0} selected original", "{0} ausgewähltes Original herunterladen"),
        ("booru.selection.downloadNone", "None of the selected posts can be downloaded", "Keiner der ausgewählten Beiträge kann heruntergeladen werden"),
        ("booru.selection.hidden", "{0} of them hidden by the filter", "davon {0} durch den Filter ausgeblendet"),
        ("booru.pageJump.invalidNumber", "Enter a whole page number.", "Gib eine ganze Seitenzahl ein."),
        ("booru.pageJump.belowMinimum", "Page numbers start at 1.", "Seitenzahlen beginnen bei 1."),
        ("booru.pageJump.current", "Already on page {0}.", "Bereits auf Seite {0}."),
        ("booru.pageJump.aboveMaximum", "Highest available page: {0}.", "Höchste verfügbare Seite: {0}."),
        ("booru.pageJump.unavailable", "Page jump is not available right now.", "Der Seitensprung ist gerade nicht verfügbar."),
    ];
}
