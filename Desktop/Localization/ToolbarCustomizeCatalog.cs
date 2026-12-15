namespace MeowChan.Desktop.Localization;

/// <summary>Texts of the toolbar customization (R15): "Customize toolbar…", its dialog and the names of the bars it offers.</summary>
internal static class ToolbarCustomizeCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("toolbar.customize.menu", "Customize toolbar…", "Leiste anpassen…"),
        ("toolbar.customize.title", "Customize toolbar", "Leiste anpassen"),
        ("toolbar.customize.hint", "Choose which actions appear on the bar and which always sit under More (⋯). As space runs out, actions move under More automatically. Pinned actions keep their place longest.", "Lege fest, welche Aktionen auf der Leiste stehen und welche immer unter „Mehr“ (⋯) liegen. Bei Platzmangel wandern Aktionen automatisch unter „Mehr“. Angeheftete Aktionen bleiben am längsten auf der Leiste."),
        ("toolbar.customize.keys", "Select a row, then press {0}+↑ or {0}+↓ to move it and Space to put it on the bar or under More. You can also drag the handle.", "Zeile wählen, dann {0}+↑ oder {0}+↓ zum Verschieben und Leertaste für „auf der Leiste“ oder „unter Mehr“. Der Griff lässt sich auch ziehen."),
        ("toolbar.customize.onBar", "On the bar", "Auf der Leiste"),
        ("toolbar.customize.pinned", "Pinned", "Angeheftet"),
        ("toolbar.customize.pinnedTip", "Pinned actions are the last to move under More when the window gets narrow.", "Angeheftete Aktionen wandern bei schmalem Fenster als letzte unter „Mehr“."),
        ("toolbar.customize.moveUp", "Move up", "Nach oben"),
        ("toolbar.customize.moveDown", "Move down", "Nach unten"),
        ("toolbar.customize.drag", "Drag to reorder", "Zum Umsortieren ziehen"),
        ("toolbar.customize.labels", "Labels", "Beschriftung"),
        ("toolbar.customize.labelsText", "Default: icon and text when space allows", "Standard: Symbol + Text, wenn Platz ist"),
        ("toolbar.customize.labelsIcons", "Icons only", "Nur Symbole"),
        ("toolbar.customize.labelAuto", "Automatic", "Automatisch"),
        ("toolbar.customize.labelText", "Icon and text", "Symbol + Text"),
        ("toolbar.customize.labelIcon", "Icon only", "Nur Symbol"),
        ("toolbar.customize.labelMenu", "Actions under More always show their text.", "Unter „Mehr“ steht immer der Text."),
        ("toolbar.customize.labelsOff", "Labels are off by default for this toolbar.", "Beschriftungen sind für diese Leiste standardmäßig ausgeschaltet."),
        ("toolbar.customize.showLabels", "Show labels", "Labels anzeigen"),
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
