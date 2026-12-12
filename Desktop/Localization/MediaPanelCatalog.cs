namespace MeowChan.Desktop.Localization;

/// <summary>
/// Texts of the Media page's media panel (a large medium beside the grid, the reader's media sidebar in the Media page; in English, as in the
/// reader, it is the "media sidebar", in German the "Medienleiste": one word per thing): its layout rows,
/// the header and empty state, the switch, the drag handle and the settings.
/// </summary>
internal static class MediaPanelCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("command.media.panel.toggle", "Media sidebar", "Medienleiste"),
        ("media.layout.panel", "Media sidebar", "Medienleiste"),
        ("media.layout.panel.collapsed", "Hidden while the page is narrower than {0} DIP. Your choice stays.", "Ausgeblendet, solange die Seite schmaler als {0} DIP ist. Deine Wahl bleibt erhalten."),
        ("media.layout.panel.collapsedHeight", "Hidden while neither the width nor the height ({0} DIP) fits the media sidebar. Your choice stays.", "Ausgeblendet, solange weder die Breite noch die Höhe ({0} DIP) für die Medienleiste reicht. Deine Wahl bleibt erhalten."),
        ("media.sidebar.placement", "Sidebar position", "Position der Medienleiste"),
        ("media.sidebar.dock.resize", "Resize media sidebar", "Höhe der Medienleiste ändern"),
        ("media.sidebar.dock.resizeHint", "Drag or use Up/Down. Double-click resets the height.", "Ziehen oder Pfeil auf/ab drücken. Doppelklick setzt die Höhe zurück."),
        ("media.layout.dockLeft", "Dock left", "Links andocken"),
        ("media.layout.dockRight", "Dock right", "Rechts andocken"),
        ("media.layout.dockTop", "Dock top", "Oben andocken"),
        ("media.layout.dockBottom", "Dock bottom", "Unten andocken"),
        ("media.layout.lockedDrag", "Layout is locked · unlock in the panel menu", "Layout gesperrt · im Panelmenü entsperren"),
        ("media.layout.panelSide.left", "Media sidebar on the left", "Medienleiste links"),
        ("media.layout.panelSide.right", "Media sidebar on the right", "Medienleiste rechts"),
        ("media.layout.panelPlacement.top", "Media sidebar at the top", "Medienleiste oben"),
        ("media.layout.panelPlacement.bottom", "Media sidebar at the bottom", "Medienleiste unten"),
        ("media.layout.panelPlacement.auto", "Media sidebar: automatic", "Medienleiste: automatisch"),
        ("media.layout.panelPlacement.needsPanel", "Turn on the media sidebar to choose its position.", "Schalte die Medienleiste ein, um ihre Position zu wählen."),
        ("media.layout.panelPlacement.needsWidth", "Needs at least {0} DIP page width.", "Braucht mindestens {0} DIP Seitenbreite."),
        ("media.layout.panelPlacement.needsHeight", "Needs at least {0} DIP height.", "Braucht mindestens {0} DIP Höhe."),
        ("media.layout.panelDrag.hint", "Drag the header to move the media sidebar. Press Esc to cancel.", "Ziehe am Kopf der Medienleiste, um sie zu verschieben. Esc bricht ab."),
        ("media.layout.tagListDrag.hint", "Drag the header to move the tag list. Press Esc to cancel.", "Ziehe am Kopf der Tag-Liste, um sie zu verschieben. Esc bricht ab."),
        ("command.media.post.toggle", "Post and replies", "Post und Antworten"),
        ("media.sections.info", "Info panel", "Infobereich"),
        ("media.sections.tags", "Tags", "Tags"),
        ("media.sections.post", "Post", "Post"),
        ("media.sections.disclosure", "Collapse or expand", "Ein- oder ausklappen"),
        ("media.sections.resize", "Resize the picture area", "Bildfläche in der Breite ändern"),
        ("media.sections.resizeHint", "Drag or use Left/Right. Double-click resets the width.", "Ziehen oder Pfeil links/rechts drücken. Doppelklick setzt die Breite zurück."),
        ("media.post.thread", "Thread", "Thread"),
        ("media.post.read", "Read in thread", "Im Thread lesen"),
        ("command.reader.close.toMedia", "Media", "Medien"),
        ("media.post.unavailable", "No saved text is available for this post.", "Für diesen Post ist kein gespeicherter Text verfügbar."),
        ("media.post.replyCount", "{0} replies", "{0} Antworten"),
        ("media.post.replyCount.one", "{0} reply", "{0} Antwort"),
        ("media.panel.title", "Media sidebar", "Medienleiste"),
        ("media.panel.empty", "Select a medium to see it here.", "Wähle ein Medium aus, um es hier zu sehen."),
        ("media.panel.close", "Close media sidebar", "Medienleiste schließen"),
        ("media.panel.region", "Medium {0} of {1}: {2}", "Medium {0} von {1}: {2}"),
        ("media.panel.regionEmpty", "Media sidebar: no medium selected", "Medienleiste: kein Medium ausgewählt"),
        ("media.panel.resize", "Drag to change the width of the media sidebar, or use the arrow keys when this edge has focus", "Ziehe, um die Breite der Medienleiste zu ändern, oder nutze die Pfeiltasten, wenn dieser Rand den Fokus hat"),
        ("settings.limits.mediaPanelWidth", "Media sidebar: width (DIP)", "Medienleiste: Breite (DIP)"),
        ("settings.limits.mediaPanelWidth.hint", "Width of the media sidebar beside the grid on the Media page. You can also change it by dragging the sidebar's edge.", "Breite der Medienleiste neben dem Raster auf der Medienseite. Du kannst sie auch ändern, indem du den Rand der Leiste ziehst."),
        ("settings.limits.mediaPanelMinimumPageWidth", "Hide the media sidebar below this page width (DIP)", "Medienleiste unter dieser Seitenbreite ausblenden (DIP)"),
        ("settings.limits.mediaPanelMinimumPageWidth.hint", "A narrower Media page shows only the grid; the sidebar returns as soon as the page is wide enough again. Your choice in the Layout menu stays.", "Eine schmalere Medienseite zeigt nur das Raster; die Leiste kommt zurück, sobald die Seite wieder breit genug ist. Deine Wahl im Layout-Menü bleibt erhalten."),
        ("settings.limits.mediaPanelThumbnailWait", "Media sidebar: wait for the first thumbnail (ms)", "Medienleiste: auf die erste Vorschau warten (ms)"),
        ("settings.limits.mediaPanelThumbnailWaitHint", "Maximum wait when opening Media. 0 disables the wait. Default {0} ms, range {1}–{2} ms.", "Längste Wartezeit beim Öffnen von Medien. 0 deaktiviert das Warten. Standard {0} ms, Bereich {1}–{2} ms."),
    };
}
