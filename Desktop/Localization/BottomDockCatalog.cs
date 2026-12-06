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
        // BD-08: gallery bottom dock minimum picture height setting, tabs, accessible labels and empty states.
        ("settings.bottomDock.galleryMinPictureHeight", "Minimum picture height in the gallery (px)", "Mindestbildhöhe in der Galerie (px)"),
        ("settings.bottomDock.galleryMinPictureHeightHint", "Smallest picture height the gallery keeps when the bottom dock opens at half height; otherwise the dock opens as an overlay. Default {0}, from {1} to {2}.",
            "Kleinste Bildhöhe, die die Galerie bei halb geöffnetem unterem Dock behält; sonst öffnet das Dock als Overlay. Standard {0}, von {1} bis {2}."),
        ("bottomDock.gallery.name", "Gallery bottom dock", "Unteres Galerie-Dock"),
        ("bottomDock.gallery.tab.media", "Media", "Medien"),
        ("bottomDock.gallery.tab.posts", "Posts", "Posts"),
        ("bottomDock.gallery.media.filmstripHidden", "The filmstrip is hidden.", "Der Filmstreifen ist ausgeblendet."),
        ("bottomDock.gallery.media.showFilmstrip", "Show filmstrip", "Filmstreifen anzeigen"),
        ("bottomDock.gallery.media.singleMedium", "Only one medium in this view.", "Nur ein Medium in dieser Ansicht."),
        ("bottomDock.gallery.posts.listName", "Thread posts", "Thread-Posts"),
        ("bottomDock.gallery.posts.loading", "Loading thread posts…", "Thread-Posts werden geladen…"),
        ("bottomDock.gallery.posts.empty", "No archived posts available for this medium.", "Für dieses Medium sind keine archivierten Posts verfügbar."),
        ("bottomDock.gallery.posts.noThread", "This medium does not belong to an accessible archived thread.", "Dieses Medium gehört zu keinem zugänglichen archivierten Thread."),
        ("bottomDock.gallery.posts.loadFailed", "Could not load the thread posts.", "Die Thread-Posts konnten nicht geladen werden."),
        ("bottomDock.gallery.posts.openInThread", "Show in thread", "Im Thread anzeigen"),
        ("bottomDock.gallery.posts.rowAccessible", "Post #{0}: {1}", "Post #{0}: {1}"),
        ("bottomDock.gallery.overlayHint", "Opens over the viewer in narrow or low windows", "Öffnet in schmalen oder niedrigen Fenstern als Overlay"),
    };
}
