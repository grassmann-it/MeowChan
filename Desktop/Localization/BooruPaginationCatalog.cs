namespace MeowChan.Desktop.Localization;

internal static class BooruPaginationCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("booru.toolbar.page", "Page {0}", "Seite {0}"),
        ("booru.toolbar.postPage", "Post {0}/{1} · Page {2}", "Beitrag {0}/{1} · Seite {2}"),
        ("booru.toolbar.postPageShort", "{0}/{1} · P. {2}", "{0}/{1} · S. {2}"),
        ("booru.toolbar.changePage", "Change page", "Seite wechseln"),
        ("booru.selection.download", "Download {0} selected originals", "{0} ausgewählte Originale herunterladen"),
        ("booru.selection.download.one", "Download {0} selected original", "{0} ausgewähltes Original herunterladen"),
        ("booru.selection.downloadNone", "None of the selected posts can be downloaded", "Keiner der ausgewählten Beiträge kann heruntergeladen werden"),
        ("booru.selection.hidden", "{0} of them hidden by the filter", "davon {0} durch den Filter ausgeblendet"),
        ("booru.pageJump.range", "Enter a page number from 1 to {0}.", "Gib eine Seitenzahl von 1 bis {0} ein."),
        ("booru.pageJump.belowMinimum", "Page numbers start at 1 (highest available page: {0}).", "Seitenzahlen beginnen bei 1 (höchste verfügbare Seite: {0})."),
        ("booru.pageJump.current", "Already on page {0}.", "Bereits auf Seite {0}."),
        ("booru.pageJump.aboveMaximum", "Highest available page: {0}.", "Höchste verfügbare Seite: {0}."),
        ("booru.pageJump.unavailable", "Page jump is not available right now.", "Der Seitensprung ist gerade nicht verfügbar."),
    ];
}
