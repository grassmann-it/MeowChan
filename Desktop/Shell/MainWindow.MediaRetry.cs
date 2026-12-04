using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;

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
            int accepted = await RetryMissingMediaWithTargetConfirmationAsync(watch);
            ShowNotification(Texts.T("notification.session"), accepted == 0 ? Texts.T(RetryNoneKey(new[] { watch }))
                : Texts.Count(_session.Projection.IsPaused ? "work.retryPaused" : "work.retryAccepted", accepted),
                NotificationType.Information, context: watch.ToString(), operation: "media.retry");
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), DescribeMediaRetryFailure(exception), NotificationType.Error,
                context: watch.ToString(), operation: "media.retry");
        }
        finally
        {
            _mediaRetryCommands.Remove(watch);
            if (!_isClosing) RefreshWorkspace();
        }
    }

    private static string DescribeMediaRetryFailure(Exception failure)
    {
        Serilog.Log.Warning("Could not schedule the media retry ({FailureType}).", failure.GetType().Name);
        return Texts.T("work.retryFailed");
    }

    private async Task<int> RetryMissingMediaWithTargetConfirmationAsync(long watch)
    {
        MediaWork[] pending = _session.Projection.View.Threads.FirstOrDefault(entry => entry.WatchId == watch)?
            .Snapshot.Work?.Media.Where(media => media.RequiresTargetConfirmation).ToArray() ?? Array.Empty<MediaWork>();
        Dictionary<MediaWork, string> confirmed = new();
        foreach (var group in pending.GroupBy(media => Path.GetDirectoryName(media.DestinationPath)!))
        {
            string directory = group.Key;
            string? volume = await Task.Run(() => DownloadVolumeIdentity.Read(directory));
            if (_isClosing) return 0;
            if (volume == null) continue;
            if (await DialogPrompt.ConfirmAsync(this, Texts.T("work.retryTargetTitle"),
                Texts.T("work.retryTargetHint", directory), Texts.T("work.retryTargetConfirm"), Texts.T("action.cancel"), danger: false))
                foreach (MediaWork media in group) confirmed.Add(media, volume);
        }
        return _isClosing ? 0 : await _session.RetryMissingMediaAsync(watch, confirmedTargets: confirmed);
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
