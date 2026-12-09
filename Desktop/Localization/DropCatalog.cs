namespace MeowChan.Desktop.Localization;

internal static class DropCatalog
{
    public static readonly (string Key, string English, string German)[] Entries =
    {
        ("drop.links.title", "Drop thread links to download", "Thread-Links zum Herunterladen hier ablegen"),
        ("drop.links.detail", "They are added exactly like links typed into the URL field.", "Sie werden genauso hinzugefügt wie Links, die ins URL-Feld eingegeben werden."),
        ("drop.files.title", "Drop to import {0} files or folders", "Loslassen, um {0} Dateien oder Ordner zu importieren"),
        ("drop.files.detail", "They are copied into your media library; the originals stay where they are.", "Sie werden in deine Medienverwaltung kopiert; die Originale bleiben, wo sie sind."),
        ("drop.files.unreadable", "The dropped files have no local path. Choose them with Import files… instead.", "Die abgelegten Dateien haben keinen lokalen Pfad. Wähle sie stattdessen über „Dateien importieren…“."),
        ("drop.empty.title", "Nothing to add", "Nichts zum Hinzufügen"),
        ("drop.empty.detail", "Drop thread or board links as text.", "Thread- oder Board-Links als Text ablegen."),
        ("drop.files.limit", "Drop files or folders (maximum per drop: {0}).", "Dateien oder Ordner ablegen (Höchstzahl pro Vorgang: {0})."),
        ("drop.files.settingsHint", "The same limit applies to files and folders dropped at once.", "Dasselbe Limit gilt für Dateien und Ordner, die du auf einmal ablegst."),
        ("drop.album.target", "Drop here to choose an album", "Hier ablegen, um ein Album zu wählen"),
        ("drop.album.mediaHint", "Hold Shift and drag a tile to choose an album or check it in a collection. Drag without Shift to copy the original out of the app.", "Ziehe eine Kachel mit gedrückter Umschalttaste, um ein Album zu wählen oder sie in einer Sammlung zu prüfen. Ziehe ohne Umschalttaste, um das Original aus der App zu kopieren."),
        ("drop.album.galleryHint", "Click or drag this button to choose an album for this file.", "Klicke oder ziehe diese Schaltfläche, um ein Album für diese Datei zu wählen."),
        ("drop.collection.check", "Check in a collection…", "In Sammlung prüfen…"),
        ("drop.collection.target", "Drop to check in a collection", "Ablegen, um in einer Sammlung zu prüfen"),
        ("drop.collection.galleryHint", "Click or drag this button to check whether this file matches a collection.", "Klicke oder ziehe diese Schaltfläche, um zu prüfen, ob diese Datei zu einer Sammlung passt."),
        ("drop.collection.scope", "Only the media you checked", "Nur geprüfte Medien"),
        ("drop.collection.clearScope", "Remove the checked-media filter before saving a collection.", "Entferne vor dem Speichern der Sammlung den Filter für geprüfte Medien."),
        ("drop.collection.empty", "Save a collection from the media library first.", "Speichere zuerst eine Sammlung in der Medienbibliothek.")
    };
}
