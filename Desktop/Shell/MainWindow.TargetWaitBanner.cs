using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _checkingDownloadTargets;
    private string? _downloadTargetWaitKey;

    private void RefreshDownloadTargetWaitBanner(IReadOnlyList<MeowChan.Downloader.DownloadTargetWaitState> states)
    {
        DownloadTargetWaitBannerModel? model = DownloadTargetWaitBannerModel.From(states);
        if (model == null)
        {
            if (DownloadTargetWaitBanner.IsVisible && DownloadTargetWaitBanner.IsKeyboardFocusWithin)
                RestoreFeedbackDismissFocus();
            DownloadTargetWaitBanner.IsVisible = false;
            _downloadTargetWaitKey = null;
            return;
        }

        // Progress frames publish the same waiting targets repeatedly; only re-announce and update labels when text or language changes.
        string key = Texts.Language + "\u0001" + model.Message;
        if (_downloadTargetWaitKey != key)
        {
            _downloadTargetWaitKey = key;
            DownloadTargetWaitText.Text = model.Message;
            AutomationProperties.SetName(DownloadTargetWaitText, model.AccessibleName);
            AutomationProperties.SetLiveSetting(DownloadTargetWaitText, AutomationLiveSetting.Polite);
            DownloadTargetWaitCheckButton.Content = Texts.T("targets.check");
            CommandBindings.EnsureIconBeforeText(DownloadTargetWaitCheckButton, "refresh-cw");
            DownloadTargetWaitDiagnosticsButton.Content = Texts.T("feedback.open");
        }
        TrackFeedbackReturnFocus();
        DownloadTargetWaitBanner.IsVisible = true;
        DownloadTargetWaitCheckButton.IsEnabled = !_checkingDownloadTargets;
    }

    private async void OnDownloadTargetWaitCheckClick(object? sender, RoutedEventArgs e)
    {
        if (_isClosing || _checkingDownloadTargets) return;
        _checkingDownloadTargets = true;
        DownloadTargetWaitCheckButton.IsEnabled = false;
        try
        {
            await _session.CheckTargetsAsync();
        }
        catch (Exception error)
        {
            if (!_isClosing)
                ShowNotification(Texts.T("notification.error"), UserFacingError.Report(error, "Checking download targets"),
                    NotificationType.Error, operation: "targets.check");
        }
        finally
        {
            _checkingDownloadTargets = false;
            if (!_isClosing)
            {
                DownloadTargetWaitCheckButton.IsEnabled = true;
                RefreshDownloadTargetWaitBanner(_session.Projection.TargetWaitStates);
            }
        }
    }

    private void OnDownloadTargetWaitDiagnosticsClick(object? sender, RoutedEventArgs e) => ShowStatus(StatusSegment.Diagnostics);
}
