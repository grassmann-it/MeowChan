namespace MeowChan.Desktop.Localization;

/// <summary>
/// Texts of the reusable bottom dock host and its tab strip (BD-01): accessible region names,
/// rail/half/full/close state actions and resize grip guidance; its limits on the settings page
/// (BD-02); and the gallery bottom dock tabs, settings, hints and empty states (BD-08).
/// </summary>
internal static class BottomDockCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("bottomDock.name", "Bottom dock", "Unteres Dock"),
        ("bottomDock.tabs", "Bottom dock tabs", "Tabs im unteren Dock"),
        ("bottomDock.expand", "Open bottom dock", "Unteres Dock öffnen"),
        ("bottomDock.rail", "Collapse to rail", "Auf Schiene einklappen"),
        ("bottomDock.half", "Half height", "Halbe Höhe"),
        ("bottomDock.full", "Full height", "Volle Höhe"),
        ("bottomDock.close", "Close bottom dock", "Unteres Dock schließen"),
        ("bottomDock.resize", "Resize bottom dock", "Höhe des unteren Docks ändern"),
        ("bottomDock.resizeHint", "Drag or use Up/Down arrows, Home/End, Enter or double-click for default height", "Ziehe oder nutze Pfeil hoch/runter, Pos1/Ende, Eingabetaste oder Doppelklick für die Standardhöhe"),
        // BD-04: the Downloads dock's tabs and the way to it from the details panel.
        ("bottomDock.tab.posts", "Posts", "Posts"),
        ("bottomDock.tab.media", "Media", "Medien"),
        ("bottomDock.tab.replies", "Replies", "Antworten"),
        ("bottomDock.noReplies", "No replies.", "Keine Antworten."),
        ("bottomDock.openPostsMedia", "Posts & media in the bottom dock", "Posts & Medien im unteren Dock"),
        // BD-05: the Archive dock (the counterpart of what the reader shows: media beside Posts, posts beside Saved media).
        ("bottomDock.archive.mediaList", "Media of this thread", "Medien dieses Threads"),
        ("bottomDock.archive.postList", "Posts of this thread", "Posts dieses Threads"),
        ("bottomDock.archive.noMedia", "This thread has no media.", "Dieser Thread hat keine Medien."),
        ("bottomDock.archive.noPosts", "This thread has no posts.", "Dieser Thread hat keine Posts."),
        // BD-06: the Media library's dock (the post of the selected medium and the other media of its thread).
        ("bottomDock.tab.post", "Post", "Post"),
        ("bottomDock.tab.thread", "From this thread", "Aus diesem Thread"),
        ("bottomDock.media.postText", "Post text of the selected medium", "Posttext des gewählten Mediums"),
        ("bottomDock.media.threadList", "Other media of the selected medium's thread", "Weitere Medien aus dem Thread des gewählten Mediums"),
        ("bottomDock.media.noSelection", "Select a medium to see its post and thread here.", "Wähle ein Medium, um hier seinen Post und seinen Thread zu sehen."),
        ("bottomDock.media.noPost", "This medium has no post.", "Dieses Medium hat keinen Post."),
        ("bottomDock.media.noThread", "This medium does not belong to a thread.", "Dieses Medium gehört zu keinem Thread."),
        ("bottomDock.media.postUnavailable", "The post could not be read.", "Der Post konnte nicht gelesen werden."),
        // BD-02: the three limits of the bottom dock on the settings page (Interface) and the rule between the default and the minimum.
        // The numbers in the hints are the Config constants (the tests hold them together).
        ("settings.bottomDock.defaultHeight", "Default height of the bottom dock (px)", "Standardhöhe des unteren Docks (px)"),
        ("settings.bottomDock.defaultHeightHint", "Height of the half-size dock after Enter, a double-click on its grip or in a new profile. Default {0}, from {1} to {2}; at least the minimum height.",
            "Höhe des halben Docks nach Eingabetaste, Doppelklick auf den Griff oder in einem neuen Profil. Standard {0}, von {1} bis {2}; mindestens die Mindesthöhe."),
        ("settings.bottomDock.minHeight", "Minimum height of the bottom dock (px)", "Mindesthöhe des unteren Docks (px)"),
        ("settings.bottomDock.minHeightHint", "The smallest height of the half-size dock. Dragging below half of it collapses the dock onto its rail. Default {0}, from {1} to {2}.",
            "Die kleinste Höhe des halben Docks. Ziehen unter die Hälfte klappt das Dock auf die Schiene. Standard {0}, von {1} bis {2}."),
        ("settings.bottomDock.maxHeightPercent", "Maximum height of the bottom dock (%)", "Maximalhöhe des unteren Docks (%)"),
        ("settings.bottomDock.maxHeightPercentHint", "The largest share of the content height the dock may take; the main area always keeps its configured minimum height. Default {0}, from {1} to {2}.",
            "Der größte Anteil der Inhaltshöhe, den das Dock einnehmen darf; die Hauptfläche behält immer ihre konfigurierte Mindesthöhe. Standard {0}, von {1} bis {2}."),
        ("settings.bottomDock.defaultBelowMinimum", "The default height ({0}) must be at least the minimum height ({1}).", "Die Standardhöhe ({0}) muss mindestens der Mindesthöhe ({1}) entsprechen."),
        // BD-08: gallery dock states and the minimum height kept for the picture.
        ("bottomDock.gallery.media.empty", "There are no other media items to show in the filmstrip.",
            "Für den Filmstreifen sind keine weiteren Medien vorhanden."),
        ("bottomDock.gallery.posts.empty", "There are no archived posts for this medium.",
            "Zu diesem Medium gibt es keine archivierten Posts."),
        ("bottomDock.gallery.posts.loading", "Loading archived posts…",
            "Archivierte Posts werden geladen…"),
        ("bottomDock.gallery.posts.failed", "The archived posts could not be loaded.",
            "Die archivierten Posts konnten nicht geladen werden."),
        ("settings.bottomDock.galleryMinPictureHeight", "Minimum picture height in the gallery (DIP)",
            "Mindestbildhöhe in der Galerie (DIP)"),
        ("settings.bottomDock.galleryMinPictureHeightHint", "Minimum height reserved for the picture when the gallery dock is pinned at half height. Default {0}, from {1} to {2}.",
            "Diese Höhe bleibt für das Bild frei, wenn das Galerie-Dock auf halber Höhe angedockt ist. Standard {0}, von {1} bis {2}."),
    };
}
