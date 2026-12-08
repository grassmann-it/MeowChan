using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan;

/// <summary>The three segments of the Status page, in the order of its segment bar.</summary>
internal enum StatusSegment { Statistics, Diagnostics, Performance }

/// <summary>
/// The Status page shows the segment bar and a page menu with the shared status summary. The segments themselves are <see cref="StatisticsPage"/>,
/// <see cref="DiagnosticsPage"/> and <see cref="PerformancePage"/>, which the window builds, feeds and hands over
/// (<see cref="AttachStatistics"/>, <see cref="AttachDiagnostics"/>, <see cref="AttachPerformance"/>).
/// The page owns no timer and holds no claim: which segment shows is the window's choice (<see cref="ShowSegment"/>),
/// and a click on the bar only asks for it (<see cref="SegmentRequested"/>).
/// </summary>
public partial class StatusPage : UserControl
{
    private StatusSegment _segment = StatusSegment.Statistics;
    private StatusSegment _desiredSegment = StatusSegment.Statistics;
    private bool _selecting;
    private bool _statisticsAvailable = true;
    private bool _performanceAvailable = true;
    private bool _recoveryFailed;
    private bool _sessionHasStartupError;
    private int _diagnosticsPrimaryProblems;
    private DiagnosticsPage? _diagnosticsPage;
    private bool _ended;
    private (long Active, long Waiting, int Problems)? _counts;
    private IoRates? _rates;
    private string? _strip;
    // The diagnostics tab shows its problem count as a badge (the chip language of the filter toggles), not as text in the name.
    // All three segment labels are plain TextBlocks centred the same way: a string header became an AccessText with the header presenter's
    // line height and stood 2 dip higher than the Diagnostics label next to it, which shares its row with the problem count.
    private readonly TextBlock _statisticsLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _diagnosticsLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _performanceLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _diagnosticsBadgeText = new() { Classes = { "chip-label" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _diagnosticsBadge;
    private readonly MenuItem _copySummary = new() { IsEnabled = false };

    public StatusPage()
    {
        InitializeComponent();
        var menu = new MenuFlyout { Items = { _copySummary }, Placement = PlacementMode.BottomEdgeAlignedRight };
        PopupToggle.BindFlyout(StatusMoreButton, menu);
        StatusMoreButton.Focusable = true;
        _copySummary.Icon = CommandBindings.NamedIcon("copy");
        _copySummary.Click += (_, _) =>
        {
            if (!_ended && _strip is { Length: > 0 } text) CopySummaryRequested?.Invoke(text);
        };
        _diagnosticsBadge = new Border { Classes = { "chip-badge", "chip-compact" }, Child = _diagnosticsBadgeText, VerticalAlignment = VerticalAlignment.Center, IsVisible = false, IsHitTestVisible = false };
        _diagnosticsBadgeText.Classes.Add("tnum");
        AutomationProperties.SetAccessibilityView(_diagnosticsBadge, AccessibilityView.Raw);
        StatisticsSegmentTab.Header = _statisticsLabel;
        DiagnosticsSegmentTab.Header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = WorkspaceMetrics.Space8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _diagnosticsLabel, _diagnosticsBadge }
        };
        PerformanceSegmentTab.Header = _performanceLabel;
        ShowSegment(_segment);
        ApplyLanguage();
        AttachedToVisualTree += (_, _) => Texts.Changed += OnLanguageChanged;
        DetachedFromVisualTree += (_, _) => Texts.Changed -= OnLanguageChanged;
    }

    /// <summary>A click or key on the segment bar asks the window for another segment; the window decides and calls <see cref="ShowSegment"/>.</summary>
    internal event Action<StatusSegment>? SegmentRequested;
    internal event Action<string>? CopySummaryRequested;

    internal StatusSegment Segment => _segment;
    internal StatusSegment DesiredSegment => _desiredSegment;
    internal StatusSegment EffectiveSegment => _segment;
    internal int DisplayedProblemCount => EffectiveProblemCount();
    internal TabControl Segments => StatusSegments;
    internal TabItem StatisticsTab => StatisticsSegmentTab;
    internal TabItem DiagnosticsTab => DiagnosticsSegmentTab;
    internal TabItem PerformanceTab => PerformanceSegmentTab;
    /// <summary>The hosts of the segments. Smokes may swap their content for a test page, as they did with the old page hosts.</summary>
    internal ContentControl StatisticsHost => StatisticsPageHost;
    internal ContentControl DiagnosticsHost => DiagnosticsPageHost;
    internal ContentControl PerformanceHost => PerformancePageHost;
    internal string StripText => _strip ?? string.Empty;

    /// <summary>
    /// Statistics and Performance open from frame 1 during Starting and Ready so users can inspect live metrics during startup;
    /// on RecoveryFailed, Stopping, Stopped, or closing both stay unavailable and Status falls back to Diagnostics (F2).
    /// </summary>
    internal static (bool Statistics, bool Performance) ResolveSegmentAvailability(DesktopSessionState state, bool closing)
    {
        bool available = !closing && state is DesktopSessionState.Starting or DesktopSessionState.Ready;
        return (available, available);
    }

    /// <summary>Computes the effective segment without overwriting the user's desired segment choice (F5).</summary>
    internal static StatusSegment ResolveEffectiveSegment(StatusSegment desired, bool statisticsAvailable, bool performanceAvailable) =>
        (desired == StatusSegment.Statistics && !statisticsAvailable)
        || (desired == StatusSegment.Performance && !performanceAvailable)
            ? StatusSegment.Diagnostics
            : desired;

    internal void AttachStatistics(StatisticsPage page)
    {
        page.SetHosted(true); // Status owns the level-one heading and the shared inset.
        StatisticsPageHost.Content = page;
    }

    internal void AttachDiagnostics(DiagnosticsPage page)
    {
        if (_diagnosticsPage != null)
            _diagnosticsPage.PrimaryProblemCountChanged -= OnDiagnosticsPrimaryProblemCountChanged;
        _diagnosticsPage = page;
        _diagnosticsPage.PrimaryProblemCountChanged += OnDiagnosticsPrimaryProblemCountChanged;
        DiagnosticsPageHost.Content = page;
        OnDiagnosticsPrimaryProblemCountChanged(page.PrimaryProblemCount);
    }

    internal void AttachPerformance(PerformancePage page)
    {
        page.SetHosted(true);
        PerformancePageHost.Content = page;
    }

    /// <summary>Shows <paramref name="segment"/> without raising <see cref="SegmentRequested"/>; forced Diagnostics fallback preserves <see cref="DesiredSegment"/>.</summary>
    internal void ShowSegment(StatusSegment segment)
    {
        bool isForcedFallback = segment == StatusSegment.Diagnostics && (!_statisticsAvailable || !_performanceAvailable)
            && _desiredSegment != StatusSegment.Diagnostics;
        ShowSegment(segment, isForcedFallback ? _desiredSegment : segment);
    }

    /// <summary>Shows <paramref name="effective"/> while tracking <paramref name="desired"/> separately so fallback never discards the user's choice.</summary>
    internal void ShowSegment(StatusSegment effective, StatusSegment desired)
    {
        _desiredSegment = desired;
        _segment = effective;
        _selecting = true;
        try { StatusSegments.SelectedIndex = (int)effective; }
        finally { _selecting = false; }
        StatisticsPageHost.IsVisible = effective == StatusSegment.Statistics;
        DiagnosticsPageHost.IsVisible = effective == StatusSegment.Diagnostics;
        PerformancePageHost.IsVisible = effective == StatusSegment.Performance;
    }

    internal void SetDesiredSegment(StatusSegment desired) => _desiredSegment = desired;

    /// <summary>Updates segment availability and RecoveryFailed tooltip context together.</summary>
    internal void ApplySegmentAvailability(bool statisticsAvailable, bool performanceAvailable, bool recoveryFailed)
    {
        _recoveryFailed = recoveryFailed;
        SetStatisticsAvailable(statisticsAvailable);
        SetPerformanceAvailable(performanceAvailable);
    }

    /// <summary>Ensures a session startup error guarantees a non-zero Diagnostics badge even before all callers count it (F4).</summary>
    internal void ApplySessionStartupError(bool hasStartupError)
    {
        if (_ended || _sessionHasStartupError == hasStartupError) return;
        int before = EffectiveProblemCount();
        _sessionHasStartupError = hasStartupError;
        if (EffectiveProblemCount() != before)
        {
            ApplySegmentHeaders();
            RenderStrip();
        }
    }

    private void OnDiagnosticsPrimaryProblemCountChanged(int count)
    {
        if (_ended || _diagnosticsPrimaryProblems == count) return;
        int before = EffectiveProblemCount();
        _diagnosticsPrimaryProblems = count;
        if (EffectiveProblemCount() != before)
        {
            ApplySegmentHeaders();
            RenderStrip();
        }
    }

    private int EffectiveProblemCount()
    {
        int reported = _counts?.Problems ?? 0;
        int minimum = Math.Max(_diagnosticsPrimaryProblems, _sessionHasStartupError ? 1 : 0);
        return Math.Max(reported, minimum);
    }

    /// <summary>The statistics segment needs a restored session (the hub); before that, as after a failed recovery, only
    /// the diagnostics can be chosen.</summary>
    internal void SetStatisticsAvailable(bool available)
    {
        _statisticsAvailable = available;
        if (StatisticsSegmentTab.IsEnabled != available) StatisticsSegmentTab.IsEnabled = available;
        ApplyStatisticsHelp();
    }

    /// <summary>The live performance segment needs a restored session; before that only Diagnostics can be chosen.</summary>
    internal void SetPerformanceAvailable(bool available)
    {
        _performanceAvailable = available;
        if (PerformanceSegmentTab.IsEnabled != available) PerformanceSegmentTab.IsEnabled = available;
        ApplyPerformanceHelp();
    }

    /// <summary>The counts of the session projection: active and waiting transfers, current problems (the diagnostics count).</summary>
    internal void ApplyCounts(long active, long waiting, int problems)
    {
        if (_ended) return;
        int before = EffectiveProblemCount();
        _counts = (active, waiting, problems);
        if (EffectiveProblemCount() != before) ApplySegmentHeaders();
        RenderStrip();
    }

    /// <summary>The current rates of the hub, while something holds a claim on it (the statistics segment or the header graph).</summary>
    internal void ApplyRates(IoRates rate)
    {
        if (_ended) return;
        _rates = rate;
        RenderStrip();
    }

    /// <summary>No claim, no fresh rates: the line drops them instead of showing old numbers.</summary>
    internal void ClearRates()
    {
        if (_ended || _rates == null) return;
        _rates = null;
        RenderStrip();
    }

    internal void EndLifetime()
    {
        _ended = true;
        Texts.Changed -= OnLanguageChanged;
        if (_diagnosticsPage != null)
        {
            _diagnosticsPage.PrimaryProblemCountChanged -= OnDiagnosticsPrimaryProblemCountChanged;
            _diagnosticsPage = null;
        }
    }

    /// <summary>The status line: "Active 3 · Waiting 41 · Problems 2", followed by "Down 2.4 MiB/s · Write 1.9 MiB/s" (the header's words) while rates are known.</summary>
    internal static string ComposeStrip(long active, long waiting, int problems, IoRates? rate)
    {
        string counts = Texts.T("status.strip", active, waiting, problems);
        return rate is { } value
            ? counts + " · " + Texts.T("status.strip.rates", Texts.T("stats.header.down"), ByteUnits.Rate(value.NetDown), Texts.T("stats.header.write"), ByteUnits.Rate(value.DiskWrite))
            : counts;
    }

    /// <summary>The name of the diagnostics segment as text: its name, with the number of current problems when there are any
    /// (the tab shows the count as a badge; this is its accessible name).</summary>
    internal static string DiagnosticsHeader(int problems) =>
        problems > 0 ? Texts.T("status.segment.diagnosticsCount", problems) : Texts.T("nav.diagnostics");

    private void RenderStrip()
    {
        string text = _counts is { } counts ? ComposeStrip(counts.Active, counts.Waiting, EffectiveProblemCount(), _rates) : string.Empty;
        if (string.Equals(text, _strip, StringComparison.Ordinal)) return;
        _strip = text;
        string name = Texts.T("workview.pageActions", StatusPageHeader.PageName);
        ToolTip.SetTip(StatusMoreButton, text.Length > 0 ? name + Environment.NewLine + text : name);
        AutomationProperties.SetHelpText(StatusMoreButton, text);
        _copySummary.IsEnabled = text.Length > 0;
    }

    // Each tab carries its segment description or the reason the segment is unavailable.
    private void ApplyStatisticsHelp()
    {
        string reason = _statisticsAvailable ? Texts.T("stats.subtitle")
            : _recoveryFailed ? SettingsStatusEarlyCatalog.T("status.early.statisticsRecoveryUnavailable")
            : Texts.T("status.statisticsUnavailable");
        ToolTip.SetTip(StatisticsSegmentTab, reason);
        ToolTip.SetShowOnDisabled(StatisticsSegmentTab, true);
        AutomationProperties.SetHelpText(StatisticsSegmentTab, reason);
    }

    private void ApplyPerformanceHelp()
    {
        string reason = _performanceAvailable ? Texts.T("perf.subtitle")
            : _recoveryFailed ? SettingsStatusEarlyCatalog.T("status.early.performanceRecoveryUnavailable")
            : Texts.T("status.performanceUnavailable");
        ToolTip.SetTip(PerformanceSegmentTab, reason);
        ToolTip.SetShowOnDisabled(PerformanceSegmentTab, true);
        AutomationProperties.SetHelpText(PerformanceSegmentTab, reason);
    }

    private void ApplySegmentHeaders()
    {
        _statisticsLabel.Text = Texts.T("nav.statistics");
        AutomationProperties.SetName(StatisticsSegmentTab, _statisticsLabel.Text);
        int problems = EffectiveProblemCount();
        _diagnosticsLabel.Text = Texts.T("nav.diagnostics");
        _diagnosticsBadgeText.Text = problems.ToString(Texts.Culture);
        _diagnosticsBadge.IsVisible = problems > 0;
        _diagnosticsBadge.Classes.Set("workspace-status-warning", problems > 0);
        // The badge alone is not read as a name: the tab's accessible name is the sentence with the count.
        AutomationProperties.SetName(DiagnosticsSegmentTab, DiagnosticsHeader(problems));
        _performanceLabel.Text = Texts.T("nav.performance");
        AutomationProperties.SetName(PerformanceSegmentTab, _performanceLabel.Text);
    }

    private void ApplyLanguage()
    {
        string pageName = Texts.T("nav.status");
        StatusPageHeader.PageName = pageName;
        AutomationProperties.SetName(this, pageName);
        WorkspaceIcons.MakeSquare(StatusMoreButton, WorkspaceIcons.More, Texts.T("workview.pageActions", pageName));
        _copySummary.Header = Texts.T("status.copySummary");
        AutomationProperties.SetName(StatusSegments, Texts.T("status.segments"));
        ApplySegmentHeaders();
        ApplyStatisticsHelp();
        ApplyPerformanceHelp();
        _strip = null;
        RenderStrip();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_ended) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e)); return; }
        ApplyLanguage();
    }

    private void OnSegmentSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_selecting || _ended || !ReferenceEquals(e.Source, StatusSegments)) return;
        int index = StatusSegments.SelectedIndex;
        if (index is < 0 or > 2) return;
        StatusSegment requested = (StatusSegment)index;
        if (requested == _segment) return;
        // The window may refuse (statistics before a restored session); then the bar returns to the shown segment.
        SegmentRequested?.Invoke(requested);
        if (_segment != requested) ShowSegment(_segment);
    }
}
