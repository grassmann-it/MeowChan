namespace MeowChan.Desktop.Localization;

/// <summary>
/// EN/DE texts of the inline Danbooru gallery (the third result view) and of its settings. The sentences that carry a count are phrased as
/// labels with a number ("{0} of {1}", "{0} MiB"), so no plural forms are needed.
/// </summary>
internal static class BooruGalleryCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("booru.toolbar.postActions", "Actions for the current post", "Aktionen für den aktuellen Beitrag"),
        ("booru.toolbar.original", "Original", "Original"),
        ("booru.toolbar.showTags", "Show source tags", "Quell-Tags anzeigen"),
        ("booru.toolbar.hideTags", "Hide source tags", "Quell-Tags ausblenden"),
        ("booru.toolbar.showDetails", "Show details", "Details einblenden"),
        ("booru.toolbar.hideDetails", "Hide details", "Details ausblenden"),
        ("booru.facts.shown", "Shown", "Angezeigt"),
        ("booru.facts.original", "Original", "Original"),
        ("booru.facts.credit", "Credit", "Herkunft"),
        ("booru.facts.size", "Size", "Größe"),
        ("booru.facts.source", "Source", "Quelle"),
        ("booru.facts.rating", "Rating", "Bewertung"),
        ("booru.facts.score", "Score", "Score"),
        ("booru.tags.sourceCount", "Source tags · {0}", "Quelltags · {0}"),
        ("booru.panel.select", "Select post #{0}", "Beitrag #{0} auswählen"),
        ("booru.gallery.pageEnd.next", "Last post on this page. Next page: page menu or {0}", "Letzter Beitrag dieser Seite. Nächste Seite: Seitenmenü oder {0}"),
        ("booru.gallery.pageEnd.nextNoKey", "Last post on this page. Next page: page menu", "Letzter Beitrag dieser Seite. Nächste Seite: Seitenmenü"),
        ("booru.gallery.pageEnd.previous", "First post on this page. Previous page: page menu or {0}", "Erster Beitrag dieser Seite. Vorige Seite: Seitenmenü oder {0}"),
        ("booru.gallery.pageEnd.previousNoKey", "First post on this page. Previous page: page menu", "Erster Beitrag dieser Seite. Vorige Seite: Seitenmenü"),
        ("booru.gallery.announce", "Post #{0}, {1} of {2}, {3}", "Post #{0}, {1} von {2}, {3}"),
        ("booru.gallery.name", "Gallery", "Galerie"),
        ("booru.gallery.hint", "Show the results of this page one large image at a time. Esc goes back to the list or grid.", "Zeigt die Treffer dieser Seite als einzelnes großes Bild. Mit Esc geht es zurück zu Liste oder Raster."),
        ("booru.gallery.listName", "Gallery of the results on this page", "Galerie der Treffer dieser Seite"),
        ("booru.gallery.position", "Post {0} of {1}", "Post {0} von {1}"),
        ("booru.gallery.shown.preview", "Shown: preview", "Angezeigt: Vorschau"),
        ("booru.gallery.shown.sample", "Shown: reduced-size version (sample)", "Angezeigt: verkleinerte Fassung (Sample)"),
        ("booru.gallery.sample.loading", "Larger version loading…", "Größere Fassung wird geladen…"),
        ("booru.gallery.sample.none", "The source offers no reduced-size version.", "Die Quelle bietet keine verkleinerte Fassung an."),
        ("booru.gallery.sample.failed", "The larger version could not be loaded (not delivered, or larger than {0} MiB).", "Die größere Fassung konnte nicht geladen werden (nicht geliefert oder größer als {0} MiB)."),
        ("booru.gallery.openWindow", "Open in new window", "In neuem Fenster öffnen"),
        ("settings.limits.booruGallerySampleMiB", "Booru gallery: largest image (MiB)", "Booru-Galerie: größtes Bild (MiB)"),
        ("settings.limits.booruGallerySampleMiB.hint", "Largest reduced-size image the gallery loads for display. The original is never loaded for display.", "Größtes verkleinertes Bild, das die Galerie zur Anzeige lädt. Das Original wird nie zur Anzeige geladen."),
        ("settings.limits.booruGalleryCacheMiB", "Booru gallery: image memory (MiB)", "Booru-Galerie: Bildspeicher (MiB)"),
        ("settings.limits.booruGalleryCacheMiB.hint", "How many MiB of loaded gallery images are kept in memory so paging back does not load them again. Nothing is stored on disk.", "So viele MiB geladener Galeriebilder bleiben im Arbeitsspeicher, damit das Zurückblättern sie nicht erneut lädt. Nichts wird auf der Festplatte gespeichert."),
        ("settings.limits.booruPreviewCacheMiB", "Booru search: thumbnail memory (MiB)", "Booru-Suche: Vorschauspeicher (MiB)"),
        ("settings.limits.booruPreviewCacheMiB.hint", "Shared memory limit for cached search thumbnails across sources and tabs. 0 keeps only the open page's previews.", "Gemeinsame Speichergrenze für zwischengespeicherte Suchvorschauen aller Quellen und Tabs. Bei 0 bleiben nur die Vorschauen der geöffneten Seite erhalten."),
        ("booru.gallery.sample.pixelLimit", "The larger version exceeds the limit of {0:N0} pixels.", "Die größere Fassung überschreitet die Grenze von {0:N0} Pixeln."),
        ("booru.gallery.sample.timeout", "The larger version did not arrive within {0} s.", "Die größere Fassung wurde nicht innerhalb von {0} s geliefert."),
        ("settings.limits.booruGalleryMaximumPixels", "Booru gallery: image pixel limit", "Booru-Galerie: maximale Pixelzahl"),
        ("settings.limits.booruGalleryMaximumPixels.hint", "Maximum total pixels in a reduced-size image before decoding.", "Höchste Gesamtzahl an Pixeln einer verkleinerten Fassung vor dem Dekodieren."),
        ("settings.limits.booruGalleryMaximumWidth", "Booru gallery: decoded image width (px)", "Booru-Galerie: dekodierte Bildbreite (px)"),
        ("settings.limits.booruGalleryMaximumWidth.hint", "The gallery scales wider reduced-size images down to this width.", "Die Galerie skaliert breitere verkleinerte Fassungen auf diese Breite."),
        ("settings.limits.booruGalleryTimeoutSeconds", "Booru gallery: response timeout (s)", "Booru-Galerie: Antwortfrist (s)"),
        ("settings.limits.booruGalleryTimeoutSeconds.hint", "How long the gallery waits for a reduced-size image from the source.", "So lange wartet die Galerie auf eine verkleinerte Fassung von der Quelle."),
    };
}
