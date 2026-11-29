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
    private long? _inspectorRetryWatch;

    private async void OnRetryMissingMediaClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem && (!ReferenceEquals(sender, InspectorRetryMenu) || SelectedThreads().Length > 1))
        {
            await CheckDownloadSelectionAsync(false, retry: true);
            return;
        }
        if (!_restoreCompleted || WorkspaceCommandBusy || _inspectorRetryWatch is not { } watch
            || !_mediaRetryCommands.Add(watch)) return;
        try
        {
            while (_sessionRowsApplied is { } pending) await pending.Task;
            if (WorkspaceCommandBusy || GetWorkspaceSelection() is not ThreadRow row
                || row.WatchId != watch || !row.CanRetryMedia) return;

            RefreshMediaRetryControls();
            int accepted = await _session.RetryMissingMediaAsync(watch);
            ShowNotification(Texts.T("notification.session"), accepted == 0 ? Texts.T(RetryNoneKey(new[] { watch }))
                : Texts.Count(_session.Projection.IsPaused ? "work.retryPaused" : "work.retryAccepted", accepted),
                NotificationType.Information, context: watch.ToString(), operation: "media.retry");
        }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), Texts.T("work.retryFailed", exception.Message), NotificationType.Error,
                context: watch.ToString(), operation: "media.retry");
        }
        finally
        {
            _mediaRetryCommands.Remove(watch);
            if (!_isClosing) RefreshWorkspace();
        }
    }

    private void RefreshMediaRetryControls()
    {
        if (_sessionRowsApplying) return;
        _inspectorRetryWatch = GetWorkspaceSelection() is ThreadRow { CanRetryMedia: true } row ? row.WatchId : null;
        bool enabled = _restoreCompleted && !WorkspaceCommandBusy && _inspectorRetryWatch is { } watch
            && !_mediaRetryCommands.Contains(watch);
        if (InspectorMediaRetryButton.IsEnabled != enabled) InspectorMediaRetryButton.IsEnabled = enabled;
        if (!InspectorMoreActions.IsEffectivelyVisible) return;
        bool menuEnabled = enabled || (_restoreCompleted && !WorkspaceCommandBusy && DownloadsTabs.SelectedIndex == 0
            && SelectedThreads().Any(thread => thread.CanRetryMedia && !_mediaRetryCommands.Contains(thread.WatchId)));
        if (InspectorRetryMenu.IsEnabled != menuEnabled) InspectorRetryMenu.IsEnabled = menuEnabled;
    }
}
