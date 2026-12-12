namespace MeowChan.Desktop.Localization;

// Reader post cards (study 2026-11-13): header line, file line and inline references.
internal static class ReaderCardsCatalog
{
    public static readonly (string Key, string English, string German)[] Entries =
    {
        ("reader.postNumber", "No. {0}", "Nr. {0}"),
        ("reader.copyPostNumber", "Copy >>{0} to quote this post", ">>{0} zum Zitieren dieses Posts kopieren"),
        ("reader.postNumberCopied", "Copied >>{0} to the clipboard.", ">>{0} in die Zwischenablage kopiert."),
        ("reader.copyFailed", "The clipboard is unavailable; nothing was copied.", "Die Zwischenablage ist nicht verfügbar; nichts wurde kopiert."),
        ("reader.reference.pin", "Pin for reference", "Zum Nebenlesen anheften"),
        ("reader.reference.unpin", "Unpin post", "Post lösen"),
        ("reader.reference.title", "Pinned post {0}", "Angehefteter Post {0}"),
        ("reader.reference.show", "Show pinned post", "Angehefteten Post zeigen"),
        ("reader.reference.thread", "Show thread", "Thread zeigen"),
        ("reader.reference.noText", "This post has no text.", "Dieser Post enthält keinen Text."),
        ("reader.replyDraft.quote", "Quote in reply draft", "Im Antwortentwurf zitieren"),
        ("reader.replyDraft.open", "Open reply draft", "Antwortentwurf öffnen"),
        ("reader.replyDraft.title", "Local reply draft", "Lokaler Antwortentwurf"),
        ("reader.replyDraft.copy", "Copy draft", "Entwurf kopieren"),
        ("reader.replyDraft.hide", "Hide draft", "Entwurf ausblenden"),
        ("reader.replyDraft.copied", "Reply draft copied to the clipboard.", "Antwortentwurf in die Zwischenablage kopiert."),
        ("reader.replyCount", "Replies: {0}", "Antworten: {0}"),
        ("reader.link.title", "Open this link in your browser?", "Diesen Link im Browser öffnen?"),
        ("reader.link.hint", "The address is shown as your browser reads it. Only open links you trust.", "Die Adresse steht so da, wie dein Browser sie liest. Öffne nur Links, denen du vertraust."),
        ("reader.link.remember", "Don't ask again for any link this session", "Für diese Sitzung bei keinem Link mehr fragen"),
        ("reader.link.open", "Open", "Öffnen"),
        ("reader.link.openNamed", "Open {0}", "{0} öffnen"),
        ("reader.link.failed", "The link could not be opened. Check that a default web browser is set up.", "Der Link konnte nicht geöffnet werden. Prüfe, ob ein Standardbrowser eingerichtet ist."),
        ("reader.link.failedWith", "The link could not be opened: {0}", "Der Link konnte nicht geöffnet werden: {0}"),
        ("reader.link.dialogName", "Open this link in your browser: {0}", "Diesen Link im Browser öffnen: {0}"),
        ("reader.hideReplies", "Hide replies", "Antworten einklappen"),
        ("reader.repliesToggle", "Show or hide the replies", "Antworten ein- oder ausblenden"),
        ("reader.quotedPosts", "Quoted posts", "Zitierte Posts"),
        ("reader.quoteNotCaptured", "(not captured)", "(nicht erfasst)"),
        ("reader.unreadLine", "{0} new posts since your last visit", "{0} neue Posts seit deinem letzten Besuch"),
        ("reader.unreadReturn", "Back to last read", "Zurück zum Lesestand"),
        ("reader.unreadReturnTip", "Jumps to where you stopped reading, before the new posts.", "Springt zu der Stelle, an der du aufgehört hast zu lesen, vor den neuen Posts."),
        ("reader.foldMore", "Show more ({0} lines)", "Mehr anzeigen ({0} Zeilen)"),
        ("reader.foldLess", "Show less", "Weniger anzeigen"),
        ("reader.spoilerHidden", "Spoiler, hidden", "Spoiler, verborgen"),
        ("reader.postWidth", "Post width", "Postbreite"),
        ("reader.postWidth.hint", "Fit to content makes each post as wide as its text and pictures need, up to a reading width, like on an imageboard. Centered column gives every post the full reading width in the middle. Full width stretches every post across the reader.", "„An Inhalt anpassen“ macht jeden Post so breit, wie Text und Bilder es brauchen, höchstens bis zur Lesebreite, wie auf einem Imageboard. „Zentrierte Spalte“ gibt jedem Post die volle Lesebreite in der Mitte. „Volle Breite“ zieht jeden Post über den ganzen Reader."),
        ("reader.postWidth.fit", "Fit to content", "An Inhalt anpassen"),
        ("reader.postWidth.full", "Full width", "Volle Breite"),
        ("reader.postWidth.column", "Centered column", "Zentrierte Spalte"),
    };
}
