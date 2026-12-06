namespace MeowChan.Desktop.Localization;

// Shared action, filter and badge text for the Q3 presentation packages.
// Q3-A defines no controls or shortcut defaults.
internal static class GalleryDeleteMarkCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("command.gallery.delete-mark.toggle", "Mark / unmark for deletion", "Zum Löschen vormerken / aufheben"),
        ("gallery.deleteMark.badge", "Marked for deletion", "Zum Löschen vorgemerkt"),
        ("gallery.deleteMark.action.mark", "Mark for deletion", "Zum Löschen vormerken"),
        ("gallery.deleteMark.action.unmark", "Remove deletion mark", "Löschvormerkung aufheben"),
        ("gallery.deleteMark.filter.only", "Marked only", "Nur vorgemerkte"),
        ("gallery.deleteMark.noneMarked", "No media are marked for deletion.", "Keine Medien sind zum Löschen vorgemerkt."),
    ];
}
