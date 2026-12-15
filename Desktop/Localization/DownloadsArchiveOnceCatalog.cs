namespace MeowChan.Desktop.Localization;

internal static class DownloadsArchiveOnceCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("downloads.archiveOnce.menu", "Archive thread once", "Thread einmal archivieren"),
        ("downloads.archiveOnce.hint", "Use the address in the URL field or, if it is empty, the clipboard.", "Verwendet die Adresse im URL-Feld oder bei leerem Feld die Zwischenablage."),
        ("downloads.archiveOnce.invalid", "Enter a single thread address from an enabled source.", "Gib eine einzelne Thread-Adresse aus einer aktiven Quelle ein."),
        ("downloads.archiveOnce.queued", "The one-time archive request is in Downloads.", "Der einmalige Archivauftrag steht unter Downloads."),
        ("downloads.archiveOnce.duplicate", "This thread already has a watch or a one-time archive request.", "Dieser Thread wird bereits beobachtet oder hat einen einmaligen Archivauftrag."),
        ("downloads.archiveOnce.failed", "Could not queue the archive request. {0}", "Der Archivauftrag konnte nicht hinzugefügt werden. {0}"),
        ("downloads.archiveOnce.stopped", "One-time archive requests stopped: {0}", "Einmalige Archivaufträge gestoppt: {0}"),
        ("admission.archiveOncePending", "Finish or stop the one-time archive before adding a watch for this thread.", "Schließe den einmaligen Archivauftrag ab oder stoppe ihn, bevor du den Thread zur Beobachtung hinzufügst."),
        ("work.archiveOnce", "One-time archive", "Einmalige Archivierung")
    ];
}
