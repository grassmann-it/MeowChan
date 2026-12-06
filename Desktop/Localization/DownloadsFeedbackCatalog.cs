namespace MeowChan.Desktop.Localization;

/// <summary>Texts for the download-target wait banner and the bundled completed-threads notice.</summary>
internal static class DownloadsFeedbackCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("downloads.targetWait.more", "{0} more waiting targets", "{0} weitere wartende Ziele"),
        ("downloads.completed.notice", "{0} threads finished", "{0} Threads fertig"),
        ("downloads.completed.showInArchive", "Show in archive", "Im Archiv zeigen")
    };
}
