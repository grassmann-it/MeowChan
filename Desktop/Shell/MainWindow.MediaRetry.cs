using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private readonly HashSet<long> _mediaRetryCommands = new();

    private async void OnRetryMissingMediaClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem && (!ReferenceEquals(sender, InspectorRetryMenu) || SelectedThreads().Length > 1))
        {
            await CheckDownloadSelectionAsync(false, retry: true);
            return;
        }
        if (!_restoreCompleted || RowCommandBusy || GetWorkspaceSelection() is not ThreadRow row
            || !row.CanRetryMedia || !_mediaRetryCommands.Add(row.WatchId)) return;
        RefreshMediaRetryControls();
        try
        {
            int accepted = await _session.RetryMissingMediaAsync(row.WatchId);
            ShowNotification(Texts.T("notification.session"), accepted == 0 ? Texts.T(RetryNoneKey(new[] { row.WatchId }))
                : Texts.Count(_session.Projection.IsPaused ? "work.retryPaused" : "work.retryAccepted", accepted),
                NotificationType.Information, context: row.WatchId.ToString(), operation: "media.retry");
        }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), Texts.T("work.retryFailed", exception.Message), NotificationType.Error, context: row.WatchId.ToString(), operation: "media.retry");
        }
        finally
        {
            _mediaRetryCommands.Remove(row.WatchId);
            RefreshWorkspace();
        }
    }

    private void RefreshMediaRetryControls()
    {
        bool enabled = _restoreCompleted && !WorkspaceCommandBusy && GetWorkspaceSelection() is ThreadRow row
            && row.CanRetryMedia && !_mediaRetryCommands.Contains(row.WatchId);
        if (InspectorMediaRetryButton.IsEnabled != enabled) InspectorMediaRetryButton.IsEnabled = enabled;
        if (!InspectorMoreActions.IsEffectivelyVisible) return;
        bool menuEnabled = enabled || (_restoreCompleted && !WorkspaceCommandBusy && DownloadsTabs.SelectedIndex == 0
            && SelectedThreads().Any(thread => thread.CanRetryMedia && !_mediaRetryCommands.Contains(thread.WatchId)));
        if (InspectorRetryMenu.IsEnabled != menuEnabled) InspectorRetryMenu.IsEnabled = menuEnabled;
    }
}
