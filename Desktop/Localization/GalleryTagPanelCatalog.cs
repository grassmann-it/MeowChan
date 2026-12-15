namespace MeowChan.Desktop.Localization;

// Texts of the gallery tag panel (PLAN-SCHNELL-TAGGEN §1.1, TP2): the position counter "Medium 4 of 27", the thread tags section that
// Ctrl+T opens, and the undo status that names another medium. The shared surface texts are in QuickTagCatalog (tags.quick.*).
internal static class GalleryTagPanelCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("tags.quick.gallery.position", "Medium {0} of {1}", "Medium {0} von {1}"),
        ("tags.quick.gallery.positionMore", "Medium {0} of at least {1}", "Medium {0} von mindestens {1}"),
        ("tags.quick.gallery.positionShort", "No. {0} / {1}", "Nr. {0} / {1}"),
        ("tags.quick.gallery.positionMoreShort", "No. {0} / {1}+", "Nr. {0} / {1}+"),
        ("tags.quick.status.undoneAddOn", "Undone on {1}: “{0}” taken off again.", "Rückgängig bei {1}: „{0}“ wieder entfernt."),
        ("tags.quick.status.undoneRemoveOn", "Undone on {1}: “{0}” given back.", "Rückgängig bei {1}: „{0}“ wieder zugewiesen."),
        ("tags.quick.thread.heading", "Thread tags ({0})", "Thread-Tags ({0})"),
        ("tags.quick.thread.empty", "This thread has no tags yet. Thread tags mark the thread, not its media files.",
            "Dieser Thread hat noch keine Tags. Thread-Tags markieren den Thread, nicht seine Medien."),
        ("tags.quick.thread.hint", "Thread tags mark the thread, not its media files. Click a tag to remove it.",
            "Thread-Tags markieren den Thread, nicht seine Medien. Ein Klick auf einen Tag entfernt ihn."),
        ("tags.quick.thread.remove", "Remove thread tag {0}", "Thread-Tag {0} entfernen"),
        ("tags.quick.thread.field", "Add a thread tag", "Thread-Tag hinzufügen"),
        ("tags.quick.thread.chips", "Thread tags", "Thread-Tags"),
        ("tags.quick.dock.name", "Thread tags and batch actions", "Thread-Tags und Massenaktionen"),
        ("tags.quick.dock.expand", "Expand thread dock", "Thread-Dock ausklappen"),
        ("tags.quick.dock.collapse", "Collapse thread dock", "Thread-Dock einklappen"),
        ("tags.quick.dock.expanded", "Expanded", "Ausgeklappt"),
        ("tags.quick.dock.collapsed", "Collapsed", "Eingeklappt"),
        ("tags.quick.dock.tags", "{0} tags", "{0} Tags"),
        ("tags.quick.dock.tags.one", "{0} tag", "{0} Tag"),
        ("tags.quick.dock.media", "{0} media", "{0} Medien"),
        ("tags.quick.dock.media.one", "{0} medium", "{0} Medium"),
        ("tags.quick.dock.marked", "{0} marked", "{0} markiert"),
        ("tags.quick.dock.mediaField", "Tags for this media file", "Tags für diese Mediendatei"),
        ("tags.quick.dock.markedMediaField", "Tags for marked media ({0})", "Tags für markierte Medien ({0})"),
        ("tags.quick.dock.mediaEmpty", "No tags yet. Type above or pick a suggestion.", "Noch keine Tags. Tippe oben oder wähle einen Vorschlag."),
        ("tags.quick.dock.threadEmpty", "No thread tags. They label the thread, not its files.", "Keine Thread-Tags. Sie kennzeichnen den Thread, nicht seine Dateien."),
        ("tags.quick.dock.stamp", "Stamp: {0}", "Stempel: {0}"),
        ("tags.quick.dock.stampEmpty", "The stamp is empty.", "Der Stempel ist leer."),
        ("tags.quick.dock.stampResult", "Stamped {0}.", "{0} gestempelt."),
    };
}
