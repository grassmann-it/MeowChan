using System;
using System.Linq;
using System.Threading.Tasks;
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

    private string? InspectorLocalActionReason(ThreadRow? singleThread)
    {
        if (singleThread == null) return null;
        if (!_restoreCompleted) return Texts.T("menu.unavailable.restoring");
        if (WorkspaceCommandBusy || _selectionCommandRunning) return Texts.T("menu.unavailable.busy");
        return NothingCaptured(singleThread) ? Texts.T("menu.unavailable.nothingCaptured") : null;
    }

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
        InspectorLocalActions.IsVisible = single;
        bool ready = single && _restoreCompleted && !WorkspaceCommandBusy && !_selectionCommandRunning;
        string? reason = InspectorLocalActionReason(singleThread);
        bool canOpenLocal = ready && reason == null;
        InspectorReadPosts.IsEnabled = canOpenLocal;
        InspectorGallery.IsEnabled = canOpenLocal;
        // The reason stands in the tip of both disabled buttons; each command's own tip returns with the next capture.
        ApplyInspectorLocalActionTip(InspectorReadPosts, "thread.read", reason);
        ApplyInspectorLocalActionTip(InspectorGallery, "gallery.open", reason);
        InspectorHtmlExport.IsEnabled = InspectorExportAction.IsEnabled = ready;
    }

    private static void ApplyInspectorLocalActionTip(Button button, string commandId, string? reason)
    {
        string tip = CommandBindings.Tooltip(commandId, reason);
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

    private async void OnInspectorGallery(object? sender, RoutedEventArgs e)
    {
        DownloadMenuTarget? target = CaptureDownloadMenu(false);
        if (target == null || WorkspaceCommandBusy || _selectionCommandRunning) return;
        try { await OpenGalleryAsync(target.Lead, origin: sender as Control); }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.gallery")) { /* Logged and shown. */ }
    }

    private async void OnInspectorHtmlExport(object? sender, RoutedEventArgs e)
    {
        DownloadMenuTarget? target = CaptureDownloadMenu(false);
        if (target == null || WorkspaceCommandBusy || _selectionCommandRunning) return;
        // Focus returns to the control that opened the dialog: the row's own button, else "More" for the menu entry.
        await ExportFrozenThreadsAsync(new[] { target.Lead }, ReferenceEquals(sender, InspectorExportAction) ? InspectorExportAction : InspectorMoreActions);
    }
}
