using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;

namespace MeowChan;

public sealed partial class DiagnosticsPage : UserControl, IDisposable
{
    private readonly IDisposable _keyContext;
    private readonly Func<DiagnosticTarget, bool>? _openWatch;
    private readonly Func<string, Task>? _copy;
    private IReadOnlyList<DiagnosticEntry> _entries = Array.Empty<DiagnosticEntry>();
    private bool _available;
    private DesktopSessionState _lastSessionState = DesktopSessionState.Starting;
    private bool _startupCatalogReadable;
    private bool _startupPluginsReady;
    private bool _refreshingDiagnostics;
    private bool _diagnosticSelectionRemoved;
    private bool _retryBusy;
    private readonly Func<DiagnosticTarget, Task<CheckRequestStatus>>? _retry;
    private readonly Func<DiagnosticTarget, bool>? _canRetry;
    private bool _ended;
    private int _actionGeneration;
    private enum ActionContextKind { Global, Diagnostic, SessionFeedback }
    private readonly record struct ActionContext(ActionContextKind Kind, string? DiagnosticKey = null, long? FeedbackId = null);
    // MessageKey, when set, re-reads the text on every render, so a language switch translates it too.
    private sealed record ActionFeedback(ActionContext Context, string Message, bool Failed, string? MessageKey = null);
    // Watches the host reported as removed (a Stale check result). Their rows stay until the next
    // snapshot, which drops them; until then their watch actions are off and say why.
    private readonly HashSet<DiagnosticTarget> _removedTargets = new();
    private bool IsRemoved(DiagnosticTarget? target) => target != null && _removedTargets.Contains(target);
    private ActionFeedback? _actionFeedback;
    internal Func<IReadOnlyList<MeowChan.Downloader.DownloadTargetWaitState>>? GetTargetWaitStates { get; set; }
    internal Func<Task>? CheckTargetsAsync { get; set; }
    private Func<string?> _logDirectoryProvider = () => DesktopLog.Directory;
    private bool _openingLogFolder;
    /// <summary>The active log folder; null when this session writes no log files. Replaceable for tests.</summary>
    internal Func<string?> LogDirectoryProvider
    {
        get => _logDirectoryProvider;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _logDirectoryProvider = value;
            if (!_ended) UpdateOpenLogFolderState();
        }
    }
    /// <summary>Hands a folder to the desktop. Replaceable for tests.</summary>
    internal Func<string, Task> OpenFolderAsync { get; set; } = ExternalLauncher.OpenAsync;

    internal const double SideBySideThreshold = 1000;
    internal const double SideBySideHysteresis = 32;
    internal const double ListMinimumWidth = 480;
    internal const double ListMinimumHeight = 160;
    internal const double SplitGap = 12;
    internal static readonly SplitSpec RightSplitSpec = new("diagnostics.split.right", Default: 360, Minimum: 240, Maximum: 900);
    internal static readonly SplitSpec BottomSplitSpec = new("diagnostics.split.bottom", Default: 240, Minimum: 140, Maximum: 560);

    private readonly SplitMemory _rightSplit = new(RightSplitSpec);
    private readonly SplitMemory _bottomSplit = new(BottomSplitSpec);
    private bool? _sideBySide;
    private double _diagnosticScrollViewport;

    internal void SetHosted(bool hosted) =>
        DiagnosticsLayout[!MarginProperty] = new DynamicResourceExtension(hosted ? WorkspaceTokens.InsetHostedPage : WorkspaceTokens.InsetPage);

    public DiagnosticsPage()
    {
        // Every key of the Status page's diagnostics segment runs in the "diagnostics" context (S3 P2-4): a default that a saved binding took away only
        // elsewhere (a partial yield, Shift+F10 after a saved archive command) stays active here (EffectiveShortcutBindings.EnterKeyContext).
        _keyContext = MeowChan.Desktop.Controls.KeyContextHost.Install(this, _ => "diagnostics");
        InitializeComponent(); InitializeNarrowFilters(); InitializeSplit(); InitializeContextMenu(); InitializeRowInteraction(); InitializeDiagnosticGroups(); _diagnosticFiltersReady = true;
        WorkViewMoreSurface.PrepareKeyboardToggle(MoreButton);
        // A page that is shown before its first session refresh still carries its labels and headers.
        ApplyStaticLabels();
        RefreshSelection();
    }
    internal DiagnosticsPage(Func<DiagnosticTarget, bool> openWatch, Func<string, Task> copy,
        Func<DiagnosticTarget, Task<CheckRequestStatus>>? retry = null, Func<DiagnosticTarget, bool>? canRetry = null) : this()
    {
        _openWatch = openWatch;
        _copy = copy;
        _retry = retry;
        _canRetry = canRetry;
    }

    /// <summary>Primary problem count including session startup errors (F4).</summary>
    internal int PrimaryProblemCount { get; private set; }
    internal event Action<int>? PrimaryProblemCountChanged;

    internal static bool IsStartupErrorEntry(DiagnosticEntry entry) =>
        string.Equals(entry.Key, "startup", StringComparison.Ordinal);

    internal static bool IsSessionWarningEntry(DiagnosticEntry entry) =>
        entry.Key.StartsWith("warning:", StringComparison.Ordinal);

    internal static bool IsStartupPhaseEntry(DiagnosticEntry entry) =>
        string.Equals(entry.Key, "startup:phase", StringComparison.Ordinal);

    internal static bool IsPrimaryDiagnosticEntry(DiagnosticEntry entry) =>
        entry.Kind != DiagnosticKind.Information
        || IsStartupErrorEntry(entry)
        || IsSessionWarningEntry(entry)
        || IsStartupPhaseEntry(entry);

    internal static bool IsPrimaryProblemEntry(DiagnosticEntry entry) =>
        entry.IsProblem || IsStartupErrorEntry(entry);

    internal static int CountPrimaryProblems(DiagnosticsSnapshot snapshot) =>
        snapshot.Entries.Count(IsPrimaryProblemEntry);

    private static DiagnosticEntry BuildStartupPhaseEntry(bool catalogReadable, bool pluginsReady)
    {
        string phaseKey = !catalogReadable ? "status.early.phase.catalog"
            : !pluginsReady ? "status.early.phase.plugins"
            : "status.early.phase.downloads";
        string phase = SettingsStatusEarlyCatalog.T(phaseKey);
        string summary = SettingsStatusEarlyCatalog.T("status.early.diagnosticsPhase", phase);
        string details = SettingsStatusEarlyCatalog.T("status.early.diagnosticsPhaseDetails", phase);
        return new DiagnosticEntry("startup:phase", Texts.T("diagnostics.session"), "MeowChan", summary, details, null)
        {
            Kind = DiagnosticKind.Information
        };
    }

    internal void UpdateStartupPhase(DesktopSessionState state, bool catalogReadable, bool pluginsReady)
    {
        if (_ended) return;
        bool changed = _lastSessionState != state || _startupCatalogReadable != catalogReadable || _startupPluginsReady != pluginsReady;
        _lastSessionState = state;
        _startupCatalogReadable = catalogReadable;
        _startupPluginsReady = pluginsReady;
        if (!changed && !(state == DesktopSessionState.Starting && !_entries.Any(IsStartupPhaseEntry)))
            return;
        DiagnosticEntry[] withoutPhase = _entries.Where(entry => !IsStartupPhaseEntry(entry)).ToArray();
        _entries = state == DesktopSessionState.Starting
            ? new[] { BuildStartupPhaseEntry(catalogReadable, pluginsReady) }.Concat(withoutPhase).ToArray()
            : withoutPhase;
        RefreshDiagnosticSources();
        ApplyDiagnosticFilters();
        RefreshSelection();
    }

    /// <summary>
    /// Shows the current session. <paramref name="snapshot"/> is the snapshot the Status page already took for its status line
    /// (same view, same wait states); without one the page takes its own, so a page used on its own stays complete.
    /// </summary>
    internal void Refresh(DesktopSessionView view, bool available, DiagnosticsSnapshot? snapshot = null)
    {
        if (_ended) return;
        _available = available;
        _lastSessionState = view.State;
        _removedTargets.Clear();
        snapshot ??= DiagnosticsSnapshot.From(view, GetTargetWaitStates?.Invoke());
        IEnumerable<DiagnosticEntry> sessionEntries = view.State == DesktopSessionState.Starting
            ? new[] { BuildStartupPhaseEntry(_startupCatalogReadable, _startupPluginsReady) }.Concat(snapshot.Entries)
            : snapshot.Entries;
        _entries = sessionEntries.Concat(PlatformDiagnostics.Entries()).ToArray(); // problems first, platform facts last
        int primaryProblems = CountPrimaryProblems(snapshot);
        if (PrimaryProblemCount != primaryProblems)
        {
            PrimaryProblemCount = primaryProblems;
            PrimaryProblemCountChanged?.Invoke(primaryProblems);
        }
        if (_statisticsFailures != null && _diagnosticGroupLanguage != Texts.Language) LocalizeStatisticsFailures();
        RefreshDiagnosticSources();
        ApplyDiagnosticFilters();
        ApplyStaticLabels();
        RefreshSelection();
        RefreshFeedback();
    }

    // Labels, column headers and filter texts that need no session snapshot.
    private void ApplyStaticLabels()
    {
        foreach (Control control in this.GetLogicalDescendants().OfType<Control>())
        {
            if (control.Tag is not string key || !control.Classes.Contains("localized")) continue;
            if (control is TextBlock text) text.Text = Texts.T(key);
            if (control is Button button && !button.Classes.Contains("command-icon")) button.Content = Texts.T(key);
        }
        // The privacy note is help, not page text: it sits on the copy buttons (tooltip and accessible help) and nowhere else.
        Button copy = this.FindControl<Button>("CopyDiagnosticButton")!;
        CommandBindings.ApplyLabeled(copy, "diagnostics.copy", Texts.T("diagnostics.copy"), _ => Texts.T("diagnostics.copyPrivacy"), keyContext: "diagnostics");
        ToolTip.SetShowOnDisabled(copy, true);
        ToolTip.SetTip(copy, Texts.T("diagnostics.copyPrivacy"));
        AutomationProperties.SetHelpText(copy, Texts.T("diagnostics.copyPrivacy"));
        ApplyFeedbackButtonLabels();
        UpdateOpenLogFolderState();
        DataGrid grid = this.FindControl<DataGrid>("DiagnosticsGrid")!;
        grid.Columns[0].Header = Texts.T("diagnostics.category");
        grid.Columns[1].Header = Texts.T("column.sourceBoard");
        grid.Columns[2].Header = Texts.T(_statisticsEntries == null ? "diagnostics.resource" : "stats.col.source");
        grid.Columns[3].Header = Texts.T("diagnostics.message");
        this.FindControl<DataGrid>("PlatformGrid")!.Columns[0].Header = Texts.T("diagnostics.message");
        AutomationProperties.SetName(this.FindControl<DataGrid>("PlatformGrid")!, Texts.T("diagnostics.platform"));
        RefreshDiagnosticFilterLabels();
        LocalizeSplitGrip();
    }

    // One selection across the two tables: the platform facts (own group) and the requests and problems never both hold a row.
    private DiagnosticEntry? Selected => CurrentDiagnosticLead
        ?? this.FindControl<DataGrid>("PlatformGrid")!.SelectedItem as DiagnosticEntry;
    private bool _syncingSelection;
    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingDiagnostics || _changingDiagnosticGrid) return;
        _diagnosticSelectionRemoved = false;
        DataGrid grid = DiagnosticGrid;
        _diagnosticSelection = grid.SelectedItems.OfType<DiagnosticEntry>().ToArray();
        _diagnosticLead = grid.SelectedItem as DiagnosticEntry;
        if (!_syncingSelection && _diagnosticLead != null)
            ClearOtherSelection(this.FindControl<DataGrid>("PlatformGrid")!);
        RefreshSelection();
    }
    private void OnPlatformSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingSelection && this.FindControl<DataGrid>("PlatformGrid")!.SelectedItem != null)
        {
            _diagnosticSelection = [];
            _diagnosticLead = null;
            ClearOtherSelection(DiagnosticGrid);
        }
        RefreshSelection();
    }
    private void ClearOtherSelection(DataGrid other)
    {
        _syncingSelection = true;
        try { MeowChan.Desktop.Controls.DataGridSelection.Clear(other); }
        finally { _syncingSelection = false; }
    }

    internal static bool ResolveSideBySide(double width, bool? current)
    {
        if (!double.IsFinite(width) || width <= 0) return current ?? false;
        return current switch
        {
            true => width >= SideBySideThreshold - SideBySideHysteresis,
            false => width >= SideBySideThreshold + SideBySideHysteresis,
            null => width >= SideBySideThreshold
        };
    }

    internal void AttachSplitStore(Func<string, double?>? read, Func<string, double?, Task>? writeAsync)
    {
        _rightSplit.Attach(read, writeAsync);
        _bottomSplit.Attach(read, writeAsync);
        if (!_ended) ApplyDiagnosticSplitLayout();
    }

    private void ReloadSplitSizes()
    {
        _rightSplit.Reload();
        _bottomSplit.Reload();
        if (!_ended) ApplyDiagnosticSplitLayout();
    }

    private void InitializeSplit()
    {
        PanelResizeGrip grip = this.FindControl<PanelResizeGrip>("DiagnosticSplitGrip")!;
        SplitMemory.Bind(
            grip,
            active: () => _sideBySide == true ? _rightSplit : _bottomSplit,
            canPersist: CanPersistDiagnosticSplit,
            availableMaximum: () => _sideBySide == true ? RightSplitAvailableMax() : BottomSplitAvailableMax(),
            invertDelta: () => _sideBySide == true ? FlowDirection != FlowDirection.RightToLeft : true,
            apply: ApplyDiagnosticSplitLayout);
        this.FindControl<Border>("DiagnosticDetailPane")!.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty) ApplyDiagnosticSplitLayout();
        };
    }

    private double? RightSplitAvailableMax()
    {
        Grid split = this.FindControl<Grid>("DiagnosticSplit")!;
        double width = split.Bounds.Width > 0 ? split.Bounds.Width : Bounds.Width;
        if (!double.IsFinite(width) || width <= 0) return null;
        return Math.Max(RightSplitSpec.Minimum, width - SplitGap - ListMinimumWidth);
    }

    private double DiagnosticSplitAvailableHeight()
    {
        ScrollViewer scroll = this.FindControl<ScrollViewer>("DiagnosticsContentScroll")!;
        double viewport = _diagnosticScrollViewport > 0 ? _diagnosticScrollViewport : scroll.Bounds.Height;
        if (!double.IsFinite(viewport) || viewport <= 0) return 0;
        Grid root = this.FindControl<Grid>("DiagnosticsContentRoot")!;
        Grid split = this.FindControl<Grid>("DiagnosticSplit")!;
        double chrome = 0;
        int visibleSiblings = 0;
        foreach (Control child in root.Children)
        {
            if (ReferenceEquals(child, split) || !child.IsVisible) continue;
            double height = child.Bounds.Height > 0 ? child.Bounds.Height : child.DesiredSize.Height;
            if (double.IsFinite(height) && height > 0) chrome += height;
            visibleSiblings++;
        }
        return Math.Max(0, viewport - chrome - root.RowSpacing * visibleSiblings);
    }

    private double? BottomSplitAvailableMax()
    {
        double available = DiagnosticSplitAvailableHeight();
        if (available <= 0) return null;
        return available - SplitGap - ListMinimumHeight;
    }

    private bool CanPersistDiagnosticSplit()
    {
        if (_ended || _sideBySide is not bool wide) return false;
        Border detail = this.FindControl<Border>("DiagnosticDetailPane")!;
        if (!detail.IsVisible) return false;
        return wide
            ? RightSplitAvailableMax() is double maxWidth && maxWidth > RightSplitSpec.Minimum
            : BottomSplitAvailableMax() is double maxHeight && maxHeight > BottomSplitSpec.Minimum;
    }

    private void LocalizeSplitGrip()
    {
        PanelResizeGrip grip = this.FindControl<PanelResizeGrip>("DiagnosticSplitGrip")!;
        bool wide = _sideBySide ?? false;
        grip.SetText(
            Texts.T(wide ? "diagnostics.split.resizeWidth" : "diagnostics.split.resizeHeight"),
            Texts.T(wide ? "split.resizeHorizontalHint" : "split.resizeVerticalHint"));
    }

    // The action row is a fixed sibling below the scroll viewer. Do not give the scroll content a minimum equal to
    // the entire viewport: that would reserve the viewport once for the content and again for the actions, pushing the
    // actions below the shell footer at the compact window sizes used by the smoke matrix.
    private void OnDiagnosticScrollSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        _diagnosticScrollViewport = e.NewSize.Height;
        this.FindControl<WorkspaceEmptyState>("DiagnosticsEmptyState")!.Classes.Set("short-viewport", e.NewSize.Height < 300);
        ApplyDiagnosticSplitLayout();
    }

    private void OnDiagnosticPageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // Both panes stay mounted: resizing never replaces a selected target,
        // changes its command context or hides the focused details editor.
        SyncNarrowFilters(e.NewSize.Width);
        bool wide = ResolveSideBySide(e.NewSize.Width, _sideBySide);
        bool orientationChanged = _sideBySide != wide;
        if (orientationChanged)
        {
            _rightSplit.CancelDrag();
            _bottomSplit.CancelDrag();
        }
        _sideBySide = wide;
        ApplyDiagnosticSplitLayout();
        if (orientationChanged) LocalizeSplitGrip();
    }

    private void ApplyDiagnosticSplitLayout()
    {
        if (_ended) return;
        bool wide = _sideBySide ?? ResolveSideBySide(Bounds.Width, null);
        Grid split = this.FindControl<Grid>("DiagnosticSplit")!;
        Border detail = this.FindControl<Border>("DiagnosticDetailPane")!;
        PanelResizeGrip grip = this.FindControl<PanelResizeGrip>("DiagnosticSplitGrip")!;
        DataGrid listGrid = this.FindControl<DataGrid>("DiagnosticsGrid")!;
        double viewport = _diagnosticScrollViewport > 0
            ? _diagnosticScrollViewport
            : this.FindControl<ScrollViewer>("DiagnosticsContentScroll")!.Bounds.Height;

        if (wide)
        {
            bool showDetail = detail.IsVisible;
            double rightWidth = _rightSplit.Effective(RightSplitAvailableMax());
            split.ColumnDefinitions[1].Width = showDetail ? new GridLength(rightWidth) : new GridLength(0);
            split.RowDefinitions[1].Height = GridLength.Auto;
            split.ColumnSpacing = showDetail ? SplitGap : 0;
            split.RowSpacing = 0;
            detail.Height = double.NaN;
            Grid.SetColumn(detail, 1);
            Grid.SetRow(detail, 0);
            SplitMemory.PlaceInGap(grip, column: 1, row: 0, Orientation.Vertical, SplitGap);
            listGrid.MaxHeight = Math.Max(viewport, 480);
        }
        else
        {
            bool showDetail = detail.IsVisible;
            double bottomHeight = _bottomSplit.Effective(BottomSplitAvailableMax());
            split.ColumnDefinitions[1].Width = new GridLength(0);
            split.RowDefinitions[1].Height = showDetail ? new GridLength(bottomHeight) : GridLength.Auto;
            split.ColumnSpacing = 0;
            split.RowSpacing = showDetail ? SplitGap : 0;
            detail.Height = showDetail ? bottomHeight : double.NaN;
            Grid.SetColumn(detail, 0);
            Grid.SetRow(detail, 1);
            SplitMemory.PlaceInGap(grip, column: 0, row: 1, Orientation.Horizontal, SplitGap);
            double availableSplit = DiagnosticSplitAvailableHeight();
            listGrid.MaxHeight = showDetail && availableSplit > 0
                ? Math.Max(ListMinimumHeight, availableSplit - bottomHeight - SplitGap)
                : Math.Max(viewport, 480);
        }

        bool showGrip = detail.IsVisible && _sideBySide.HasValue;
        if (!showGrip && grip.IsFocused)
            listGrid.Focus();
        grip.IsVisible = showGrip;
    }
    private void RefreshSelection()
    {
        DiagnosticEntry? selected = Selected;
        Border detailPane = this.FindControl<Border>("DiagnosticDetailPane")!;
        PanelResizeGrip grip = this.FindControl<PanelResizeGrip>("DiagnosticSplitGrip")!;
        if (selected == null && (detailPane.IsKeyboardFocusWithin || grip.IsFocused))
            DiagnosticGrid.Focus(WorkspaceFocusInput.Current);
        TextBlock hint = this.FindControl<TextBlock>("DiagnosticSelectionHint")!;
        bool showSelectionGone = selected == null && _diagnosticSelectionRemoved;
        hint.Text = showSelectionGone ? Texts.T("diagnostics.selectionGone") : string.Empty;
        hint.IsVisible = showSelectionGone;
        TextBlock title = this.FindControl<TextBlock>("DiagnosticSelectionTitle")!;
        title.Text = selected?.Summary ?? string.Empty;
        title.IsVisible = selected != null;
        TextBlock context = this.FindControl<TextBlock>("DiagnosticSelectionContext")!;
        context.Text = selected == null ? string.Empty : selected.Category + " · " + selected.Resource
            + (selected.ResourceId == null ? string.Empty : " · " + selected.ResourceId.Source + " /" + selected.ResourceId.Board + "/ " + selected.ResourceId.Thread);
        context.IsVisible = selected != null;
        TextBox details = this.FindControl<TextBox>("DiagnosticDetails")!;
        details.Text = selected?.Details ?? string.Empty;
        details.IsVisible = selected != null;
        AutomationProperties.SetName(details, selected == null ? Texts.T("diagnostics.choose") : selected.Summary);
        detailPane.IsVisible = selected != null;
        Button copy = this.FindControl<Button>("CopyDiagnosticButton")!;
        copy.IsEnabled = !_ended && _copy != null && selected != null;
        ToolTip.SetShowOnDisabled(copy, true);
        // A removed watch keeps its rows until the next snapshot; its watch actions stay off and say why.
        bool removed = IsRemoved(selected?.Target);
        Button open = this.FindControl<Button>("OpenDiagnosticWatchButton")!;
        string openLabel = Texts.T("diagnostics.openWatch");
        open.IsEnabled = _available && selected?.Target != null && !removed;
        string? openReason = open.IsEnabled ? null
            : selected == null ? Texts.T("diagnostics.choose")
            : removed ? Texts.T("diagnostics.removed")
            : Texts.T("menu.unavailable.target");
        CommandBindings.ApplyLabeled(open, "watch.show-in-downloads", openLabel,
            _ => CommandBindings.Tooltip("watch.show-in-downloads", openReason, openLabel, "diagnostics"),
            keyContext: "diagnostics");
        Button retry = this.FindControl<Button>("RetryDiagnosticButton")!;
        string retryLabel = Texts.T(selected?.DownloadTargetPath != null ? "targets.check"
            : selected?.Target?.Kind == DiagnosticTargetKind.Board ? "check.boardAction" : "check.action");
        retry.IsEnabled = _available && !_retryBusy
            && (selected?.DownloadTargetPath != null && CheckTargetsAsync != null
                || selected?.Target is DiagnosticTarget target && !removed && _retry != null && _canRetry?.Invoke(target) == true);
        string? retryReason = retry.IsEnabled ? null
            : selected == null ? Texts.T("diagnostics.choose")
            : removed ? Texts.T("diagnostics.removed")
            : _retryBusy ? Texts.T("menu.unavailable.busy")
            : Texts.T("menu.unavailable.target");
        CommandBindings.ApplyLabeled(retry, "watch.check", retryLabel,
            _ => CommandBindings.Tooltip("watch.check", retryReason, retryLabel, "diagnostics"),
            keyContext: "diagnostics");
        RefreshDiagnosticBatchControls();
        SyncDiagnosticsSectionHosts();
        RenderDiagnosticActionFeedback();
    }

    private void SyncDiagnosticsSectionHosts()
    {
        this.FindControl<StackPanel>("DiagnosticStatusMessages")!.IsVisible =
            this.FindControl<TextBlock>("DiagnosticFilterSummary")!.IsVisible
            || this.FindControl<TextBlock>("DiagnosticSelectionHint")!.IsVisible;
        this.FindControl<StackPanel>("DiagnosticLowerSections")!.IsVisible =
            this.FindControl<Expander>("DiagnosticOverviewSection")!.IsVisible
            || this.FindControl<Expander>("DiagnosticPlatformSection")!.IsVisible
            || this.FindControl<Expander>("SessionFeedbackSection")!.IsVisible;
    }
    private int BeginDiagnosticAction()
    {
        _actionFeedback = null;
        RenderDiagnosticActionFeedback();
        return ++_actionGeneration;
    }
    private void ShowDiagnosticActionFeedback(int generation, ActionContext context, string message, bool failed = true,
        string? messageKey = null)
    {
        if (_ended || generation != _actionGeneration) return;
        _actionFeedback = new(context, message, failed, messageKey);
        RenderDiagnosticActionFeedback();
    }
    private void ClearDiagnosticActionFeedback(int generation)
    {
        if (_ended || generation != _actionGeneration) return;
        _actionFeedback = null;
        RenderDiagnosticActionFeedback();
    }
    private void RenderDiagnosticActionFeedback()
    {
        if (_ended) return;
        bool current = _actionFeedback?.Context is ActionContext context && (context.Kind switch
        {
            ActionContextKind.Global => true,
            ActionContextKind.Diagnostic => context.DiagnosticKey == Selected?.Key,
            ActionContextKind.SessionFeedback => context.FeedbackId == (this.FindControl<DataGrid>("SessionFeedbackGrid")!.SelectedItem as Desktop.Feedback.SessionFeedback)?.Id,
            _ => false
        });
        TextBlock text = this.FindControl<TextBlock>("DiagnosticsActionError")!;
        bool failed = current && _actionFeedback!.Failed;
        text.Classes.Set("workspace-error", failed);
        text.Classes.Set("workspace-meta", current && !failed);
        AutomationProperties.SetLiveSetting(text, !current ? AutomationLiveSetting.Off
            : failed ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        text.Text = !current ? string.Empty
            : _actionFeedback!.MessageKey is { } key ? Texts.T(key) : _actionFeedback.Message;
    }
    private void UpdateOpenLogFolderState()
    {
        Button button = this.FindControl<Button>("OpenLogFolderButton")!;
        string label = Texts.T("diagnostics.openLogFolder");
        bool available = !string.IsNullOrWhiteSpace(LogDirectoryProvider());
        SetIconLabel(button, "folder", label);
        button.IsEnabled = available;
        ToolTip.SetTip(button, available ? null : Texts.T("diagnostics.openLogFolder.unavailable"));
    }
    private async void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || _openingLogFolder) return;
        int generation = BeginDiagnosticAction();
        _openingLogFolder = true;
        try
        {
            if (LogDirectoryProvider() is not { } directory || string.IsNullOrWhiteSpace(directory))
            {
                ShowDiagnosticActionFeedback(generation, new(ActionContextKind.Global), string.Empty, messageKey: "diagnostics.openLogFolder.unavailable");
                return;
            }
            await OpenFolderAsync(directory);
            ClearDiagnosticActionFeedback(generation);
        }
        catch (Exception error)
        {
            Serilog.Log.Warning(error, "Could not open the log folder.");
            ShowDiagnosticActionFeedback(generation, new(ActionContextKind.Global), string.Empty, messageKey: "location.openFailed");
        }
        finally
        {
            _openingLogFolder = false;
        }
    }
    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || Selected is not DiagnosticEntry selected || _copy == null) return;
        await CopyFrozenDiagnosticAsync(selected);
    }
    private void OnOpenWatchClick(object? sender, RoutedEventArgs e)
    {
        if (Selected is DiagnosticEntry selected) OpenFrozenDiagnostic(selected);
    }
    private async void OnRetryClick(object? sender, RoutedEventArgs e)
    {
        DiagnosticEntry? selected = Selected;
        if (!_ended && _available && !_retryBusy && selected?.DownloadTargetPath != null && CheckTargetsAsync != null)
        {
            ActionContext context = new(ActionContextKind.Diagnostic, selected.Key);
            int generation = BeginDiagnosticAction();
            _retryBusy = true; RefreshSelection();
            string? error = null;
            try { await CheckTargetsAsync(); }
            catch (Exception exception) { error = exception.Message; }
            finally { _retryBusy = false; if (!_ended) RefreshSelection(); }
            if (error != null) ShowDiagnosticActionFeedback(generation, context, error);
            return;
        }
        if (selected != null) await RetryFrozenDiagnosticAsync(selected);
    }
    internal void EndLifetime()
    {
        if (_ended) return;
        _ended = true;
        _available = false;
        _rightSplit.CancelDrag();
        _bottomSplit.CancelDrag();
        _keyContext.Dispose();
        if (_feedback != null)
        {
            _feedback.Changed -= RefreshFeedback;
            _feedback.Dismissed -= OnFeedbackDismissed;
        }
    }

    public void Dispose() => EndLifetime();
}
