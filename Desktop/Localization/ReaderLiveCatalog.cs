namespace MeowChan.Desktop.Localization;

internal static class ReaderLiveCatalog
{
    public static readonly (string Key, string English, string German)[] Entries =
    {
        ("reader.anchorUnavailable", "The previous post is no longer in this saved view. Showing the nearest locally saved post.", "Der vorherige Post ist in dieser gespeicherten Ansicht nicht mehr vorhanden. Der nächste lokal verfügbare Post wird angezeigt."),
        ("reader.liveHint", "Shows newly saved posts of this watched thread as they arrive, without a click. Requires post capture. Does not start downloads or source checks.", "Zeigt neu gespeicherte Posts dieses beobachteten Threads automatisch an, ohne Klick. Benötigt Post-Erfassung. Startet keine Downloads oder Quellenabrufe."),
        ("reader.live.stateOn", "Showing new posts automatically", "Neue Posts werden automatisch angezeigt"),
        ("reader.download.progress", "Watched · {0} of {1}", "Beobachtet · {0} von {1}"),
        ("reader.download.retryMedia", "Retry media downloads", "Medien erneut laden"),
        ("reader.newPostsCount", "{0} new saved posts", "{0} neue gespeicherte Posts"),
        ("reader.savedUpdate", "Saved thread updated", "Gespeicherter Thread aktualisiert"),
        ("reader.changes.title", "Review changes…", "Änderungen ansehen…"),
        ("reader.changes.unavailable", "Changes cannot be reviewed in the current reader view.", "Änderungen können in der aktuellen Reader-Ansicht nicht angesehen werden."),
        ("reader.changes.dialog", "Changes since opening", "Änderungen seit dem Öffnen"),
        ("reader.changes.empty", "No new posts or confirmed text changes since you opened this thread.", "Seit dem Öffnen dieses Threads sind keine neuen Posts oder belegten Textänderungen gespeichert."),
        ("reader.changes.new", "New saved post #{0}", "Neu gespeicherter Post #{0}"),
        ("reader.changes.subject", "Post #{0} · Subject changed", "Post #{0} · Betreff geändert"),
        ("reader.changes.body", "Post #{0} · Body changed", "Post #{0} · Beitragstext geändert"),
        ("reader.changes.subjectAndBody", "Post #{0} · Subject and body changed", "Post #{0} · Betreff und Beitragstext geändert"),
        ("reader.changes.jump", "Show post", "Post anzeigen"),
        ("reader.updateFailed", "Could not check saved posts: {0}", "Gespeicherte Posts konnten nicht geprüft werden: {0}")
    };
}
