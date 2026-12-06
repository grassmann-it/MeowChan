namespace MeowChan.Desktop.Localization;

internal static class DownloadsStatusFilterCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("downloads.statusFilter.all", "All", "Alle"),
        ("downloads.statusFilter.active", "Active", "Aktiv"),
        ("downloads.statusFilter.waiting", "Waiting", "Wartend"),
        ("downloads.statusFilter.problems", "Problems", "Probleme"),
        ("downloads.statusFilter.chip", "{0} ({1})", "{0} ({1})"),
        ("downloads.statusFilter.reset", "Show all entries", "Alle Einträge anzeigen")
    ];
}
