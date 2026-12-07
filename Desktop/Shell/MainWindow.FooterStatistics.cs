using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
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
    private (Button Button, TextBlock Value, TextBlock Label, string LabelKey)[]? _footerMetrics;

    private void RefreshStatusDisplays(bool replanFooter = true)
    {
        if (!_config.ShowTitleBarStatus && !_config.ShowFooterStatus)
        {
            _footerStatisticsProjection = null;
            ApplyHeaderMonitorVisibility(replanFooter);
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
        string progressText = checking && progress is { Done: > 0, Total: > 0 } storageProgress
            ? Texts.T("footer.statistics.progress", storageProgress.Done, storageProgress.Total) : string.Empty;
        string? startupError = _session.StartupError;
        if (_config.ShowTitleBarStatus) RefreshTitleBarStatus(projection, progressText, startupError);
        if (_config.ShowFooterStatus)
        {
            string state = checking ? Texts.T("footer.statistics.storage") : Texts.T(stateKey);
            RefreshFooterStatistics(projection, stateKey, state, checking, progressText, startupError);
        }
        ApplyHeaderMonitorVisibility(replanFooter);
    }

    private void RefreshTitleBarStatus(DesktopSessionProjection projection, string progress, string? startupError)
    {
        bool ready = projection.View.State == DesktopSessionState.Ready;
        long active = ready ? _footerActivity.Active : 0;
        bool hasStartupError = !string.IsNullOrWhiteSpace(startupError);
        long problems = (ready ? _footerActivity.Problems : 0) + (hasStartupError ? 1 : 0);
        string? activeTip = active > 0 ? Texts.Count("footer.statistics.active.count", active) : null;
        if (activeTip != null)
        {
            if (_footerActivity.Queued > 0)
                activeTip += Environment.NewLine + Texts.Count("footer.statistics.queued.count", _footerActivity.Queued);
            var concurrency = projection.MediaConcurrency;
            if (concurrency.DeferredSlots > 0)
                activeTip += Environment.NewLine + Texts.T("downloads.protectionDetails", concurrency.Configured, concurrency.Effective);
        }
        string? problemsTip = problems > 0 ? Texts.Count("footer.statistics.problems.count", problems) : null;
        if (hasStartupError) problemsTip += Environment.NewLine + startupError;
        SetTitleBarBadge(TitleBarActiveDownloads, "download", active > 0 ? active.ToString("N0", Texts.Culture) : string.Empty, activeTip);
        SetTitleBarBadge(TitleBarStorageProgress, "hard-drive", progress,
            progress.Length > 0 ? Texts.T("footer.statistics.storage") + " " + progress : null);
        SetTitleBarBadge(TitleBarProblems, "x-circle", problems > 0 ? problems.ToString("N0", Texts.Culture) : string.Empty, problemsTip);
    }

    private static void SetTitleBarBadge(Button button, string icon, string value, string? tip)
    {
        button.IsVisible = tip != null;
        if (tip == null) return;
        if (button.Content is not IconLabel content)
        {
            var label = new TextBlock { Classes = { "tnum" } }.CaptionText();
            Control glyph = CommandBindings.FollowLabel(CommandBindings.NamedIcon(icon, (int)WorkspaceMetrics.IconCompact), label);
            content = new IconLabel(glyph, label)
            {
                LabelGap = WorkspaceMetrics.IconTextGapCompact, IsHitTestVisible = false
            };
            AutomationProperties.SetAccessibilityView(content, AccessibilityView.Raw);
            button.Content = content;
        }
        content.Text = value;
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
    }

    private void OnTitleBarProblemsClick(object? sender, RoutedEventArgs e) => ShowStatus(StatusSegment.Diagnostics);

    private void RefreshFooterStatistics(DesktopSessionProjection projection, string stateKey, string state, bool checking,
        string progressText, string? startupError)
    {
        DesktopSessionView view = projection.View;
        WorkspaceStatus.Text = state;
        WorkspaceStatusProgress.Text = progressText;
        WorkspaceStatusProgress.IsVisible = progressText.Length > 0;
        WorkspaceOperation.IsVisible = checking || stateKey != "shell.ready";

        string icon = checking ? "hard-drive" : string.IsNullOrWhiteSpace(startupError) ? "activity" : "x-circle";
        if (_footerOperationIcon != icon)
        {
            WorkspaceStatisticsButton.Content = CommandBindings.NamedIcon(icon, (int)WorkspaceMetrics.IconCompact);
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
            CreateFooterMetric("x-circle", "footer.statistics.problems", (_, _) => ShowStatus(StatusSegment.Diagnostics)),
            CreateFooterMetric("download", "footer.statistics.active", OnDownloadsNavigationClick),
            CreateFooterMetric("list", "footer.statistics.queued", OnDownloadsNavigationClick),
            CreateFooterMetric("sliders", "footer.statistics.limit", (_, _) => ShowStatus(StatusSegment.Statistics))
        ];
        for (int index = 0; index < _footerMetrics.Length; index++)
        {
            var (button, value, shortLabel, labelKey) = _footerMetrics[index];
            long count = values[index];
            button.IsVisible = count > 0;
            if (count <= 0) continue;
            shortLabel.Text = Texts.T(labelKey);
            shortLabel.IsVisible = detailed;
            value.Text = count.ToString("N0", Texts.Culture);
            string tip = Texts.Count(labelKey + ".count", count);
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, tip);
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
        ToolTip.SetTip(WorkspaceOperation, label);
        AutomationProperties.SetName(WorkspaceStatisticsButton, Texts.T("footer.statistics.open", Texts.T("nav.status")) + Environment.NewLine + label);
    }

    private (Button Button, TextBlock Value, TextBlock Label, string LabelKey) CreateFooterMetric(string icon, string labelKey,
        EventHandler<RoutedEventArgs> click)
    {
        var value = new TextBlock { Classes = { "tnum" }, VerticalAlignment = VerticalAlignment.Center }.CaptionText();
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center }.CaptionText();
        Control glyph = CommandBindings.NamedIcon(icon, (int)WorkspaceMetrics.IconCompact);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        StackPanel compact = new()
        {
            Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.IconTextGapCompact,
            Children = { glyph, value }
        };
        FooterStatisticsLine content = new() { IsHitTestVisible = false, Children = { compact, label } };
        AutomationProperties.SetAccessibilityView(content, AccessibilityView.Raw);
        Button button = new()
        {
            Classes = { "nav", "tip-above" }, Padding = new Thickness(4, 2), MinHeight = 0, MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center, Content = content
        };
        button.Click += click;
        ToolTip.SetShowOnDisabled(button, true);
        WorkspaceCounts.Children.Add(button);
        return (button, value, label, labelKey);
    }

    private double FooterStatisticsMinimumWidth()
    {
        if (!WorkspaceStatisticsGroup.IsVisible) return 0;
        WorkspaceCounts.Measure(Size.Infinity);
        WorkspaceOperation.Measure(Size.Infinity);
        double iconWidth = WorkspaceMetrics.IconCompact + WorkspaceStatisticsButton.Padding.Left + WorkspaceStatisticsButton.Padding.Right
            + WorkspaceStatisticsButton.BorderThickness.Left + WorkspaceStatisticsButton.BorderThickness.Right;
        double countsWidth = WorkspaceCounts.IsVisible ? WorkspaceCounts.CompactWidth : 0;
        double stateWidth = WorkspaceOperation.IsVisible ? WorkspaceOperation.FirstItemWidth : 0;
        return Math.Ceiling(iconWidth + WorkspaceStatisticsGroup.ColumnSpacing + Math.Max(countsWidth, stateWidth));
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
