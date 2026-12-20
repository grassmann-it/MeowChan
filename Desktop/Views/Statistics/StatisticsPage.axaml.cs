using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.Http;

namespace MeowChan;

/// <summary>
/// The statistics page: the current rates, one history graph each for network, disk writing and disk reading, and a table per source. It only shows
/// what the window hands it through <see cref="Apply"/>; it owns no sampling timer and holds no claim on the hub, so a page nobody
/// looks at costs nothing.
/// </summary>
public partial class StatisticsPage : UserControl, IDisposable
{
    private readonly List<StatisticsRow> _rows = [];
    private readonly ObservableCollection<StatisticsRow> _visibleRows = [];
    private readonly IDisposable _pageKeyContext;
    private IoStatsHub? _hub;
    private Func<string, string?>? _sourceName;
    private Func<bool>? _canApplySnapshot;
    private IoStatsSnapshot? _last;
    private string? _netGraphName, _writeGraphName, _readGraphName;
    private bool _resetting;
    private string? _resetStatusKey;
    private bool _ended;
    private IDisposable? _statusHide;
    private bool _restoreResetFocus;
    private long _resetFocusGeneration;
    private long _layoutFocusGeneration;
    private bool _hosted;

    public StatisticsPage()
    {
        // Keep defaults active here when a saved binding only displaces them in another context.
        _pageKeyContext = KeyContextHost.Install(this, _ => "statistics");
        InitializeComponent();
        StatisticsActions.UseLabelPlan(WorkViewPolicy.StatisticsLabels);
        NetworkRatesIcon.Content = CommandBindings.IconFromKey("globe", deferMask: true);
        DiskRatesIcon.Content = CommandBindings.IconFromKey("hard-drive", deferMask: true);
        RequestRateIcon.Content = CommandBindings.IconFromKey("activity", deferMask: true);
        NetGraph.FitHistoryToSamples = DiskWriteGraph.FitHistoryToSamples = DiskReadGraph.FitHistoryToSamples = true;
        StatisticsGrid.ItemsSource = _visibleRows;
        StatisticsCompactList.ItemsSource = _visibleRows;
        // The total row is set off by a rule above it (style stats-total-row in the markup).
        StatisticsGrid.LoadingRow += (_, e) => e.Row.Classes.Set("stats-total-row", e.Row.DataContext is StatisticsRow { IsTotal: true });
        // A click on an error count (table cell or compact details) asks for the problems of that source.
        AddHandler(Button.ClickEvent, OnErrorLinkClick);
        InitializeRowMenus();
        // The confirmation is the shared popover: the platform's button order (the loud answer where the platform puts the primary one)
        // and the open state on the Reset button, which opens the flyout itself (so it is tracked, not bound as Button.Flyout).
        ResetConfirmActions.Children.Clear();
        foreach (Control control in DialogFooter.Order(ConfirmResetButton, [CancelResetButton])) ResetConfirmActions.Children.Add(control);
        ConfirmPopover.Track(ResetStatisticsButton, ResetConfirmation);
        ApplyLanguage();
        ApplyCurrentRates(null);
        AttachedToVisualTree += (_, _) =>
        {
            Texts.Changed += OnLanguageChanged;
            if (_hosted) ApplyHostedMargin();
        };
        DetachedFromVisualTree += (_, _) => Texts.Changed -= OnLanguageChanged;
        ThemeRuntime.FollowApplied(this, () =>
        {
            if (!_ended && _hosted) ApplyHostedMargin();
        });
    }

    /// <summary>Hosted in the Status page, which already has the page title, hint and status line: the page then shows no title
    /// of its own and sits right under the segment bar. The sides keep the page inset, so the content stays in line with the
    /// container's head and bar.</summary>
    internal void SetHosted(bool hosted)
    {
        _hosted = hosted;
        StatisticsHeader.IsVisible = !hosted;
        ApplyHostedMargin();
    }

    private void ApplyHostedMargin()
    {
        if (!_hosted)
        {
            StatisticsContent[!Layoutable.MarginProperty] = new DynamicResourceExtension(WorkspaceTokens.InsetPage);
            return;
        }
        StatisticsContent[!Layoutable.MarginProperty] = new DynamicResourceExtension(WorkspaceTokens.InsetHostedPage);
    }

    /// <summary>Raised with the exact transport failures represented by the clicked counter.</summary>
    internal event Action<string?, IReadOnlyList<TransferFailure>>? DiagnosticsRequested;

    /// <summary>Connects the hub the Reset button clears and the lookup that turns a source id into its display name.</summary>
    internal void Attach(IoStatsHub hub, Func<string, string?>? sourceName, Func<bool>? canApplySnapshot = null)
    {
        _hub = hub;
        _sourceName = sourceName;
        _canApplySnapshot = canApplySnapshot;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || _ended) return;
        _ended = true;
        _pageKeyContext.Dispose();
        _gridMenu?.Dispose();
        _compactMenu?.Dispose();
        _statusHide?.Dispose();
        ResetConfirmation.Hide();
        Texts.Changed -= OnLanguageChanged;
    }

    private Flyout ResetConfirmation => (Flyout)FlyoutBase.GetAttachedFlyout(ResetStatisticsButton)!;

    internal bool IsResetConfirmationOpen => ResetConfirmation.IsOpen;
    internal Button ResetButton => ResetStatisticsButton;
    /// <summary>Whether the user can reach Reset right now: on the bar, or behind the bar's More button.</summary>
    internal bool ResetIsReachable => ResetStatisticsButton.IsEffectivelyVisible
        || StatisticsActions.OverflowHost?.Children.Contains(ResetStatisticsButton) == true && StatisticsActions.More is { IsEffectivelyVisible: true };
    internal Button ConfirmButton => ConfirmResetButton;
    internal Button CancelButton => CancelResetButton;
    internal DataGrid RowsGrid => StatisticsGrid;
    internal Border LoadNotice => LoadNoticePanel;
    internal Border PersistError => PersistErrorPanel;
    internal MeowChan.Desktop.Controls.IoGraph Graph => NetGraph;
    internal MeowChan.Desktop.Controls.IoGraph WriteGraph => DiskWriteGraph;
    internal MeowChan.Desktop.Controls.IoGraph ReadGraph => DiskReadGraph;

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_ended) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e)); return; }
        ApplyLanguage();
        if (_last != null) Apply(_last);
    }

    private void ApplyLanguage()
    {
        StatisticsTitle.Text = Texts.T("nav.statistics");
        ToolTip.SetTip(StatisticsTitle, Texts.T("stats.subtitle"));
        AutomationProperties.SetHelpText(StatisticsTitle, Texts.T("stats.subtitle"));
        foreach (TextBlock end in new[] { HistoryEnd, WriteHistoryEnd, ReadHistoryEnd }) end.Text = Texts.T("stats.now");
        HistoryEmpty.Text = Texts.T("stats.sources.empty");
        if (_resetStatusKey != null) StatisticsStatus.Text = Texts.T(_resetStatusKey);
        NetworkRatesTitle.Text = IoStatsDisplay.NetworkTitle();
        NetCaption.Text = Texts.T("stats.header.down");
        NetUpCaption.Text = Texts.T("stats.header.up");
        DiskRatesTitle.Text = IoStatsDisplay.DiskTitle();
        DiskReadCaption.Text = Texts.T("stats.header.read");
        DiskWriteCaption.Text = Texts.T("stats.header.write");
        string[] rateSamples = ByteUnits.RateWidthSamples(fixedDecimals: false, Texts.Culture.NumberFormat.NumberDecimalSeparator).ToArray();
        NetValue.ReserveTexts = NetUpValue.ReserveTexts = DiskReadValue.ReserveTexts = DiskWriteValue.ReserveTexts = rateSamples;
        RequestsTitle.Text = Texts.T("stats.metric.requests");
        RequestsCaption.Text = Texts.T("stats.requestsPerSecond");
        NetTitle.Text = Texts.T("stats.metric.net");
        DiskWriteTitle.Text = Texts.T("stats.metric.diskWrite");
        DiskReadTitle.Text = Texts.T("stats.metric.diskRead");
        // The graph titles trim with an ellipsis beside their scale in a narrow page: the full title stays the tooltip.
        foreach (TextBlock title in new[] { NetTitle, DiskWriteTitle, DiskReadTitle }) ToolTip.SetTip(title, title.Text);
        SourcesTitle.Text = Texts.T("stats.sources.title");
        SourcesEmpty.Text = Texts.T("stats.sources.empty");
        StatisticsHelpButton.HelpTextOverride = Texts.T("stats.footnote");
        ResetStatisticsButton.Content = Texts.T("stats.reset");
        CommandBindings.EnsureIconBeforeText(ResetStatisticsButton, "rotate-ccw", opensMenu: true);
        CommandBindings.BindExisting(ResetStatisticsButton, StatisticsRowMenu.Reset);
        string resetTip = CommandBindings.Tooltip(StatisticsRowMenu.Reset);
        ToolTip.SetTip(ResetStatisticsButton, resetTip);
        AutomationProperties.SetHelpText(ResetStatisticsButton, resetTip);
        StatisticsActions.RefreshOverflowLabel();
        ResetConfirmTitle.Text = Texts.T("stats.reset");
        OverlayFrame.MakeClose(ResetConfirmClose, Texts.T("stats.reset.cancel"));
        ResetQuestion.Text = Texts.T("stats.reset.question");
        ConfirmResetButton.Content = Texts.T("stats.reset.confirm");
        CancelResetButton.Content = Texts.T("stats.reset.cancel");
        AutomationProperties.SetName(StatisticsGrid, Texts.T("stats.sources.title"));
        CompactSourceHeader.Text = Texts.T("stats.col.source");
        CompactRateHeader.Text = Texts.T("stats.col.rate");
        CompactSessionHeader.Text = Texts.T("stats.col.session");
        CompactErrorsHeader.Text = Texts.T("stats.col.errors");
        foreach (TextBlock header in new[] { CompactSourceHeader, CompactRateHeader, CompactSessionHeader, CompactErrorsHeader })
            ToolTip.SetTip(header, header.Text);
        SetHeader(StatisticsGrid.Columns[0], "stats.col.source", left: true);
        SetHeader(StatisticsGrid.Columns[1], "stats.col.rate");
        SetHeader(StatisticsGrid.Columns[2], "stats.col.session");
        SetHeader(StatisticsGrid.Columns[3], "stats.col.today");
        SetRetainedHeader(_last?.RetentionDays ?? Config.StatsRetentionDaysDefault);
        SetHeader(StatisticsGrid.Columns[5], "stats.col.diskWritten");
        SetHeader(StatisticsGrid.Columns[6], "stats.col.diskRead");
        SetHeader(StatisticsGrid.Columns[7], "stats.col.requests");
        SetHeader(StatisticsGrid.Columns[8], "stats.col.errors");
    }

    // The number of days decides the form ("1 day", "30 days").
    private void SetRetainedHeader(int days) => SetHeaderText(StatisticsGrid.Columns[4], Texts.Count("stats.col.retained", days), left: false);

    private static void SetHeader(DataGridColumn column, string key, bool left = false) =>
        SetHeaderText(column, Texts.T(key), left);

    private static void SetHeaderText(DataGridColumn column, string text, bool left)
    {
        var header = new TextBlock
        {
            Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, TextTrimming = Avalonia.Media.TextTrimming.None,
            TextAlignment = left ? Avalonia.Media.TextAlignment.Left : Avalonia.Media.TextAlignment.Right,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(header, text);
        column.Header = header;
    }

    /// <summary>Shows a snapshot of the hub. Only changed texts and rows are touched.</summary>
    internal void Apply(IoStatsSnapshot snapshot)
    {
        if (_ended || _canApplySnapshot?.Invoke() == false) return;
        bool retentionChanged = _last == null || _last.RetentionDays != snapshot.RetentionDays;
        _last = snapshot;
        if (retentionChanged) SetRetainedHeader(snapshot.RetentionDays);

        ApplyCurrentRates(snapshot.HasFreshSample ? snapshot.Rate : null);

        int interval = _hub?.Options.SampleIntervalMs ?? Config.StatsSampleIntervalMsDefault;
        NetGraph.SetSeries(snapshot.Series);
        DiskWriteGraph.SetSeries(snapshot.Series);
        DiskReadGraph.SetSeries(snapshot.Series);
        string seconds = IoStatsDisplay.HistorySecondsText(NetGraph.WindowIntervals, interval);
        HistoryTitle.Text = Texts.T("stats.history", seconds);
        string start = NetGraph.WindowIntervals > 0 ? Texts.T("perf.span.seconds", seconds) : string.Empty;
        string now = Texts.T("stats.now");
        foreach (TextBlock text in new[] { HistoryStart, WriteHistoryStart, ReadHistoryStart }) text.Text = start;
        foreach (TextBlock text in new[] { HistoryEnd, WriteHistoryEnd, ReadHistoryEnd }) text.Text = now;
        ApplyGraph(NetGraph, NetScale, "stats.metric.net", seconds, ref _netGraphName);
        ApplyGraph(DiskWriteGraph, DiskWriteScale, "stats.metric.diskWrite", seconds, ref _writeGraphName);
        ApplyGraph(DiskReadGraph, DiskReadScale, "stats.metric.diskRead", seconds, ref _readGraphName);
        ApplyAxis(NetGraph, ScaleTop, ScaleHalf);
        ApplyAxis(DiskWriteGraph, WriteScaleTop, WriteScaleHalf);
        ApplyAxis(DiskReadGraph, ReadScaleTop, ReadScaleHalf);
        bool hasTraffic = NetGraph.HasTraffic;
        // Retain the width that was actually arranged before hiding the peak. A fixed DIP floor
        // only works for one label/font: longer translations and larger values would still make
        // the Auto column collapse on reset and reflow the history bar. Before the first layout there
        // is no visible column to preserve; later zero snapshots must not erase the retained width.
        if (!hasTraffic && PeakText.IsVisible)
            PeakSlot.MinWidth = Math.Max(PeakSlot.MinWidth, PeakSlot.Bounds.Width);
        PeakText.Text = hasTraffic ? Texts.T("stats.peak", ByteUnits.Rate(NetGraph.TrafficPeak)) : string.Empty;
        PeakText.IsVisible = hasTraffic;
        NetGraph.IsVisible = NetScale.IsVisible = hasTraffic;
        HistoryEmpty.IsVisible = !hasTraffic;
        DiskWriteHistory.IsVisible = DiskWriteGraph.HasTraffic;
        DiskReadHistory.IsVisible = DiskReadGraph.HasTraffic;

        ApplyRows(IoStatsRows.Build(snapshot, _sourceName));
        SourcesEmpty.IsVisible = snapshot.Sources.Count == 0;
        ShowNotice(LoadNoticePanel, LoadNoticeText, _hub?.LoadNotice is { Length: > 0 } notice ? Texts.T("stats.notice", notice) : null);
        ShowNotice(PersistErrorPanel, PersistErrorText, _hub?.LastPersistError is { Length: > 0 } error ? Texts.T("stats.persistError", error) : null);
    }

    private void ApplyCurrentRates(IoRates? rates)
    {
        if (rates is not { } current)
        {
            NetValue.Text = NetUpValue.Text = DiskReadValue.Text = DiskWriteValue.Text = RequestsValue.Text = "\u2014";
            return;
        }

        NetValue.Text = ByteUnits.Rate(current.NetDown);
        NetUpValue.Text = ByteUnits.Rate(current.NetUp);
        DiskReadValue.Text = ByteUnits.Rate(current.DiskRead);
        DiskWriteValue.Text = ByteUnits.Rate(current.DiskWrite);
        RequestsValue.Text = IoStatsDisplay.RequestRate(current.Requests);
    }

    internal const double ThreeColumnRatesWidth = 660;
    internal const double TwoColumnRatesWidth = 440;
    internal const double CompactRatesWidth = 950;

    internal static int ResolveRateColumns(double width) => width switch
    {
        >= ThreeColumnRatesWidth => 3,
        >= TwoColumnRatesWidth => 2,
        _ => 1
    };

    // Breakpoints use the width inside the section, so changes in live values never reflow the cards.
    private void OnCurrentRatesSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        CurrentRates.Columns = ResolveRateColumns(width);
        CurrentRates.Classes.Set("stats-card-compact", width < CompactRatesWidth);
    }

    // The vertical axis of a graph: the scale at the top and half of it, only while the graph shows traffic (an idle graph has no scale to read).
    private static void ApplyAxis(MeowChan.Desktop.Controls.IoGraph graph, TextBlock top, TextBlock half)
    {
        bool traffic = graph.HasTraffic;
        top.IsVisible = traffic;
        half.IsVisible = traffic;
        top.Text = ByteUnits.Rate(graph.Peak);
        half.Text = ByteUnits.Rate(graph.Peak / 2);
    }

    // Each source has its own scale and uses the same elapsed time in its accessible name.
    private static void ApplyGraph(MeowChan.Desktop.Controls.IoGraph graph, TextBlock scaleText, string metricKey, string seconds, ref string? name)
    {
        string scale = ByteUnits.Rate(graph.Peak);
        string text = graph.HasTraffic ? Texts.T("stats.scale", scale) : Texts.T("stats.history.idle");
        if (!string.Equals(scaleText.Text, text, StringComparison.Ordinal)) scaleText.Text = text;
        string graphName = Texts.T("stats.graph.page.name", Texts.T(metricKey), seconds, scale);
        if (string.Equals(graphName, name, StringComparison.Ordinal)) return;
        name = graphName;
        AutomationProperties.SetName(graph, graphName);
    }

    private static void ShowNotice(Border panel, TextBlock text, string? message)
    {
        panel.IsVisible = message != null;
        if (message != null && !string.Equals(text.Text, message, StringComparison.Ordinal)) text.Text = message;
    }

    // Same keys in the same order: update in place. Anything else: rebuild once.
    private void ApplyRows(IReadOnlyList<IoStatsRowText> texts)
    {
        bool sameShape = _rows.Count == texts.Count;
        for (int i = 0; sameShape && i < texts.Count; i++) sameShape = _rows[i].Key == texts[i].Key && _rows[i].IsTotal == texts[i].IsTotal;
        int retention = _last?.RetentionDays ?? Config.StatsRetentionDaysDefault;
        if (sameShape)
        {
            for (int i = 0; i < texts.Count; i++) _rows[i].Update(texts[i], retention);
        }
        else
        {
            _rows.Clear();
            foreach (IoStatsRowText text in texts) _rows.Add(new StatisticsRow(text, retention));
        }
        RefreshVisibleRows();
    }

    private void OnInactiveSourcesToggled(object? sender, RoutedEventArgs e) => RefreshVisibleRows();

    private void RefreshVisibleRows()
    {
        int inactive = _rows.Count(row => !row.HasActivity);
        bool expanded = InactiveSourcesToggle.IsChecked == true;
        InactiveSourcesToggle.IsVisible = inactive > 0;
        string label = Texts.T("stats.sources.inactive", inactive.ToString("N0", Texts.Culture));
        InactiveSourcesLabel.Text = label;
        AutomationProperties.SetName(InactiveSourcesToggle, label);
        InactiveSourcesChevron.Role = expanded ? "chevron-up" : "chevron-down";
        IEnumerable<StatisticsRow> active = _rows.Where(row => row.HasActivity && !row.IsTotal);
        IEnumerable<StatisticsRow> idle = expanded ? _rows.Where(row => !row.HasActivity) : [];
        StatisticsRow[] visible = [.. active, .. idle, .. _rows.Where(row => row.IsTotal)];
        if (_visibleRows.SequenceEqual(visible)) return;
        object? selected = StatisticsGrid.SelectedItem;
        // Keep the existing active rows and their focus when idle rows are expanded or collapsed.
        for (int i = _visibleRows.Count - 1; i >= 0; i--)
            if (!visible.Contains(_visibleRows[i])) _visibleRows.RemoveAt(i);
        for (int i = 0; i < visible.Length; i++)
        {
            if (i < _visibleRows.Count && _visibleRows[i] == visible[i]) continue;
            int existing = _visibleRows.IndexOf(visible[i]);
            if (existing < 0) _visibleRows.Insert(i, visible[i]);
            else _visibleRows.Move(existing, i);
        }
        if (selected is StatisticsRow row && _visibleRows.Contains(row)) StatisticsGrid.SelectedItem = row;
    }

    // Use the actual table viewport, not the outer window (which may include navigation chrome).
    private void OnSourcesSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 900;
        if (StatisticsGrid.IsVisible == !compact && CompactSources.IsVisible == compact) return;
        Visual? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(focused as Control);
        bool gridHadFocus = compact && (StatisticsGrid.IsKeyboardFocusWithin || ContainsFocus(StatisticsGrid, focused));
        bool compactHadFocus = !compact && (CompactSources.IsKeyboardFocusWithin || ContainsFocus(CompactSources, focused));
        StatisticsRow? focusedRow = gridHadFocus
            ? StatisticsGrid.SelectedItem as StatisticsRow
            : compactHadFocus ? CompactRowOf(focused) : null;

        StatisticsGrid.IsVisible = !compact;
        CompactSources.IsVisible = compact;

        if (!gridHadFocus && !compactHadFocus) return;
        long generation = ++_layoutFocusGeneration;
        if (compact)
        {
            if (TryFocusCompactRow(focusedRow, method)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _layoutFocusGeneration || _ended || !CompactSources.IsVisible || ResetConfirmation.IsOpen) return;
                if (HasActiveControlFocus()) return;
                if (!TryFocusCompactRow(focusedRow, method)) FocusReset(method);
            }, DispatcherPriority.Loaded);
        }
        else
        {
            if (focusedRow != null && _visibleRows.Contains(focusedRow)) StatisticsGrid.SelectedItem = focusedRow;
            if (StatisticsGrid.Focus(method)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _layoutFocusGeneration || _ended || !StatisticsGrid.IsVisible || ResetConfirmation.IsOpen) return;
                if (HasActiveControlFocus()) return;
                if (!StatisticsGrid.Focus(method)) FocusReset(method);
            }, DispatcherPriority.Loaded);
        }
    }

    private static bool ContainsFocus(Control surface, Visual? focused) =>
        focused != null && (ReferenceEquals(focused, surface) || surface.IsVisualAncestorOf(focused));

    private bool HasActiveControlFocus() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control current
        && current.IsEffectivelyVisible && !ReferenceEquals(current, TopLevel.GetTopLevel(this));

    private StatisticsRow? CompactRowOf(Visual? source)
    {
        if (source == null) return null;
        Expander? expander = null;
        foreach (Visual node in source.GetSelfAndVisualAncestors())
        {
            if (ReferenceEquals(node, StatisticsCompactList)) return expander?.DataContext as StatisticsRow;
            if (node is Expander candidate && expander == null) expander = candidate;
        }
        return null;
    }

    private bool TryFocusCompactRow(StatisticsRow? preferred = null, NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (!CompactSources.IsVisible) return false;
        Expander? expander = preferred != null
            ? StatisticsCompactList.GetVisualDescendants().OfType<Expander>()
                .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, preferred) && candidate.IsEffectivelyVisible)
            : null;
        expander ??= StatisticsCompactList.GetVisualDescendants().OfType<Expander>()
            .FirstOrDefault(candidate => candidate.IsEffectivelyVisible);
        if (expander == null) return false;
        Control? target = expander.GetVisualDescendants().OfType<ToggleButton>()
            .FirstOrDefault(button => button.Name == "ExpanderHeader" && button.IsEffectivelyVisible && button.Focusable)
            ?? expander.GetVisualDescendants().OfType<ToggleButton>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && button.Focusable)
            ?? (Control?)(expander.Focusable ? expander : null);
        return target?.Focus(method) == true;
    }

    private void OnErrorLinkClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Button { DataContext: StatisticsRow { CanOpenDiagnostics: true } row } button || !button.Classes.Contains("stats-error-link")) return;
        e.Handled = true;
        DiagnosticsRequested?.Invoke(row.DiagnosticsSourceId, row.DiagnosticFailures);
    }

    /// <summary>The rows as shown, for tests.</summary>
    internal System.Collections.Generic.IReadOnlyList<StatisticsRow> Rows => _rows;

    /// <summary>Leaving the page withdraws an open question: it would still be there on the way back.</summary>
    internal void Deactivate()
    {
        ++_layoutFocusGeneration;
        CloseConfirmation(focusReset: false);
        ResetStatusPanel.IsVisible = false;
        _statusHide?.Dispose();
    }

    internal void FocusContent(NavigationMethod method = NavigationMethod.Unspecified)
    {
        ++_layoutFocusGeneration;
        if (ResetConfirmation.IsOpen) CancelResetButton.Focus(method);
        else if (StatisticsGrid.IsVisible) StatisticsGrid.Focus(method);
        else if (!TryFocusCompactRow(StatisticsGrid.SelectedItem as StatisticsRow, method)) FocusReset(method);
    }

    private void OnResetClick(object? sender, RoutedEventArgs e) => OpenConfirmation();

    private void OpenConfirmation()
    {
        if (_ended || _hub == null || _resetting) return;
        ++_layoutFocusGeneration;
        ResetStatusPanel.IsVisible = false;
        _statusHide?.Dispose();
        _restoreResetFocus = true;
        ++_resetFocusGeneration;
        // Where Reset sits under More, the popup cannot anchor the question: it closes with this very click, and a question
        // anchored to a button inside it would close with it. The bar does.
        bool underMore = StatisticsActions.OverflowHost?.Children.Contains(ResetStatisticsButton) == true;
        ResetConfirmation.ShowAt(ResetStatisticsButton.IsEffectivelyVisible && !underMore ? ResetStatisticsButton : StatisticsActions);
    }

    private void CloseConfirmation(bool focusReset)
    {
        _restoreResetFocus = focusReset;
        ResetConfirmation.Hide();
        if (!_resetting) ResetStatisticsButton.IsEnabled = true;
        if (focusReset) FocusReset();
    }

    // Where Reset sits under More, the closed popup cannot take focus: the More button of the same bar does (R11).
    private void FocusReset(NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (ResetStatisticsButton.IsEffectivelyVisible) ResetStatisticsButton.Focus(method);
        else StatisticsActions.More?.Focus(method);
    }

    private void OnResetConfirmationOpened(object? sender, EventArgs e)
    {
        // A native popup can apply its own initial focus after Opened. Make the safe answer the
        // settled focus target too, but only once for this opening (not an unbounded focus loop).
        CancelResetButton.Focus();
        long generation = _resetFocusGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation == _resetFocusGeneration && !_ended && ResetConfirmation.IsOpen)
                CancelResetButton.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void OnResetConfirmationClosed(object? sender, EventArgs e)
    {
        ++_resetFocusGeneration;
        if (!_ended && IsVisible && !_resetting && _restoreResetFocus) FocusReset();
    }

    private void OnCancelResetClick(object? sender, RoutedEventArgs e) => CloseConfirmation(focusReset: true);

    private void OnResetConfirmKeyDown(object? sender, KeyEventArgs e)
    {
        if (!ResetConfirmation.IsOpen) return;
        OverlayFrame.TryHandleEscape(e, () => CloseConfirmation(focusReset: true));
    }

    private void OnConfirmResetClick(object? sender, RoutedEventArgs e)
    {
        if (ResetConfirmation.IsOpen) OpenActions.Start(ResetStatisticsAsync, "stats.reset");
    }

    internal async Task ResetStatisticsAsync()
    {
        IoStatsHub? hub = _hub;
        if (_ended || hub == null || _resetting) return;
        _resetting = true;
        ConfirmResetButton.IsEnabled = false;
        ResetStatisticsButton.IsEnabled = false;
        try
        {
            // Deleting the file is I/O: off the UI thread. The hub raises Sampled afterwards, which refreshes the page.
            bool cleared = await Task.Run(hub.Reset);
            if (_ended) return;
            _resetStatusKey = cleared ? "stats.reset.done" : "stats.reset.failed";
            StatisticsStatus.Text = Texts.T(_resetStatusKey);
            ResetStatusPanel.IsVisible = true;
            _statusHide?.Dispose();
            _statusHide = DispatcherTimer.RunOnce(() => ResetStatusPanel.IsVisible = false, TimeSpan.FromSeconds(5));
        }
        finally
        {
            _resetting = false;
            ConfirmResetButton.IsEnabled = true;
            if (!_ended)
            {
                CloseConfirmation(focusReset: true);
                if (_canApplySnapshot?.Invoke() != false) Apply(hub.Snapshot());
            }
        }
    }
}
