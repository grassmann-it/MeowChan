using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Stats;
using Serilog;

namespace MeowChan;

// Status page (plan "Diagnose und Statistik", SM1/SM2): one main page with the segments Statistics and Diagnostics. The
// footer button and the menu entries open the segment used last (per profile, Config.StatusPageSegment); deep links (header
// graph, tray, Sources page, the recovery route, the old segment commands) choose their segment. The statistics segment needs
// an active session; the diagnostics segment is reachable after a failed recovery too.
public partial class MainWindow
{
    private StatusPage? _statusPage;
    private StatusSegment _desiredStatusSegment;
    private bool _statusSegmentLoaded;

    /// <summary>The Status page and its Diagnostics segment.</summary>
    internal StatusPage StatusPage
    {
        get
        {
            EnsureStatusPage();
            return _statusPage ?? throw new InvalidOperationException("The status page is not initialized.");
        }
    }

    /// <summary>The host of the diagnostics segment; smokes swap its content for a test page as they did with the old page host.</summary>
    internal ContentControl DiagnosticsPageHost => StatusPage.DiagnosticsHost;
    /// <summary>The host of the statistics segment.</summary>
    internal ContentControl StatisticsPageHost => StatusPage.StatisticsHost;
    /// <summary>The host of the performance monitor segment.</summary>
    internal ContentControl PerformancePageHost => StatusPage.PerformanceHost;

    /// <summary>The segment the Status page shows (or will show when it is opened next).</summary>
    internal StatusSegment StatusSegmentSelected => CurrentStatusSegment;
    internal bool DiagnosticsSegmentShown => _selectedPage == WorkspacePage.Status && CurrentStatusSegment == StatusSegment.Diagnostics;
    internal bool StatisticsSegmentShown => _selectedPage == WorkspacePage.Status && CurrentStatusSegment == StatusSegment.Statistics;
    internal bool PerformanceSegmentShown => _selectedPage == WorkspacePage.Status && CurrentStatusSegment == StatusSegment.Performance;

    // The saved choice is read once, lazily: the window's config is final by the time a page can be opened.
    private StatusSegment CurrentStatusSegment => EffectiveStatusSegment(DesiredStatusSegment);

    private StatusSegment DesiredStatusSegment
    {
        get
        {
            if (!_statusSegmentLoaded)
            {
                _desiredStatusSegment = _config.StatusPageSegment switch
                {
                    Config.StatusPageSegmentDiagnostics => StatusSegment.Diagnostics,
                    Config.StatusPageSegmentPerformance => StatusSegment.Performance,
                    _ => StatusSegment.Statistics
                };
                _statusSegmentLoaded = true;
            }
            return _desiredStatusSegment;
        }
    }

    private bool StatisticsSegmentAvailable => StatusPage.ResolveSegmentAvailability(_session.State, _isClosing).Statistics;
    private bool PerformanceSegmentAvailable => StatusPage.ResolveSegmentAvailability(_session.State, _isClosing).Performance;

    private StatusSegment EffectiveStatusSegment(StatusSegment requested) =>
        StatusPage.ResolveEffectiveSegment(requested, StatisticsSegmentAvailable, PerformanceSegmentAvailable);

    // The statistics segment is attached when first used.
    private void InitializeStatusPage()
    {
        _statusPage = new StatusPage();
        _statusPage.SegmentRequested += segment => SelectStatusSegment(segment, focusContent: false);
        _statusPage.CopySummaryRequested += summary => OpenActions.Start(() => CopyUrlsAsync([summary], message =>
            ShowNotification(Texts.T("nav.status"), message, NotificationType.Warning, operation: "status.copySummary")), "status.copySummary");
        _statusPage.ShowSegment(CurrentStatusSegment, DesiredStatusSegment);
        StatusPageHost.Content = _statusPage;
    }

    /// <summary>
    /// Opens the Status page on <paramref name="segment"/> (null: the segment used last) and, for the diagnostics, with the
    /// source filter preset to <paramref name="sourceId"/> when one is given. False while the window cannot navigate.
    /// </summary>
    internal bool ShowStatus(StatusSegment? segment = null, string? sourceId = null)
    {
        StatusSegment desired = segment ?? DesiredStatusSegment;
        StatusSegment target = EffectiveStatusSegment(desired);
        if (_selectedPage == WorkspacePage.Status)
        {
            if (WorkspaceCommandBusy || !CanSelectPage(WorkspacePage.Status)) return false;
            SelectStatusSegment(desired, focusContent: true);
        }
        else
        {
            StatusSegment previous = DesiredStatusSegment;
            if (StatisticsSegmentAvailable) _desiredStatusSegment = desired;
            if (!NavigateWorkspace(WorkspacePage.Status)) { _desiredStatusSegment = previous; return false; }
            if (StatisticsSegmentAvailable && target == desired) RememberStatusSegment(desired);
        }
        if (sourceId != null && target == StatusSegment.Diagnostics) _diagnosticsPage?.FilterSource(sourceId);
        return true;
    }

    /// <summary>Switches the shown Status page to <paramref name="segment"/>; a segment that cannot be shown keeps the current one.
    /// A choice on the segment bar keeps the focus on the bar (arrow keys move between the segments); a deep link focuses the content.</summary>
    private void SelectStatusSegment(StatusSegment segment, bool focusContent)
    {
        if (_isClosing) return;
        StatusSegment target = EffectiveStatusSegment(segment);
        if (_selectedPage != WorkspacePage.Status || WorkspaceCommandBusy)
        {
            _statusPage?.ShowSegment(CurrentStatusSegment, DesiredStatusSegment);
            return;
        }
        if (StatisticsSegmentAvailable)
        {
            _desiredStatusSegment = segment;
            if (target == segment) RememberStatusSegment(segment);
        }
        if (_statusPage?.EffectiveSegment == target)
        {
            _statusPage.ShowSegment(target, DesiredStatusSegment);
            if (focusContent) FocusStatusSegment();
            return;
        }
        ActivateStatusSegment(focusContent);
    }

    // Shows the current segment and does what entering it needs: the claim, the view, the data and (unless the segment bar
    // keeps it) the focus.
    private void ActivateStatusSegment(bool focusContent = true)
    {
        StatusSegment segment = CurrentStatusSegment;
        _statusPage?.ShowSegment(segment, DesiredStatusSegment);
        UpdateShellFeedbackActionVisibility();
        if (segment != StatusSegment.Statistics) _statisticsPage?.Deactivate();
        if (segment != StatusSegment.Diagnostics) _diagnosticsPage?.LeaveStatisticsFailures();
        if (segment != StatusSegment.Performance) _performancePage?.Deactivate();
        SyncStatusSegmentAvailability();
        UpdateSpeedSamplingState(); // the statistics segment claims samples while it is shown, and gives them up when left
        UpdatePerformanceSamplingState(); // the performance segment claims fine samples and UI updates while shown
        RefreshStatusRates();
        if (segment == StatusSegment.Diagnostics)
        {
            _diagnosticsPage?.ApplyWorkView(ConfiguredWorkView);
            RefreshDiagnosticPage();
        }
        else if (segment == StatusSegment.Performance)
        {
            EnsurePerformancePage();
            RefreshDiagnosticPage(); // the status line's counts
            ShowPerformancePage(focusContent: false);
        }
        else
        {
            EnsureStatisticsPage();
            RefreshDiagnosticPage(); // the status line's counts
            _statisticsPage?.ApplyWorkView(ConfiguredWorkView);
            ShowStatisticsPage(focusContent: false);
        }
        if (focusContent) FocusStatusSegment();
    }

    private void SyncStatusSegmentAvailability()
    {
        if (_statusPage == null) return;
        bool changed = _statusPage.EffectiveSegment != CurrentStatusSegment;
        _statusPage.ApplySegmentAvailability(StatisticsSegmentAvailable, PerformanceSegmentAvailable,
            recoveryFailed: _session.State == DesktopSessionState.RecoveryFailed);
        if (changed && _selectedPage == WorkspacePage.Status) ActivateStatusSegment(focusContent: false);
    }

    // The content of the shown segment takes the focus: the diagnostics table, or the statistics/performance page's own choice (after
    // layout, so the focus lands on a control that is already visible).
    private void FocusStatusSegment()
    {
        NavigationMethod method = WorkspaceFocusInput.Current;
        if (DiagnosticsSegmentShown) _diagnosticsPage?.FindControl<DataGrid>("DiagnosticsGrid")?.Focus(method);
        else if (StatisticsSegmentShown)
            Dispatcher.UIThread.Post(() => { if (!_isClosing && StatisticsSegmentShown) _statisticsPage?.FocusContent(method); }, DispatcherPriority.Input);
        else if (PerformanceSegmentShown)
            Dispatcher.UIThread.Post(() => { if (!_isClosing && PerformanceSegmentShown) _performancePage?.FocusContent(method); }, DispatcherPriority.Input);
    }

    // The segment used last is a per-profile view preference: the live copy at once, the write through the preference path.
    private void RememberStatusSegment(StatusSegment segment)
    {
        string value = segment switch
        {
            StatusSegment.Diagnostics => Config.StatusPageSegmentDiagnostics,
            StatusSegment.Performance => Config.StatusPageSegmentPerformance,
            _ => Config.StatusPageSegmentStatistics
        };
        if (_isClosing || _config.StatusPageSegment == value) return;
        _config.StatusPageSegment = value;
        _ = SaveStatusSegmentAsync(value);
    }

    private async System.Threading.Tasks.Task SaveStatusSegmentAsync(string value)
    {
        try { await _session.SaveViewPreferencesAsync(config => config.StatusPageSegment = value); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Log.Warning(error, "The last used Status segment could not be stored; the footer opens the default segment next time."); }
    }

    // The rates of the status line come from the hub only while something claims samples (the statistics segment or the
    // header graph); without a claim the line shows the counts alone instead of old numbers.
    private void RefreshStatusRates()
    {
        if (!SpeedSamplingWanted || _statusPage == null) return;
        if (_selectedPage == WorkspacePage.Status && _ioStats != null && IoStatsClaim == IoStatsVisibility.Window)
            _statusPage.ApplyRates(_ioStats.Live(withSeries: false).Rate); // P-093: no history read for the status line
        else _statusPage.ClearRates();
    }

    // The counts of the status line: the same session snapshot the diagnostics segment shows (active, waiting, problems).
    // The snapshot is handed back so the table takes it instead of building a second one for the same view.
    private DiagnosticsSnapshot? RefreshStatusCounts(DesktopSessionView view)
    {
        if (_statusPage == null) return null;
        DiagnosticsSnapshot snapshot = DiagnosticsSnapshot.From(view, _session.GetTargetWaitStates());
        _statusPage.ApplyCounts(snapshot.Active, snapshot.Queued, DiagnosticsPage.CountPrimaryProblems(snapshot));
        return snapshot;
    }

    /// <summary>The old page commands open their segment: a binding the user saved for them keeps working (no default gesture).</summary>
    private static StatusSegment? StatusSegmentFor(string commandId) => commandId switch
    {
        "navigation.statistics" => StatusSegment.Statistics,
        "navigation.diagnostics" => StatusSegment.Diagnostics,
        _ => null
    };

    private void OnStatusNavigationClick(object? sender, RoutedEventArgs e)
    {
        ToolsNavigationButton.Flyout?.Hide();
        if (ShowStatus()) RecordStartupInputAccepted(WorkspacePage.Status);
    }

    // The standard feedback action and the Sources page lead to the diagnostics segment.
    private void OnDiagnosticsNavigationClick(object? sender, RoutedEventArgs e)
    {
        ToolsNavigationButton.Flyout?.Hide();
        if (ShowStatus(StatusSegment.Diagnostics)) RecordStartupInputAccepted(WorkspacePage.Status);
    }

    private void DisposeStatusPage() => _statusPage?.EndLifetime();
}
