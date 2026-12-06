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
        ("gallery.deleteMark.filter.hint", "Show only media marked for deletion for review or unmarking.", "Nur zum Löschen vorgemerkte Medien zum Prüfen oder Aufheben anzeigen."),
        ("gallery.deleteMark.noneMarked", "No media are marked for deletion.", "Keine Medien sind zum Löschen vorgemerkt."),
        ("gallery.deleteMark.action.markTarget", "Mark \"{0}\" for deletion (review later; file stays saved)", "„{0}“ zum Löschen vormerken (später prüfen; Datei bleibt gespeichert)"),
        ("gallery.deleteMark.action.unmarkTarget", "Remove deletion mark from \"{0}\"", "Löschvormerkung für „{0}“ aufheben"),
        ("gallery.deleteMark.error.unavailable", "Deletion marks could not be loaded. Nothing is shown.", "Die Löschvormerkungen konnten nicht geladen werden. Es wird nichts angezeigt."),
        ("gallery.deleteMark.error.save", "The deletion mark could not be saved: {0}", "Die Löschvormerkung konnte nicht gespeichert werden: {0}"),
        ("gallery.deleteMark.error.reason.invalid", "the stored deletion marks are unreadable or unsupported", "die gespeicherten Löschvormerkungen sind unlesbar oder nicht unterstützt"),
        ("gallery.deleteMark.error.reason.io", "the profile folder could not be written", "der Profilordner konnte nicht beschrieben werden"),
        ("gallery.deleteMark.error.reason.other", "the profile is busy or not available", "das Profil ist beschäftigt oder nicht verfügbar"),
        ("limit.deletionMarkEntries", "The deletion mark limit of {0} is reached. Raise \"{1}\" in {2}; existing marks stay and unmarking still works.", "Die Grenze von {0} Löschvormerkungen ist erreicht. Erhöhen Sie „{1}“ unter {2}; vorhandene Vormerkungen bleiben und das Aufheben funktioniert weiterhin."),
        ("limit.deletionMarkFile", "The deletion marks file reached its size limit of {0}. Raise \"{1}\" in {2}; unmarking still works.", "Die Datei der Löschvormerkungen hat ihre Größengrenze von {0} erreicht. Erhöhen Sie „{1}“ unter {2}; das Aufheben funktioniert weiterhin."),
    ];
}
