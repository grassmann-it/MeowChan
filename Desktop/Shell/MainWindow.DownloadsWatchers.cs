using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private sealed class WatcherSource(BooruWorkbenchServices services, BooruWatcherListModel model)
    {
        internal BooruWorkbenchServices Services { get; } = services;
        internal BooruWatcherListModel Model { get; } = model;
    }
    private sealed record WatcherRow(WatcherSource Owner, DownloadsWatcherKey Key, string Source, string Query, string Status,
        string? Next, DownloadsWatcherFilter State);
    private enum WatcherAction
    {
        Check, Pause, PauseForOneHour, PauseUntilTomorrow, Resume, Remove, OpenBooru, Account, OpenPost, OpenOriginal, OpenLatestLocal
    }
    private readonly CountedPopupOption[] _downloadsWatcherFilterOptions =
        Enum.GetValues<DownloadsWatcherFilter>().Select(_ => new CountedPopupOption()).ToArray();
    private readonly Dictionary<BooruWorkbenchServices, WatcherSource> _downloadsWatcherSources = new();
    private CoalescedUiUpdate? _downloadsWatcherUpdate;
    private int _downloadsWatcherReadRequested;
    private bool _downloadsWatcherClockRequested;
    private ContextMenuHost? _downloadsWatcherMenu;
    private ContextMenuHost? _downloadsWatcherDetailsMenu;
    private readonly BooruWatcherCheckReportExpander _downloadsWatcherReport = new();
    private DispatcherTimer? _downloadsWatcherClock;
    private CancellationTokenSource? _downloadsWatcherVisit;
    private BooruWorkspaceContent? _downloadsWatcherContent;
    private DownloadsWatcherFilter _downloadsWatcherFilter = DownloadsWatcherFilter.All;
    private DownloadsWatcherKey? _downloadsWatcherSelection;
    private bool _restoringDownloadsWatcherSelection;
    private bool _rebindingDownloadsWatcherFindings;
    private bool _downloadsWatcherDetailsOpen;
    private WatcherAction _downloadsWatcherPauseAction = WatcherAction.Pause;
    private bool _downloadsWatcherHasRetry;
    private long _downloadsWatcherNavigationRevision;
    private long _downloadsWatcherDetailsRevision;
    private bool _readingDownloadsWatcherDetails;
    private (WatcherSource Owner, DownloadsWatcherKey Key, DownloadsWatcherFindings? Findings, BooruContentFilter? Filter,
        long FindingsRevision)? _downloadsWatcherDetails;
    private const int DownloadsWatcherFindingsPageSize = 8;
    private static readonly DownloadsWatcherFindingState[] DownloadsWatcherSummaryOrder =
    [
        DownloadsWatcherFindingState.Local, DownloadsWatcherFindingState.Pending, DownloadsWatcherFindingState.Cancelled,
        DownloadsWatcherFindingState.Found, DownloadsWatcherFindingState.LocalUnavailable
    ];
    private int? _downloadsWatcherMediaCount;
    private int _downloadsWatcherFindingsPage;
    private WatcherRow[] _downloadsWatcherRows = [];
    private WatcherRow? _downloadsWatcherRemovalTarget;
    private bool _downloadsWatcherRemovalFromDetails;

    private bool IsDownloadsWatcherTab => ReferenceEquals(DownloadsTabs.SelectedItem, BooruWatchersTab);
    private bool DownloadsWatcherTabShowing => _workspaceInitialized && _selectedPage == WorkspacePage.Downloads
        && IsDownloadsWatcherTab && _config.ShowBooruTools && !_isClosing && !_galleryCoversWorkspace && !_largeReaderOpen;
    private bool CanUseDownloadsWatchers => DownloadsWatcherTabShowing && _restoreCompleted && !WorkspaceCommandBusy
        && _session.State == DesktopSessionState.Ready && _profileDialog is null && IsEnabled;
    // A time-only patch (P-090) replaces the row in place without a new ItemsSource; the selected index still names it.
    private WatcherRow? SelectedDownloadsWatcher => DownloadsWatcherList.SelectedItem is WatcherRow item
        && DownloadsWatcherList.SelectedIndex is int index && index >= 0 && index < _downloadsWatcherRows.Length
        && _downloadsWatcherRows[index].Key == item.Key ? _downloadsWatcherRows[index] : DownloadsWatcherList.SelectedItem as WatcherRow;
    private static readonly object DownloadsWatcherNextTextTag = new();
    private bool _downloadsWatcherClockParked;
    /// <summary>Clock ticks that rendered the watcher list, and list renders that only patched time texts (diagnostics and tests).</summary>
    internal int DownloadsWatcherClockRenders { get; private set; }
    internal int DownloadsWatcherTimePatches { get; private set; }
    internal bool DownloadsWatcherClockRunning => _downloadsWatcherClock?.IsEnabled == true;

    private void InitializeDownloadsWatchers()
    {
        DownloadsWatcherStatus.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.FontFamilyProperty || e.Property == TextBlock.FontSizeProperty
                || e.Property == TextBlock.FontWeightProperty || e.Property == TextBlock.FontStretchProperty
                || e.Property == TextBlock.FontStyleProperty || e.Property == FlowDirectionProperty)
                SizeDownloadsWatcherStatus();
        };
        DownloadsWatcherNewFindingsIcon.Content = CommandBindings.NamedIcon("filter");
        DownloadsWatcherNewFindings.IsCheckedChanged += (_, _) =>
            DownloadsWatcherNewFindingsIcon.Content = CommandBindings.NamedIcon(DownloadsWatcherNewFindings.IsChecked == true ? "check" : "filter");
        IconButtons.Apply(DownloadsWatcherMore, "more-horizontal", Texts.T("downloads.watcher.more"));
        CommandBindings.EnsureIconBeforeText(DownloadsWatcherRemoveCancel, "x", wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(DownloadsWatcherRemoveConfirm,
            CommandCatalog.Get(DownloadsWatcherIconCommand(WatcherAction.Remove)).Icon, wrapLabel: true);
        foreach ((Button button, string command) in new (Button, string)[]
        {
            (DownloadsWatcherReload, "watch.check"),
            (DownloadsWatcherContentRules, "rules.edit-scope"),
            (DownloadsWatcherBrowse, "booru.search.watch"),
            (DownloadsWatcherCheck, DownloadsWatcherIconCommand(WatcherAction.Check)),
            (DownloadsWatcherOpenBooru, DownloadsWatcherIconCommand(WatcherAction.OpenBooru)),
            (DownloadsWatcherOpenLatestLocal, DownloadsWatcherIconCommand(WatcherAction.OpenLatestLocal)),
            (DownloadsWatcherAccount, DownloadsWatcherIconCommand(WatcherAction.Account)),
            (DownloadsWatcherOpenPost, DownloadsWatcherIconCommand(WatcherAction.OpenPost)),
            (DownloadsWatcherOpenMedia, DownloadsWatcherIconCommand(WatcherAction.OpenOriginal))
        })
            CommandBindings.EnsureIconBeforeText(button, CommandCatalog.Get(command).Icon, wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(DownloadsWatcherFindingsPrevious, WorkspaceIcons.ChevronLeft, size: 12, wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(DownloadsWatcherFindingsNext, WorkspaceIcons.ChevronRight, size: 12, wrapLabel: true);

        _downloadsWatcherUpdate = new(() =>
        {
            bool read = Interlocked.Exchange(ref _downloadsWatcherReadRequested, 0) != 0;
            if (_downloadsWatcherClockRequested)
            {
                _downloadsWatcherClockRequested = false;
                DownloadsWatcherClockRenders++;
            }
            RenderDownloadsWatchers();
            if (read) ReadDownloadsWatcherDetails();
        }, TimeSpan.FromMilliseconds(500));
        _downloadsWatcherClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _downloadsWatcherClock.Tick += (_, _) =>
        {
            // P-090: nobody reads retry countdowns in the tray or a minimized window; restore resumes and catches up once.
            if (_shellHidden) { _downloadsWatcherClock.Stop(); _downloadsWatcherClockParked = true; return; }
            if (!_downloadsWatcherHasRetry || _downloadsWatcherMenu?.OpenMenu is not null
                || _downloadsWatcherDetailsMenu?.OpenMenu is not null || DownloadsWatcherFilterPicker.IsDropDownOpen) return;
            _downloadsWatcherClockRequested = true;
            _downloadsWatcherUpdate?.Request();
        };
        var tabLabel = new FuncDataTemplate<string>((label, _) => new TextBlock
        {
            Text = label, TextTrimming = TextTrimming.CharacterEllipsis
        });
        foreach (TabItem tab in new[] { ThreadsTab, BoardsTab, BooruWatchersTab }) tab.HeaderTemplate = tabLabel;
        DownloadsWatcherList.ItemTemplate = new FuncDataTemplate<WatcherRow>((row, _) =>
        {
            // Vertical breathing room only: the row's own inset (12) puts the query on the same line as "Show:" above the list (polish 05.12.).
            StackPanel content = new() { Spacing = 2, Margin = new Thickness(0, 4) };
            if (row is null) return content;
            content.Children.Add(WatcherRowText(row.Query, "card-title"));
            content.Children.Add(WatcherRowText(row.Source + " · " + row.Status, "workspace-meta"));
            if (row.Next is { } next)
            {
                TextBlock time = WatcherRowText(next, "workspace-meta");
                time.Tag = DownloadsWatcherNextTextTag; // a clock tick patches this text alone (P-090)
                content.Children.Add(time);
            }
            return content;
        });
        DownloadsWatcherList.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is WatcherRow row)
                AutomationProperties.SetName(e.Container, DownloadsWatcherRowAccessibleName(row));
        };
        AttachDownloadsWatcherMenu();
        _downloadsWatcherDetailsMenu = new ContextMenuHost(DownloadsWatcherMore,
            () => SelectedDownloadsWatcher is { } target ? ComposeDownloadsWatcherDetailsMenu(target) : null,
            fallbackFocus: () => { if (!DownloadsWatcherMore.Focus() && !FocusFirstDownloadsWatcherAction()) FocusDownloadsWatcherList(); },
            toggle: true);
        DownloadsWatcherMore.Click += (_, _) => _downloadsWatcherDetailsMenu.Activate();
        DownloadsWatcherCheckReportHost.Content = _downloadsWatcherReport;
        DownloadsWatcherFilterPicker[!ItemsControl.ItemTemplateProperty] = new DynamicResourceExtension("Workspace.CountedPopupOption");
        DownloadsWatcherFilterPicker.SelectionBoxItemTemplate = new FuncDataTemplate<CountedPopupOption>((_, _) => new TrimTipTextBlock
        {
            [!TextBlock.TextProperty] = new Binding(nameof(CountedPopupOption.Label))
        });
        DownloadsWatcherFilterPicker.ItemsSource = _downloadsWatcherFilterOptions;
        DownloadsWatcherFilterPicker.SelectedIndex = (int)_downloadsWatcherFilter;
        DownloadsWatcherFilterPicker.DropDownClosed += (_, _) => RenderDownloadsWatchers();
        DownloadsWatcherFilterPicker.SelectionChanged += (_, _) =>
        {
            int index = DownloadsWatcherFilterPicker.SelectedIndex;
            if (index < 0 || index == (int)_downloadsWatcherFilter) return;
            _downloadsWatcherDetailsMenu.Close();
            CancelDownloadsWatcherRemoval();
            ++_downloadsWatcherNavigationRevision;
            _downloadsWatcherFilter = (DownloadsWatcherFilter)index;
            RenderDownloadsWatchers();
        };
        DownloadsWatcherList.SelectionChanged += (_, _) =>
        {
            if (_restoringDownloadsWatcherSelection || !DownloadsWatcherTabShowing) return;
            _downloadsWatcherDetailsMenu.Close();
            CancelDownloadsWatcherRemoval();
            _downloadsWatcherSelection = SelectedDownloadsWatcher?.Key;
            ++_downloadsWatcherNavigationRevision;
            _downloadsWatcherDetails = null;
            ResetDownloadsWatcherFindingsVisit();
            DownloadsWatcherInspector.Offset = default;
            _downloadsWatcherFindingsPage = 0;
            _downloadsWatcherReport.Clear();
            if (!_workspaceNarrowLayout && SelectedDownloadsWatcher is not null) ShowDownloadsWatcherDetails();
            else RenderDownloadsWatcherInspector();
            RefreshDownloadsToolbarEmptiness(false);
            ReadDownloadsWatcherDetails();
        };
        DownloadsWatcherList.DoubleTapped += (_, e) =>
        {
            if (!DownloadsWatcherTabShowing || ItemActivation.ContainerAt(e.Source, DownloadsWatcherList) is not ListBoxItem { IsSelected: true }
                || ItemActivation.IsOwnedByInteractivePart(e.Source, DownloadsWatcherList)) return;
            ShowDownloadsWatcherDetails();
            e.Handled = true;
        };
        DownloadsWatcherList.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            bool remove = !e.Handled && e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None;
            if (!DownloadsWatcherTabShowing || (!remove && !ItemActivation.IsPrimaryKey(e))) return;
            Control? container = ItemActivation.ContainerAt(e.Source, DownloadsWatcherList);
            if (container is null)
            {
                if (!ReferenceEquals(e.Source, DownloadsWatcherList) || SelectedDownloadsWatcher is null) return;
            }
            else if (ItemActivation.IsOwnedByInteractivePart(e.Source, DownloadsWatcherList)) return;
            if (remove)
            {
                RunDownloadsWatcherAction(container?.DataContext as WatcherRow ?? SelectedDownloadsWatcher, WatcherAction.Remove);
                e.Handled = true;
                return;
            }
            if (container is ListBoxItem { IsSelected: false } item)
                DownloadsWatcherList.SelectedIndex = DownloadsWatcherList.IndexFromContainer(item);
            if (SelectedDownloadsWatcher is null) return;
            e.Handled = true;
            ShowDownloadsWatcherDetails();
            DownloadsWatcherInspector.BringIntoView();
            if (!FocusFirstDownloadsWatcherAction())
                Dispatcher.UIThread.Post(() =>
                {
                    if (DownloadsWatcherTabShowing && WorkspaceInspector.IsVisible && DownloadsWatcherInspector.IsVisible)
                        FocusFirstDownloadsWatcherAction();
                }, DispatcherPriority.Loaded);
        }, RoutingStrategies.Tunnel);
        DownloadsWatcherCheck.Click += (_, _) => RunDownloadsWatcherAction(SelectedDownloadsWatcher, WatcherAction.Check);
        DownloadsWatcherPause.Click += (_, _) => RunDownloadsWatcherAction(SelectedDownloadsWatcher, _downloadsWatcherPauseAction);
        DownloadsWatcherReload.Click += (_, _) => RefreshDownloadsWatcherLists();
        DownloadsWatcherContentRules.Click += (_, _) => { if (CanUseDownloadsWatchers) RequestBooruContentChoice(); };
        DownloadsWatcherBrowse.Click += (_, _) =>
            OpenActions.Start(OpenDownloadsWatcherSetupAsync, "downloads.watcher.setup");
        DownloadsWatcherOpenBooru.Click += (_, _) => RunDownloadsWatcherAction(SelectedDownloadsWatcher, WatcherAction.OpenBooru);
        DownloadsWatcherRemoveCancel.Click += (_, _) => CompleteDownloadsWatcherRemoval(confirm: false);
        DownloadsWatcherRemoveConfirm.Click += (_, _) => CompleteDownloadsWatcherRemoval(confirm: true);
        DownloadsWatcherAccount.Click += (_, _) => RunDownloadsWatcherAction(SelectedDownloadsWatcher, WatcherAction.Account);
        DownloadsWatcherOpenLatestLocal.Click += (_, _) => RunDownloadsWatcherAction(SelectedDownloadsWatcher, WatcherAction.OpenLatestLocal);
        DownloadsWatcherOpenMedia.Click += (_, _) => RunSelectedDownloadsWatcherFindingAction(WatcherAction.OpenOriginal);
        DownloadsWatcherOpenPost.Click += (_, _) => RunSelectedDownloadsWatcherFindingAction(WatcherAction.OpenPost);
        DownloadsWatcherFindingsList.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(HeightProperty, new DynamicResourceExtension("Workspace.Layout.RowHeight.Active"))
            }
        });
        DownloadsWatcherFindingsList.ItemTemplate = new FuncDataTemplate<DownloadsWatcherFinding>((row, _) =>
            row is null ? new TextBlock() : CreateDownloadsWatcherFindingRow(row));
        DownloadsWatcherFindingsList.ContainerPrepared += (_, e) =>
        {
            if (DownloadsWatcherFindingsList.Items[e.Index] is DownloadsWatcherFinding finding)
                AutomationProperties.SetName(e.Container, DownloadsWatcherFindingText(finding, fullTime: true));
        };
        DownloadsWatcherFindingsList.SelectionChanged += (_, _) =>
        {
            if (!_rebindingDownloadsWatcherFindings) ++_downloadsWatcherNavigationRevision;
            UpdateDownloadsWatcherFindingActions();
        };
        DownloadsWatcherFindingsList.DoubleTapped += (_, e) =>
        {
            if (!DownloadsWatcherTabShowing || !ItemActivation.IsItemDoubleClick(e, DownloadsWatcherFindingsList)
                || ItemActivation.ItemAt<DownloadsWatcherFinding>(e.Source, DownloadsWatcherFindingsList) is not { } finding) return;
            DownloadsWatcherFindingsList.SelectedItem = finding;
            e.Handled = true;
            OpenDownloadsWatcherFinding(finding);
        };
        DownloadsWatcherFindingsList.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!DownloadsWatcherTabShowing || !ItemActivation.IsPrimaryKey(e)) return;
            DownloadsWatcherFinding? finding = ItemActivation.ItemAt<DownloadsWatcherFinding>(e.Source, DownloadsWatcherFindingsList);
            if (finding is null)
            {
                if (!ReferenceEquals(e.Source, DownloadsWatcherFindingsList)) return;
                finding = SelectedDownloadsWatcherFinding(SelectedDownloadsWatcher);
                if (finding is null) return;
            }
            else if (ItemActivation.IsOwnedByInteractivePart(e.Source, DownloadsWatcherFindingsList)) return;
            DownloadsWatcherFindingsList.SelectedItem = finding;
            e.Handled = true;
            OpenDownloadsWatcherFinding(finding);
        }, RoutingStrategies.Tunnel);
        DownloadsWatcherFindingsPrevious.Click += (_, _) => ChangeDownloadsWatcherFindingsPage(-1);
        DownloadsWatcherFindingsNext.Click += (_, _) => ChangeDownloadsWatcherFindingsPage(1);
        InitializeDownloadsWatcherFindingsVisit();
    }

    private void AttachDownloadsWatcherMenu()
    {
        ListBox list = DownloadsWatcherList;
        PressOpenedContextGate press = new();
        ListBoxItem? origin = null;
        ListBoxItem? RowAt(object? source) =>
            ItemActivation.ContainerAt(source, list) is ListBoxItem row
            && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(row), list) ? row : null;

        list.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            press.BeginPress();
            if (!ContextClick.IsPress(e, list) || ItemActivation.IsOwnedByInteractivePart(e.Source, list)) return;
            // The context press belongs to the row menu. The list's own press handler would select
            // the row and open its inspector before Avalonia requests the menu on release.
            origin = RowAt(e.Source);
            press.MenuOpenedByPress(ContextClick.Button(e, list));
            e.Handled = true;
            if (origin is null) _downloadsWatcherMenu?.Close();
            else _downloadsWatcherMenu?.Show(atPointer: true);
        }, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, (_, e) => press.Released(e.InitialPressMouseButton),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(InputElement.KeyDownEvent, (_, _) => press.Reset(), RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (!e.TryGetPosition(list, out Point position)) return;
            if (press.TryConsume()) { e.Handled = true; return; }
            object? hit = list.InputHitTest(position);
            if (ItemActivation.IsOwnedByInteractivePart(hit, list)) return;
            origin = RowAt(hit);
            e.Handled = true;
            if (origin is null) _downloadsWatcherMenu?.Close();
            else _downloadsWatcherMenu?.Show(atPointer: true);
        }, RoutingStrategies.Tunnel);
        _downloadsWatcherMenu = new ContextMenuHost(list,
            () =>
            {
                if (origin is not { DataContext: WatcherRow target } row) return null;
                // A context press leaves the selection alone. Return focus to the row that opened the menu.
                row.Focus();
                return ComposeDownloadsWatcherMenu(target);
            },
            fallbackFocus: FocusDownloadsWatcherList, resolveOrigin: () => (Control?)origin ?? list,
            acceptSource: source => (origin = ReferenceEquals(source, list) && list.SelectedIndex >= 0
                ? list.ContainerFromIndex(list.SelectedIndex) as ListBoxItem : RowAt(source)) is not null);
    }

    private void ArrangeDownloadsTabsHeader(double measuredWidth = 0)
    {
        double width = measuredWidth > 0 ? measuredWidth : DownloadsListHeader.Bounds.Width;
        if (width <= 0) width = Bounds.Width;
        bool compact = width is > 0 and < 620;
        bool watchers = IsDownloadsWatcherTab;
        bool stack = compact && !watchers;
        DownloadsTabsHeaderGrid.ColumnDefinitions[0].Width = watchers ? GridLength.Star : GridLength.Auto;
        DownloadsTabsHeaderGrid.ColumnDefinitions[1].Width = watchers ? GridLength.Auto : GridLength.Star;
        // Reserve room for the labeled Details button when it shares the tabs' row.
        double tabSpace = width - (stack ? 32 : 156);
        double tabShare = _config.ShowBooruTools ? 0.29 : 0.5;
        ThreadsTab.MaxWidth = BoardsTab.MaxWidth = compact ? Math.Max(48, tabSpace * tabShare) : double.PositiveInfinity;
        BooruWatchersTab.MaxWidth = compact ? Math.Max(48, tabSpace * 0.42) : double.PositiveInfinity;
        Grid.SetColumnSpan(DownloadsTabs, stack ? 2 : 1);
        Grid.SetRow(WorkspaceListActions, stack ? 1 : 0);
        Grid.SetColumn(WorkspaceListActions, stack ? 0 : 1);
        Grid.SetColumnSpan(WorkspaceListActions, stack ? 2 : 1);
        DownloadsWatcherBrowse.MaxWidth = compact ? 160 : double.PositiveInfinity;
    }

    private static TextBlock WatcherRowText(string text, string style)
    {
        TextBlock block = new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { style } };
        ToolTip.SetTip(block, text);
        return block;
    }

    private static string DownloadsWatcherRowAccessibleName(WatcherRow row) =>
        FormatDownloadsWatcherRowName(row.Query, row.Source, row.Status, row.Next);

    internal static string FormatDownloadsWatcherRowName(string query, string source, string status, string? next) =>
        string.IsNullOrWhiteSpace(next)
            ? $"{query} · {source} · {status}"
            : $"{query} · {source} · {status} · {next}";

    private void LocalizeDownloadsWatchers()
    {
        AutomationProperties.SetName(DownloadsWatcherList, Texts.T("downloads.watcher.tab"));
        AutomationProperties.SetName(DownloadsWatcherInspector, Texts.T("detail.title"));
        // Renames the icon-only details button; its icon content stays (IconButtons.Apply is idempotent).
        IconButtons.Apply(DownloadsWatcherMore, "more-horizontal", Texts.T("downloads.watcher.more"));
        string setupHint = Texts.T("downloads.watcher.setupHint");
        ToolTip.SetTip(DownloadsWatcherBrowse, setupHint);
        AutomationProperties.SetHelpText(DownloadsWatcherBrowse, setupHint);
        SizeDownloadsWatcherStatus();
        // Recreate only the displayed labels, keeping the exact post selection.
        SetDownloadsWatcherFindingRows(DownloadsWatcherFindingsList.ItemsSource as DownloadsWatcherFinding[] ?? [], force: true);
        RenderDownloadsWatchers();
    }

    private void SizeDownloadsWatcherStatus()
    {
        var status = DownloadsWatcherStatus;
        Typeface type = new(status.FontFamily, status.FontStyle, status.FontWeight, status.FontStretch);
        double width = Enum.GetValues<DownloadsWatcherFilter>().Where(state => state != DownloadsWatcherFilter.All)
            .Max(state => new FormattedText(Texts.T("downloads.watcher.state." + state), Texts.Culture,
                status.FlowDirection, type, status.FontSize, status.Foreground).Width);
        status.MinWidth = Math.Ceiling(width);
    }

    private void RefreshDownloadsWatcherVisit(bool coalesceProgress)
    {
        if (!_workspaceInitialized) return;
        if (!_config.ShowBooruTools && IsDownloadsWatcherTab) DownloadsTabs.SelectedItem = ThreadsTab;
        BooruWatchersTab.IsVisible = _config.ShowBooruTools;
        RefreshDownloadsWatcherSources();
        if (!DownloadsWatcherTabShowing)
        {
            EndDownloadsWatcherVisit();
            return;
        }

        bool entering = _downloadsWatcherVisit is null;
        _downloadsWatcherVisit ??= new();
        bool contentChanged = !ReferenceEquals(_downloadsWatcherContent, _session.BooruContent);
        if (contentChanged)
        {
            if (_downloadsWatcherContent is { } previous) previous.Changed -= OnDownloadsWatcherChanged;
            _downloadsWatcherContent = _session.BooruContent;
            if (_downloadsWatcherContent is { } content) content.Changed += OnDownloadsWatcherChanged;
            _downloadsWatcherDetails = null;
            ReadDownloadsWatcherDetails();
        }
        if (entering)
        {
            _downloadsWatcherClock?.Start();
            ReadDownloadsWatcherDetails();
        }
        if (coalesceProgress && !entering && !contentChanged) _downloadsWatcherUpdate?.Request();
        else RenderDownloadsWatchers();
    }

    private void RefreshDownloadsWatcherSources()
    {
        // The tab header needs the local list even while another tab or page is open.
        BooruWorkbenchServices[] active = _config.ShowBooruTools && !_isClosing && _session.State == DesktopSessionState.Ready
            ? _session.ActiveBooruServices.Where(source => source.SupportsWatchers).ToArray() : [];
        foreach (var services in _downloadsWatcherSources.Keys.Except(active).ToArray()) RemoveDownloadsWatcherSource(services);
        foreach (BooruWorkbenchServices services in active)
        {
            if (_downloadsWatcherSources.ContainsKey(services)) continue;
            BooruWatcherListModel model = _session.GetBooruWatcherList(services);
            WatcherSource source = new(services, model);
            _downloadsWatcherSources.Add(services, source);
            model.Changed += OnDownloadsWatcherChanged;
            services.Queue.LocalStatesChanged += OnDownloadsWatcherChanged;
            OpenActions.Start(model.RefreshAsync, "downloads.watcher.list");
        }
        UpdateDownloadsWatcherCount();
    }

    private void RemoveDownloadsWatcherSource(BooruWorkbenchServices services)
    {
        if (_downloadsWatcherSources.Remove(services, out WatcherSource? source))
            source.Model.Changed -= OnDownloadsWatcherChanged;
        services.Queue.LocalStatesChanged -= OnDownloadsWatcherChanged;
    }

    private void EndDownloadsWatcherVisit()
    {
        if (_downloadsWatcherVisit is not { } visit) return;
        _downloadsWatcherVisit = null;
        CancelDownloadsWatcherRemoval();
        _downloadsWatcherMenu?.Close();
        _downloadsWatcherDetailsMenu?.Close();
        ++_downloadsWatcherNavigationRevision;
        visit.Cancel();
        visit.Dispose();
        if (_downloadsWatcherContent is { } content) content.Changed -= OnDownloadsWatcherChanged;
        _downloadsWatcherContent = null;
        _downloadsWatcherClock?.Stop();
        _downloadsWatcherClockRequested = false;
        _downloadsWatcherReport.Clear();
        _downloadsWatcherClockParked = false;
        _downloadsWatcherDetails = null;
        ResetDownloadsWatcherFindingsVisit();
        _downloadsWatcherFindingsPage = 0;
        SetDownloadsWatcherFindingRows([]);
        DownloadsWatcherFindingsPanel.MinHeight = 0;
        DownloadsWatcherFindingsPanel.IsVisible = false;
    }

    private void OnDownloadsWatcherChanged()
    {
        Interlocked.Exchange(ref _downloadsWatcherReadRequested, 1);
        _downloadsWatcherUpdate?.Request();
    }

    private void RefreshDownloadsWatcherLists()
    {
        if (!CanUseDownloadsWatchers) return;
        foreach (WatcherSource source in _downloadsWatcherSources.Values)
            OpenActions.Start(source.Model.RefreshAsync, "downloads.watcher.list");
    }

    private bool DownloadsWatcherNeedsContentChoice => _downloadsWatcherContent?.HasChoice == false;

    private string? DownloadsWatcherContentProblem()
    {
        if (_downloadsWatcherContent is not { HasChoice: false } content) return null;
        return content.Snapshot.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported
            ? Texts.T("booru.content.readError", BooruContentProfileStore.FileName)
            : Texts.T("booru.content.prompt");
    }

    private void RenderDownloadsWatchers()
    {
        int watcherCount = UpdateDownloadsWatcherCount();
        if (!DownloadsWatcherTabShowing) return;
        List<WatcherRow> rows = new();
        List<string> errors = new();
        int[] counts = new int[Enum.GetValues<DownloadsWatcherFilter>().Length];
        bool canCreateWatcher = CanOpenBooru && _session.ActiveBooruServices.Any(source => source.CanCreateWatchers);
        bool loading = !_restoreCompleted;
        bool sessionPaused = _session.Projection.IsPaused;
        bool contentBlocked = DownloadsWatcherNeedsContentChoice;
        string? contentProblem = DownloadsWatcherContentProblem();
        _downloadsWatcherHasRetry = false;
        foreach (WatcherSource source in _downloadsWatcherSources.Values)
        {
            IBooruSearchPort search = source.Services.Search;
            string name = search.InstanceId == BooruPostKey.DefaultInstance ? search.ProviderName : search.ProviderName + " · " + search.InstanceId;
            BooruWatcherListView view = source.Model.View;
            if (view.Status == BooruWatcherListStatus.Failed)
                errors.Add(name + " · " + Texts.T("booru.ui.watchers.loadFailed", BooruText.CodeText(view.Code)));
            loading |= view.Status == BooruWatcherListStatus.Loading;
            DateTimeOffset now = source.Services.Clock.GetUtcNow();
            string? grantProblem = GetWatcherAccountState(source.Services).GrantProblem;
            foreach (BooruWatcherRowView row in view.Rows)
            {
                BooruWatcherView watcher = row.Watcher;
                if (watcher.Status == BooruWatcherStatus.Removed) continue;
                DateTimeOffset? retry = DownloadsWatcherProjection.RetryAt(watcher, now);
                _downloadsWatcherHasRetry |= retry.HasValue;
                bool blocked = contentBlocked || view.Status == BooruWatcherListStatus.Failed
                    || BooruWatcherPresentation.AccountProblem(watcher, grantProblem) is not null;
                DownloadsWatcherFilter state = DownloadsWatcherProjection.State(watcher, retry, blocked, sessionPaused);
                bool pausedBySession = state == DownloadsWatcherFilter.Paused && watcher.Status != BooruWatcherStatus.Paused;
                counts[(int)state]++;
                if (_downloadsWatcherFilter != DownloadsWatcherFilter.All && state != _downloadsWatcherFilter) continue;
                rows.Add(new(source, DownloadsWatcherKey.From(search, row.WatcherId), name, watcher.Query,
                    Texts.T("downloads.watcher.state." + state),
                    DownloadsWatcherNextCheck(watcher, retry, blocked || sessionPaused, pausedBySession), state));
            }
        }
        ReplaceDownloadsWatcherRows(rows);
        bool anyRows = watcherCount != 0;
        bool showContentChoice = !loading && contentProblem is not null
            && (anyRows || _downloadsWatcherContent?.Snapshot.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported);
        bool hasErrors = errors.Count != 0;
        if (loading) errors.Add(Texts.T("booru.ui.watchers.loading"));
        else
        {
            if (showContentChoice) errors.Add(contentProblem!);
            if (rows.Count == 0 && (anyRows || (!hasErrors && !showContentChoice)))
                errors.Add(Texts.T(anyRows ? "downloads.watcher.filteredEmpty"
                    : canCreateWatcher ? "downloads.watcher.empty" : "booru.ui.status.unavailable"));
        }
        bool emptyState = rows.Count == 0 && !loading && !showContentChoice && !hasErrors;
        DownloadsWatcherListState.Classes.Set(WorkspaceEmptyState.TextClass, emptyState);
        DownloadsWatcherListState.Margin = emptyState ? new Thickness(0, WorkspaceMetrics.Space16, 0, WorkspaceMetrics.Space8) : default;
        SetInspectorText(DownloadsWatcherListState, string.Join(Environment.NewLine, errors));
        DownloadsWatcherListState.IsVisible = errors.Count != 0;
        DownloadsWatcherReload.IsVisible = _downloadsWatcherSources.Values.Any(source => source.Model.View.Status == BooruWatcherListStatus.Failed);
        DownloadsWatcherReload.IsEnabled = CanUseDownloadsWatchers;
        DownloadsWatcherContentRules.IsVisible = showContentChoice && CanOpenBooru;
        DownloadsWatcherContentRules.IsEnabled = CanUseDownloadsWatchers;
        counts[(int)DownloadsWatcherFilter.All] = watcherCount;
        DownloadsWatcherBrowse.IsVisible = canCreateWatcher;
        DownloadsWatcherBrowse.IsEnabled = CanUseDownloadsWatchers;
        UpdateDownloadsWatcherFilters(counts, watcherCount > 1 || _downloadsWatcherFilter != DownloadsWatcherFilter.All);
        RenderDownloadsWatcherInspector();
    }

    private int UpdateDownloadsWatcherCount()
    {
        int count = _downloadsWatcherSources.Values.Sum(source => source.Model.Count);
        bool loaded = _restoreCompleted && _downloadsWatcherSources.Values.All(source =>
            source.Model.View.Status is BooruWatcherListStatus.Ready or BooruWatcherListStatus.Empty);
        // Counted so a language can decline it (ru .one/.few) without changing the call site.
        string title = loaded ? Texts.Count("downloads.watcher.tabCount", count) : Texts.T("downloads.watcher.tab");
        if (Equals(BooruWatchersTab.Header, title)) return count;
        BooruWatchersTab.Header = title;
        AutomationProperties.SetName(BooruWatchersTab, title);
        ToolTip.SetTip(BooruWatchersTab, title);
        return count;
    }

    private void UpdateDownloadsWatcherFilters(int[] counts, bool showFilter)
    {
        if (DownloadsWatcherFilterPicker.IsDropDownOpen) return;
        foreach (DownloadsWatcherFilter filter in Enum.GetValues<DownloadsWatcherFilter>())
            _downloadsWatcherFilterOptions[(int)filter].Update(Texts.T("downloads.watcher.state." + filter), counts[(int)filter]);
        bool moveFocus = !showFilter && DownloadsWatcherFilterPicker.IsKeyboardFocusWithin;
        DownloadsWatcherFilterBar.IsVisible = showFilter;
        DownloadsWatcherListActions.IsVisible = showFilter || DownloadsWatcherBrowse.IsVisible;
        if (moveFocus && !DownloadsWatcherBrowse.Focus()) FocusDownloadsWatcherList();
    }

    private static string? DownloadsWatcherNextCheck(BooruWatcherView watcher, DateTimeOffset? retry, bool blocked, bool pausedBySession)
    {
        if (watcher.PauseUntilUtc is { } pauseUntil)
            return Texts.T("downloads.watcher.pausedUntil", BooruText.Time(pauseUntil));
        if (pausedBySession) return null;
        string next = BooruText.Time(!blocked && watcher.Status is (BooruWatcherStatus.Active or BooruWatcherStatus.Cooldown)
            ? watcher.NextCheckAt : null, "booru.ui.watcher.notScheduled");
        return retry is { } at ? Texts.T("downloads.watcher.retryAt", BooruText.Time(at)) : Texts.T("booru.ui.watcher.nextCheck", next);
    }

    private void ReplaceDownloadsWatcherRows(List<WatcherRow> rows)
    {
        if (_downloadsWatcherRows.SequenceEqual(rows)) return;
        if (TryPatchDownloadsWatcherTimes(rows)) return;
        _downloadsWatcherMenu?.Close();
        bool listHadFocus = DownloadsWatcherList.IsKeyboardFocusWithin;
        _downloadsWatcherRows = rows.ToArray();
        _restoringDownloadsWatcherSelection = true;
        try
        {
            DownloadsWatcherList.ItemsSource = _downloadsWatcherRows;
            DownloadsWatcherList.SelectedItem = rows.FirstOrDefault(row => row.Key == _downloadsWatcherSelection);
        }
        finally { _restoringDownloadsWatcherSelection = false; }
        if (listHadFocus) FocusDownloadsWatcherList();
        if (SelectedDownloadsWatcher is { } selected && !HasDownloadsWatcherDetails(selected))
            ReadDownloadsWatcherDetails();
        RefreshDownloadsToolbarEmptiness(false);
    }

    /// <summary>
    /// P-090: a retry countdown changes only the "next check" line. When every row keeps its identity, source, query,
    /// status and line shape, the realized cards get the new text and the rows are replaced in place: no new
    /// ItemsSource, no rebuilt cards, and selection, focus and scroll position stay where they are.
    /// </summary>
    private bool TryPatchDownloadsWatcherTimes(List<WatcherRow> rows)
    {
        if (rows.Count != _downloadsWatcherRows.Length) return false;
        for (int i = 0; i < rows.Count; i++)
        {
            WatcherRow old = _downloadsWatcherRows[i], next = rows[i];
            if (old with { Next = next.Next } != next || (old.Next is null) != (next.Next is null)) return false;
        }
        for (int i = 0; i < rows.Count; i++)
        {
            if (string.Equals(_downloadsWatcherRows[i].Next, rows[i].Next, StringComparison.Ordinal)) continue;
            if (DownloadsWatcherList.ContainerFromIndex(i) is Control container)
            {
                if (container.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(block => ReferenceEquals(block.Tag, DownloadsWatcherNextTextTag)) is { } time)
                {
                    time.Text = rows[i].Next;
                    ToolTip.SetTip(time, rows[i].Next);
                }
                AutomationProperties.SetName(container, DownloadsWatcherRowAccessibleName(rows[i]));
            }
            // An unrealized card reads the replaced row when it is realized.
            _downloadsWatcherRows[i] = rows[i];
        }
        DownloadsWatcherTimePatches++;
        return true;
    }

    /// <summary>Called when the shell is shown again: a parked watcher clock resumes and renders the current countdown once.</summary>
    private void ResumeDownloadsWatcherClock()
    {
        if (!_downloadsWatcherClockParked) return;
        _downloadsWatcherClockParked = false;
        if (_downloadsWatcherVisit is null || _isClosing) return;
        _downloadsWatcherClock?.Start();
        if (_downloadsWatcherHasRetry) RenderDownloadsWatchers();
    }

    private void FocusDownloadsWatcherList()
    {
        if (SelectedDownloadsWatcher is not { } row)
        {
            if (DownloadsWatcherFilterPicker.IsEffectivelyVisible) DownloadsWatcherFilterPicker.Focus();
            else if (!DownloadsWatcherBrowse.Focus()) BooruWatchersTab.Focus();
            return;
        }
        DownloadsWatcherList.ScrollIntoView(row);
        if (DownloadsWatcherList.ContainerFromItem(row)?.Focus() == true || !DownloadsWatcherList.Focus()) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (DownloadsWatcherTabShowing && ReferenceEquals(SelectedDownloadsWatcher, row) && DownloadsWatcherList.IsFocused)
                DownloadsWatcherList.ContainerFromItem(row)?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void ShowDownloadsWatcherDetails()
    {
        if (!DownloadsWatcherTabShowing || SelectedDownloadsWatcher is null) return;
        if (!_downloadsWatcherDetailsOpen) DownloadsWatcherInspector.Offset = default;
        _downloadsWatcherDetailsOpen = true;
        UpdateWorkspaceLayout();
        RenderDownloadsWatcherInspector();
    }

    private bool FocusFirstDownloadsWatcherAction() => new[]
    {
        DownloadsWatcherCheck, DownloadsWatcherPause, DownloadsWatcherMore, DownloadsWatcherOpenBooru,
        DownloadsWatcherOpenLatestLocal, DownloadsWatcherAccount, DownloadsWatcherOpenPost
    }.FirstOrDefault(button => button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)?.Focus() == true;

    private bool IsDownloadsWatcherSourceActive(WatcherSource source) =>
        !_isClosing && _profileDialog is null && _config.ShowBooruTools && _session.State == DesktopSessionState.Ready
        && _session.ActiveBooruServices.Contains(source.Services);

    private bool IsDownloadsWatcherCurrent(WatcherRow target) =>
        IsDownloadsWatcherSourceActive(target.Owner)
        && target.Owner.Model.View is { Status: BooruWatcherListStatus.Ready } view
        && FindDownloadsWatcher(target, view) is not null;

    private static BooruWatcherRowView? FindDownloadsWatcher(WatcherRow target, BooruWatcherListView view) =>
        view.Rows.FirstOrDefault(row => row.WatcherId == target.Key.WatcherId && row.Watcher.Status != BooruWatcherStatus.Removed);

    private void ReadDownloadsWatcherDetails()
    {
        ++_downloadsWatcherDetailsRevision;
        if (SelectedDownloadsWatcher is null)
        {
            _downloadsWatcherDetails = null;
            return;
        }
        if (_readingDownloadsWatcherDetails || !DownloadsWatcherTabShowing) return;
        OpenActions.Start(ReadDownloadsWatcherDetailsAsync, "downloads.watcher.findings");
    }

    private async Task ReadDownloadsWatcherDetailsAsync()
    {
        _readingDownloadsWatcherDetails = true;
        try
        {
            while (_downloadsWatcherVisit is { } visit && DownloadsWatcherTabShowing && SelectedDownloadsWatcher is { } selected
                && IsDownloadsWatcherCurrent(selected))
            {
                long revision = _downloadsWatcherDetailsRevision;
                CancellationToken token = visit.Token;
                DesktopSessionHost session = _session;
                BooruContentFilter? filter = _downloadsWatcherContent?.Snapshot.Filter;
                long findingsRevision = selected.Owner.Model.FindingsRevision;
                DownloadsWatcherFindings? findings;
                try
                {
                    findings = await Task.Run(() =>
                        DownloadsWatcherProjection.Findings(session.ReadBooruCatalog(), selected.Key, filter, token,
                            Storage.LegacyTrashStore.ReadReservations(session.ProfileDirectory)), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { continue; }
                if (revision != _downloadsWatcherDetailsRevision || !ReferenceEquals(filter, _downloadsWatcherContent?.Snapshot.Filter)
                    || findingsRevision != selected.Owner.Model.FindingsRevision) continue;
                if (!token.IsCancellationRequested && ReferenceEquals(session, _session) && DownloadsWatcherTabShowing
                    && SelectedDownloadsWatcher is { } current && current.Key == selected.Key
                    && ReferenceEquals(current.Owner, selected.Owner) && IsDownloadsWatcherCurrent(selected))
                {
                    _downloadsWatcherDetails = (selected.Owner, selected.Key, findings, filter, findingsRevision);
                    RenderDownloadsWatcherInspector();
                }
                return;
            }
        }
        finally { _readingDownloadsWatcherDetails = false; }
    }

    private void RenderDownloadsWatcherInspector()
    {
        if (!DownloadsWatcherTabShowing || !WorkspaceInspector.IsVisible) return;
        if (SelectedDownloadsWatcher is not { } selected || FindDownloadsWatcher(selected, selected.Owner.Model.View) is not { } row)
        {
            _downloadsWatcherDetailsMenu?.Close();
            InspectorHeading.IsVisible = true;
            DownloadsWatcherHeading.IsVisible = false;
            DownloadsWatcherInspector.IsVisible = DownloadsWatcherActions.IsVisible = InspectorPreviewHeader.IsVisible = false;
            _downloadsWatcherMediaCount = null;
            InspectorEmptyState.IsVisible = true;
            ResetDownloadsWatcherFindingsVisit();
            SetDownloadsWatcherFindingRows([]);
            DownloadsWatcherFindingsPanel.MinHeight = 0;
            DownloadsWatcherFindingsPanel.IsVisible = false;
            return;
        }
        InspectorEmptyState.IsVisible = false;
        InspectorHeading.IsVisible = false;
        DownloadsWatcherHeading.IsVisible = true;
        DownloadsWatcherInspector.IsVisible = DownloadsWatcherActions.IsVisible = InspectorPreviewHeader.IsVisible = true;
        DownloadsWatcherInfoBody.IsVisible = ActiveInspectorTab == InspectorDetailTab.Info;
        DownloadsWatcherResultsBody.IsVisible = !DownloadsWatcherInfoBody.IsVisible;
        RenderDownloadsWatcherDetails(selected, row);
    }

    private void RenderDownloadsWatcherDetails(WatcherRow selected, BooruWatcherRowView row)
    {
        WatcherSource source = selected.Owner;
        BooruWatcherView watcher = row.Watcher;
        if (DownloadsWatcherQuery.Text != watcher.Query)
        {
            DownloadsWatcherQuery.Text = watcher.Query;
            ToolTip.SetTip(DownloadsWatcherQuery, watcher.Query);
        }
        if (DownloadsWatcherStatus.Text != selected.Status)
        {
            DownloadsWatcherStatus.Text = selected.Status;
            AutomationProperties.SetName(DownloadsWatcherStatus, selected.Status);
        }
        DownloadsWatcherStatusChip.Classes.Set("workspace-status-active",
            selected.State is DownloadsWatcherFilter.Waiting or DownloadsWatcherFilter.Checking);
        DownloadsWatcherStatusChip.Classes.Set("workspace-status-warning", selected.State == DownloadsWatcherFilter.Paused);
        DownloadsWatcherStatusChip.Classes.Set("workspace-status-error", selected.State == DownloadsWatcherFilter.Blocked);
        string lastCheck = Texts.T("booru.ui.watcher.lastCheck", BooruText.Time(watcher.LastCheckedAt, "booru.ui.watcher.never"));
        SetInspectorText(DownloadsWatcherSource, selected.Source);
        SetInspectorText(DownloadsWatcherLastCheck, lastCheck);
        SetInspectorText(DownloadsWatcherTiming, selected.Next);
