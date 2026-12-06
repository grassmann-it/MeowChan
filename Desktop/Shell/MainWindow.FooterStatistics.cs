using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private DesktopSessionProjection? _footerStatisticsProjection;
    private FooterActivity _footerActivity;
    private string? _footerOperationIcon;
    private (GalleryToolbarActionContent Content, TextBlock Value, string LabelKey)[]? _footerMetrics;

    private void RefreshFooterStatistics()
    {
        if (!_config.ShowFooterStatus)
        {
            _footerStatisticsProjection = null;
            return;
        }
        DesktopSessionProjection projection = _session.Projection;
        if (!ReferenceEquals(_footerStatisticsProjection, projection))
        {
            _footerActivity = FooterActivity.From(projection);
            _footerStatisticsProjection = projection;
        }

        DesktopSessionView view = projection.View;
        string stateKey = _isClosing ? "shell.stopping" : projection.IsPauseTransitioning ? "shell.pausing" : _importing ? "shell.importing" : view.State switch
        {
            DesktopSessionState.Ready => projection.IsPaused ? "shell.paused" : "shell.ready",
            DesktopSessionState.RecoveryFailed => "shell.recoveryFailed",
            DesktopSessionState.Stopping or DesktopSessionState.Stopped => "shell.stopping",
            _ => "shell.starting"
        };
        (int Done, int Total)? progress = StorageProgress;
        bool checking = (stateKey is "shell.ready" or "shell.paused") && (progress != null || _storageCheck != null);
        string progressText = checking && progress is { } storageProgress
            ? Texts.T("footer.statistics.progress", storageProgress.Done, storageProgress.Total) : string.Empty;
        string state = checking ? Texts.T("footer.statistics.storage") : Texts.T(stateKey);
        WorkspaceStatus.Text = state;
        WorkspaceStatusProgress.Text = progressText;
        WorkspaceStatusProgress.IsVisible = progressText.Length > 0;
        WorkspaceOperation.IsVisible = checking || stateKey != "shell.ready";

        string? startupError = _session.StartupError;
        string icon = checking ? "hard-drive" : string.IsNullOrWhiteSpace(startupError) ? "activity" : "x-circle";
        if (_footerOperationIcon != icon)
        {
            WorkspaceStatisticsIcon.Content = CommandBindings.NamedIcon(icon);
            _footerOperationIcon = icon;
        }

        List<string> details = [stateKey == "shell.starting" ? DownloadResultsPendingText
            : state + (progressText.Length > 0 ? " " + progressText : string.Empty)];
        if (!string.IsNullOrWhiteSpace(startupError) && startupError != state) details.Add(startupError);
        bool ready = view.State == DesktopSessionState.Ready;
        bool detailed = _config.FooterStatisticsDetailed;
        var concurrency = projection.MediaConcurrency;
        bool showLimit = ready && detailed && concurrency.DeferredSlots > 0
            && (_footerActivity.Queued > 0 || _footerActivity.Active > 0 || concurrency.Active > 0);
        ReadOnlySpan<long> values = [ready ? _footerActivity.Problems : 0, ready ? _footerActivity.Active : 0, ready ? _footerActivity.Queued : 0,
            showLimit ? concurrency.Effective : 0];
        _footerMetrics ??=
        [
            CreateFooterMetric("x-circle", "footer.statistics.problems"),
            CreateFooterMetric("download", "footer.statistics.active"),
            CreateFooterMetric("list", "footer.statistics.queued"),
            CreateFooterMetric("sliders", "footer.statistics.limit")
        ];
        for (int index = 0; index < _footerMetrics.Length; index++)
        {
            var (content, value, labelKey) = _footerMetrics[index];
            long count = values[index];
            content.IsVisible = count > 0;
            if (count <= 0) continue;
            content.Text = Texts.T(labelKey);
            content.AllowLabel = detailed;
            value.Text = count.ToString("N0", Texts.Culture);
        }
        WorkspaceCounts.IsVisible = WorkspaceCounts.Children.Any(child => child.IsVisible);

        if (ready)
        {
            if (_footerActivity.Problems > 0)
                details.Add(Texts.T("footer.statistics.problems") + " · " + _footerActivity.Problems.ToString("N0", Texts.Culture));
            details.Add(Texts.T("downloads.statusSummary", view.Threads.Count, view.Boards.Count, _footerActivity.Queued, _footerActivity.Active));
            if (concurrency.DeferredSlots > 0)
                details.Add(Texts.T("downloads.protectionDetails", concurrency.Configured, concurrency.Effective));
        }

        string label = string.Join(Environment.NewLine, details);
        ToolTip.SetTip(WorkspaceStatisticsButton, label);
        AutomationProperties.SetName(WorkspaceStatisticsButton, Texts.T("footer.statistics.open", Texts.T("nav.status")) + Environment.NewLine + label);
    }

    private (GalleryToolbarActionContent Content, TextBlock Value, string LabelKey) CreateFooterMetric(string icon, string labelKey)
    {
        var value = new TextBlock { Classes = { "tnum" }, VerticalAlignment = VerticalAlignment.Center }.CaptionText();
        StackPanel compact = new()
        {
            Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4,
            Children = { CommandBindings.NamedIcon(icon, 12), value }
        };
        var content = new GalleryToolbarActionContent(compact, string.Empty);
        WorkspaceCounts.Children.Add(content);
        return (content, value, labelKey);
    }

    private void OnFooterStatisticsClick(object? sender, RoutedEventArgs e) =>
        ShowStatus(_footerActivity.Problems > 0 || !string.IsNullOrWhiteSpace(_session.StartupError)
            ? StatusSegment.Diagnostics : StatusSegment.Statistics);

    private readonly record struct FooterActivity(long Active, long Queued, long Problems)
    {
        internal static FooterActivity From(DesktopSessionProjection projection)
        {
            DesktopSessionView view = projection.View;
            long active = 0, queued = 0, problems = projection.TargetWaitStates.Count;
            foreach (DesktopThreadEntry thread in view.Threads)
            {
                var snapshot = thread.Snapshot;
                active += snapshot.Downloads.Active;
                queued += snapshot.Downloads.Queued;
                if (snapshot.LastCheckFailure != null || snapshot.MediaFailures.Count > 0
                    || snapshot.Content?.CaptureFailure != null || snapshot.Content?.SelectionFailure != null
                    || snapshot.Work is { } work && work.Intent != MeowChan.Persistence.WorkIntent.Suppressed
                        && (work.ErrorMedia > 0 || work.CapturePending))
                    problems++;
            }
            foreach (DesktopBoardEntry board in view.Boards)
                if (board.Snapshot.LastCheckFailure != null) problems++;
            return new FooterActivity(active, queued, problems);
        }
    }
}
