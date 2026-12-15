using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private ThreadRow? LeadRowOf(DownloadMenuTarget frozen) => _threadRows.TryGetValue(frozen.LeadWatch, out ThreadRow? row) ? row : null;

    // DL-01: a row whose thread was never captured has no reader (see DownloadReaderGate); the menu entry and the button are disabled with this
    // reason, and the keys and the double click that reach the open path anyway say it as a message instead of opening an empty reader.
    private static bool NothingCaptured(ThreadRow? row) => row != null && DownloadReaderGate.NothingCaptured(row.Snapshot);

    private ThreadRow? SingleSelectedThread()
    {
        if (_sessionRowsApplying || IsDownloadsWatcherTab || DownloadsTabs.SelectedIndex == 1) return null;
        ThreadRow[] threads = SelectedThreads();
        return threads.Length == 1 && UrlList.Contains(threads[0]) ? threads[0] : null;
    }

    private string? InspectorLocalActionBusyReason() => !_restoreCompleted ? Texts.T("menu.unavailable.restoring")
        : WorkspaceCommandBusy || _selectionCommandRunning ? Texts.T("menu.unavailable.busy") : null;

    private string? InspectorLocalActionReason(ThreadRow? singleThread) => singleThread == null ? null
        : InspectorLocalActionBusyReason() ?? (NothingCaptured(singleThread) ? Texts.T("menu.unavailable.nothingCaptured") : null);

    private bool ReportNothingCaptured(ThreadRow? row)
    {
        if (!NothingCaptured(row)) return false;
        ShowNotification(Texts.T("notification.session"), Texts.T("menu.unavailable.nothingCaptured"), NotificationType.Information,
            context: row!.WatchId.ToString(), operation: "downloads.read.nothingCaptured");
        return true;
    }

    private void RefreshInspectorLocalActions(ThreadRow? singleThread)
    {
        bool single = singleThread != null;
        string? reason = InspectorLocalActionReason(singleThread);
        string? exportReason = InspectorLocalActionBusyReason();
        string? galleryReason = reason ?? (singleThread is { } row && !AllowsInspectorPixels(row.Snapshot.Id)
            ? Texts.T("detail.infoMediaHidden") : null);
        bool canRead = single && reason == null;
        InspectorReadPosts.IsEnabled = InspectorInfoOpenPost.IsEnabled = canRead;
        InspectorArchiveMenu.IsEnabled = InspectorInfoArchive.IsEnabled = canRead;
        InspectorGallery.IsEnabled = InspectorInfoGallery.IsEnabled = single && galleryReason == null;
        InspectorHtmlExport.IsEnabled = InspectorInfoExport.IsEnabled = single && exportReason == null;

        ApplyInspectorLocalActionTip(InspectorReadPosts, "thread.read", reason);
        ApplyInspectorLocalActionTip(InspectorGallery, "gallery.open", galleryReason);
        ApplyInspectorLocalActionTip(InspectorInfoGallery, "gallery.open", galleryReason, Texts.T("detail.infoOpenGallery"));
        ApplyInspectorLocalActionTip(InspectorHtmlExport, "export.open-html-dialog", exportReason);
        ApplyInspectorLocalActionTip(InspectorInfoExport, "export.open-html-dialog", exportReason, Texts.T("detail.infoExportHtml"));
        string archive = Texts.T("downloads.completed.showInArchive");
        string tip = reason == null ? archive : archive + " · " + reason;
        SetInspectorControlText(InspectorInfoArchive, archive, tip);
        SetInspectorControlText(InspectorArchiveMenu, archive, tip);
        ToolTip.SetShowOnDisabled(InspectorInfoArchive, true);
        ToolTip.SetShowOnDisabled(InspectorArchiveMenu, true);
    }

    private static void ApplyInspectorLocalActionTip(Button button, string commandId, string? reason, string? label = null)
    {
        string tip = CommandBindings.Tooltip(commandId, reason, visibleLabel: label);
        ToolTip.SetTip(button, tip);
        ToolTip.SetShowOnDisabled(button, true);
        Avalonia.Automation.AutomationProperties.SetHelpText(button, tip);
    }

    private async void OnInspectorReadPosts(object? sender, RoutedEventArgs e)
    {
        DownloadMenuTarget? target = CaptureDownloadMenu(false);
        if (target == null || target.Threads.Length != 1 || WorkspaceCommandBusy || _selectionCommandRunning) return;
        await OpenFrozenReaderAsync(target, sender as Control ?? DownloadList(false));
    }
}
