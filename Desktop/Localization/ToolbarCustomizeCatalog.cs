namespace MeowChan.Desktop.Localization;

/// <summary>Texts of the toolbar customization (R15): "Customize toolbar…", its dialog and the names of the bars it offers.</summary>
internal static class ToolbarCustomizeCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("toolbar.customize.menu", "Customize toolbar…", "Leiste anpassen…"),
        ("toolbar.customize.title", "Customize toolbar", "Leiste anpassen"),
        ("toolbar.customize.hint", "Choose which actions stand on the bar and which always sit under More (⋯). When the window is narrow, actions move under More on their own, from the bottom of this list upward; pinned actions go last.", "Lege fest, welche Aktionen auf der Leiste stehen und welche immer unter „Mehr“ (⋯) liegen. Bei schmalem Fenster wandern Aktionen von unten nach oben in dieser Liste selbstständig unter „Mehr“; angeheftete zuletzt."),
        ("toolbar.customize.keys", "Select a row, then press {0}+↑ or {0}+↓ to move it and Space to put it on the bar or under More. You can also drag the handle.", "Zeile wählen, dann {0}+↑ oder {0}+↓ zum Verschieben und Leertaste für „auf der Leiste“ oder „unter Mehr“. Der Griff lässt sich auch ziehen."),
        ("toolbar.customize.onBar", "On the bar", "Auf der Leiste"),
        ("toolbar.customize.pinned", "Pinned", "Angeheftet"),
        ("toolbar.customize.pinnedTip", "Pinned actions are the last to move under More when the window gets narrow.", "Angeheftete Aktionen wandern bei schmalem Fenster als letzte unter „Mehr“."),
        ("toolbar.customize.moveUp", "Move up", "Nach oben"),
        ("toolbar.customize.moveDown", "Move down", "Nach unten"),
        ("toolbar.customize.drag", "Drag to reorder", "Zum Umsortieren ziehen"),
        ("toolbar.customize.labels", "Labels", "Beschriftung"),
        ("toolbar.customize.labelsText", "Icons and text", "Icons und Text"),
        ("toolbar.customize.labelsIcons", "Icons only", "Nur Icons"),
        ("toolbar.customize.reset", "Restore defaults", "Standard wiederherstellen"),
        ("toolbar.customize.done", "Done", "Fertig"),
        ("toolbar.customize.cancel", "Cancel", "Abbrechen"),
        ("toolbar.customize.empty", "This bar has no actions you can change.", "Diese Leiste hat keine Aktionen, die du ändern kannst."),
        ("toolbar.customize.menuReset", "Restore toolbar defaults", "Leisten-Standard wiederherstellen"),
        ("toolbar.name.ReaderToolbar", "Reader toolbar", "Reader-Leiste"),
        ("toolbar.name.ReaderMediaTools", "Reader media filters", "Reader-Medienfilter"),
        ("toolbar.name.ReaderMediaActions", "Reader media actions", "Reader-Medienaktionen"),
        ("toolbar.name.ArchiveResultActions", "Archive results toolbar", "Archiv-Ergebnisleiste"),
        ("toolbar.name.ArchiveHeaderActions", "Archive header", "Archiv-Kopfleiste"),
        ("toolbar.name.WorkspaceListActions", "Downloads toolbar", "Downloads-Leiste"),
        ("toolbar.name.MediaToolbar", "Media library header", "Medienbibliothek-Kopf"),
        ("toolbar.name.GalleryToolbar", "Gallery toolbar", "Galerie-Leiste"),
    };
}
