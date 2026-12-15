namespace MeowChan.Desktop.Localization;

/// <summary>UIX-11: texts of the unified page header (title room beside the page actions).</summary>
internal static class PageHeaderCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("interface.pageHeaderTitleMinWidth", "Page header: title width", "Seitenkopf: Titelbreite"),
        ("interface.pageHeaderTitleMinWidthHint", "Least width kept for the page title beside the page actions before the actions move under it (Archive, Media, Plugins, Status). Default: {0}. Range: {1}–{2}.", "Mindestbreite des Seitentitels neben den Seitenaktionen, bevor die Aktionen darunter rutschen (Archiv, Medien, Plugins, Status). Standard: {0}. Bereich: {1}–{2}."),
    ];
}
