namespace MeowChan.Desktop.Localization;

/// <summary>
/// Texts of the gallery and media quick wins: the plate for a file without a viewer, copy path, the post menu copies,
/// the live-follow reasons, the favorite loading tip and the slideshow duration. Registered in BuiltInCatalog;
/// es/fr/ru are machine translations that no human has proofread.
/// </summary>
internal static class GalleryActionsCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("existingMediaTrash.action", "Move to recycle bin", "In den Papierkorb verschieben"),
        ("existingMediaTrash.previewWithSize", "Move this file from its current path into a private folder under {2}?\n\nOriginal: {0}\nSize: {1}\nSHA-256: {4}\n\nRecorded references:\n{3}", "Diese Datei vom bisherigen Pfad in einen privaten Ordner unter {2} verschieben?\n\nOriginal: {0}\nGröße: {1}\nSHA-256: {4}\n\nErfasste Verweise:\n{3}"),
        ("existingMediaTrash.shared", "Another recorded occurrence also uses this file. It will stay at its current path.", "Eine weitere erfasste Fundstelle verwendet diese Datei. Sie bleibt am bisherigen Pfad."),
        ("existingMediaTrash.parked", "The file was moved to the recycle bin.", "Die Datei wurde in den Papierkorb verschoben."),
        ("existingMediaTrash.failed", "The file operation could not be completed. {0}", "Der Dateivorgang konnte nicht abgeschlossen werden. {0}"),
        ("gallery.fileOnly.body", "This file ({0}, {1}) has no built-in viewer.", "Diese Datei ({0}, {1}) hat keinen eingebauten Viewer."),
        ("gallery.fileOnly.type", "{0} file", "{0}-Datei"),
        ("gallery.fileOnly.typeUnknown", "file", "Datei"),
        ("gallery.fileOnly.blocked", "This file type could run as a program, so it is not opened from here. Show it in its folder instead.", "Dieser Dateityp könnte als Programm laufen und wird deshalb nicht von hier geöffnet. Stattdessen im Ordner anzeigen."),
        ("gallery.fileOnly.missing", "The saved file is not on disk any more.", "Die gespeicherte Datei liegt nicht mehr auf dem Datenträger."),
        ("gallery.actionFailed", "The action could not be carried out. Nothing was changed. Try again; details: {0}", "Die Aktion konnte nicht ausgeführt werden. Es wurde nichts geändert. Erneut versuchen; Details: {0}"),
        ("media.copyPath.done", "Path copied", "Pfad kopiert"),
        ("media.copyPath.failed", "The path could not be copied to the clipboard.", "Der Pfad konnte nicht in die Zwischenablage kopiert werden."),
        ("post.copy.textDone", "Post text copied", "Post-Text kopiert"),
        ("post.copy.selection", "Copy", "Kopieren"),
        ("post.copy.selectionDone", "Selection copied", "Auswahl kopiert"),
        ("post.copy.numberDone", "Post number copied", "Post-Nummer kopiert"),
        ("post.copy.linkDone", "Post link copied", "Post-Link kopiert"),
        ("post.copy.failed", "Could not copy to the clipboard.", "Konnte nicht in die Zwischenablage kopieren."),
        ("archive.threadFavorite.loading", "Thread favorite status is loading…", "Favoritenstatus wird geladen…"),
        ("archive.favoriteLoading", "Checking for a saved copy…", "Gespeicherte Kopie wird gesucht…"),
        ("archive.favoritesUnreadable", "Favorites are unavailable: the favorites file could not be read. Nothing was changed. Details are in Diagnostics.", "Favoriten sind nicht verfügbar: Die Favoritendatei konnte nicht gelesen werden. Es wurde nichts geändert. Einzelheiten stehen in der Diagnose."),
        ("favorites.unreadable.notice", "The favorites file could not be read, so favorites are unavailable. The file was left untouched. Details: {0}", "Die Favoritendatei konnte nicht gelesen werden, daher sind Favoriten nicht verfügbar. Die Datei wurde nicht verändert. Einzelheiten: {0}"),
        ("reader.live.reason.notWatched", "Not possible: this thread is not being watched.", "Nicht möglich: Dieser Thread wird nicht beobachtet."),
        ("reader.live.reason.captureOff", "Not possible: post capture is off for this thread.", "Nicht möglich: Die Post-Erfassung ist für diesen Thread aus."),
        ("reader.live.reason.sourceArchived", "Not possible: this thread is archived at its source.", "Nicht möglich: Der Thread ist am Ursprung archiviert."),
        ("reader.live.reason.sourceGone", "Not possible: this thread is no longer available at its source.", "Nicht möglich: Der Thread ist am Ursprung nicht mehr vorhanden."),
        ("gallery.slideshow.seconds", "{0} s", "{0} s"),
        ("gallery.slideshow.secondsLabel", "Seconds per image in the slideshow", "Sekunden pro Bild in der Diashow"),
        ("gallery.video.timeMarks.open", "Time marks…", "Zeitmarken…"),
        ("gallery.video.timeMarks.title", "Video time marks", "Video-Zeitmarken"),
        ("gallery.video.timeMarks.list", "Saved time marks", "Gespeicherte Zeitmarken"),
        ("gallery.video.timeMarks.empty", "No time marks yet", "Noch keine Zeitmarken"),
        ("gallery.video.timeMarks.name", "Name", "Name"),
        ("gallery.video.timeMarks.fraction", ".{0}", ",{0}"),
        ("gallery.video.timeMarks.addAt", "Add mark at {0}", "Marke bei {0} setzen"),
        ("gallery.video.timeMarks.pause", "Pause the video at the point you want to mark.", "Pausiere das Video an der Stelle, die du markieren möchtest."),
        ("gallery.video.timeMarks.jump", "Jump to mark", "Zur Marke springen"),
        ("gallery.video.timeMarks.remove", "Remove mark", "Marke entfernen"),
        ("gallery.video.timeMarks.readError", "Could not load time marks.", "Zeitmarken konnten nicht geladen werden."),
        ("gallery.video.timeMarks.writeError", "Could not save the change.", "Die Änderung konnte nicht gespeichert werden."),
        // G1: the gallery's mode switch "View | Tag" (tagging is a mode of the gallery) and what the screen reader hears when it changes.
        ("gallery.mode.name", "Gallery mode", "Galeriemodus"),
        ("gallery.mode.view", "View", "Ansehen"),
        ("gallery.mode.tag", "Tag", "Taggen"),
        ("gallery.mode.announce.tag", "Tag mode: favorite, rating and tags are in the tag panel.", "Modus Taggen: Favorit, Bewertung und Tags stehen im Tag-Panel."),
        ("gallery.mode.announce.view", "View mode.", "Modus Ansehen."),
        // Q1-L: the tag panel can be collapsed without leaving Tag mode; this is the way back to the input.
        ("gallery.mode.announce.tagClosed", "Tag mode: the tag panel is closed. Open the tag input to continue tagging.", "Modus Taggen: Das Tag-Panel ist geschlossen. Öffne die Tag-Eingabe, um weiter zu taggen."),
        ("gallery.tagInput.open", "Tag input", "Tag-Eingabe"),
        ("gallery.toolbar.label.info", "Info", "Info"),
        ("gallery.toolbar.label.edit", "Edit", "Bearbeiten"),
        ("gallery.toolbar.label.help", "Help", "Hilfe"),
        ("gallery.overflow.label", "More gallery actions", "Weitere Galerieaktionen"),
        ("gallery.fitLimit", "Limit enlargement", "Vergrößerung begrenzen"),
        ("gallery.fitLimit.help", "Limit automatic enlargement in Fit, Fit to width and Fit to height.", "Begrenzt die automatische Vergrößerung beim Einpassen sowie beim Anpassen an Breite oder Höhe."),
        ("gallery.fitMode.position", "Scroll position {0}", "Scrollposition {0}"),
        ("gallery.background.black", "Black", "Schwarz"),
        ("gallery.background.theme", "Theme", "Design"),
        ("gallery.background.white", "White", "Weiß"),
        ("gallery.background.checkerboard", "Checkerboard", "Schachbrett"),
        ("gallery.background.help", "Choose the backdrop for images. Videos use black.", "Wählt den Hintergrund für Bilder. Videos bleiben schwarz."),
        ("gallery.flipHorizontal.help", "Mirror the displayed media left to right.", "Spiegelt das angezeigte Medium von links nach rechts."),
        ("gallery.overflow.help", "Zoom, rating, tags, export, playback, view options and shortcut help", "Zoom, Bewertung, Tags, Export, Wiedergabe, Ansichtsoptionen und Tastaturhilfe"),
        // V2: the gallery side panel host (segment "Post | Tags", the isolated close button and the drag edge).
        ("gallery.panel.post", "Post", "Post"),
        ("gallery.panel.tags", "Tags", "Tags"),
        ("gallery.panel.segments", "Panel content", "Panelinhalt"),
        ("gallery.panel.segmentHelp", "The left and right arrow keys switch between post and tags. When shown, the media position is next to the tabs.", "Die Pfeiltasten links und rechts wechseln zwischen Post und Tags. Wenn die Medienposition angezeigt wird, steht sie neben den Tabs."),
        ("gallery.panel.close", "Close panel", "Panel schließen"),
        ("gallery.panel.resize", "Panel width: drag to change ({0}–{1})", "Panelbreite: zum Ändern ziehen ({0}–{1})")
    };
}
