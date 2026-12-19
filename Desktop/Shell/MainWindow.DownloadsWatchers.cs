using System;
using System.Collections.Concurrent;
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
using MeowChan.Archive;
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
        internal ConcurrentDictionary<long, WatcherFindingInvalidation> Invalidations { get; } = new();
        internal Action<WatcherFindingInvalidation>? Invalidate { get; set; }
        internal Action? UnspecifiedInvalidation { get; set; }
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
    private Func<bool>? _downloadsWatcherMenuCurrent;
    private Func<bool>? _downloadsWatcherDetailsMenuCurrent;
    private readonly BooruWatcherCheckReportExpander _downloadsWatcherReport = new() { GroupResults = true };
    private DispatcherTimer? _downloadsWatcherClock;
    private CancellationTokenSource? _downloadsWatcherVisit;
    private BooruWorkspaceContent? _downloadsWatcherContent;
    private DownloadsWatcherFilter _downloadsWatcherFilter = DownloadsWatcherFilter.All;
    private DownloadsWatcherKey? _downloadsWatcherSelection;
    private bool _restoringDownloadsWatcherSelection;
    private bool _downloadsWatcherDetailsOpen;
    private WatcherAction _downloadsWatcherPauseAction = WatcherAction.Pause;
    private bool _downloadsWatcherHasRetry;
    private long _downloadsWatcherNavigationRevision;
    private long _downloadsWatcherDetailsRevision;
    private bool _readingDownloadsWatcherDetails;
    private sealed record WatcherDetails(WatcherSource Owner, DownloadsWatcherKey Key, DownloadsWatcherFindings? Findings,
        BooruContentFilter? Filter, long FindingsRevision, BooruCatalogSnapshot? Catalog);
    private WatcherDetails? _downloadsWatcherDetails;
    private (WatcherDetails Details, long ReadRevision)? _pendingWatcherDetails;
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
        DownloadsWatcherNewFindingsIcon.Content = CommandBindings.NamedIcon("filter");
        DownloadsWatcherNewFindings.IsCheckedChanged += (_, _) =>
            DownloadsWatcherNewFindingsIcon.Content = CommandBindings.NamedIcon(DownloadsWatcherNewFindings.IsChecked == true ? "check" : "filter");

        CommandBindings.EnsureIconBeforeText(DownloadsWatcherRemoveCancel, "x", wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(DownloadsWatcherRemoveConfirm,
            CommandCatalog.Get(DownloadsWatcherIconCommand(WatcherAction.Remove)).Icon, wrapLabel: true);
        foreach ((Button button, string command) in new (Button, string)[]
        {
            (DownloadsWatcherReload, "watch.check"),
            (DownloadsWatcherContentRules, "rules.edit-scope"),
            (DownloadsWatcherBrowse, "booru.search.watch"),
            (DownloadsWatcherAccount, DownloadsWatcherIconCommand(WatcherAction.Account))
        })
            CommandBindings.EnsureIconBeforeText(button, CommandCatalog.Get(command).Icon, wrapLabel: true);

        _downloadsWatcherUpdate = new(() =>
        {
            bool read = Interlocked.Exchange(ref _downloadsWatcherReadRequested, 0) != 0;
            if (_downloadsWatcherClockRequested)
            {
                _downloadsWatcherClockRequested = false;
                DownloadsWatcherClockRenders++;
            }
            PublishDownloadsWatcherDetails();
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
        var tabLabel = new FuncDataTemplate<string>((label, _) => new TrimTipTextBlock { Text = label, AlwaysTip = true });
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
        _downloadsWatcherDetailsMenu = new ContextMenuHost(InspectorMoreActions,
            () => SelectedDownloadsWatcher is { } target ? ComposeDownloadsWatcherDetailsMenu(target) : null,
            fallbackFocus: () => { if (!InspectorMoreActions.Focus() && !FocusFirstDownloadsWatcherAction()) FocusDownloadsWatcherList(); },
            acceptSource: _ => IsDownloadsWatcherTab, toggle: true);
        _threadInspectorMoreFlyout = InspectorMoreActions.Flyout;
        InspectorMoreActions.Click += (_, _) =>
        {
            if (IsDownloadsWatcherTab) _downloadsWatcherDetailsMenu.Activate();
        };
        DownloadsWatcherFilterPicker[!ItemsControl.ItemTemplateProperty] = new DynamicResourceExtension("Workspace.CountedPopupOption");
        DownloadsWatcherFilterPicker.HorizontalAlignment = HorizontalAlignment.Stretch;
        DownloadsWatcherFilterPicker.SelectionBoxItemTemplate = new FuncDataTemplate<CountedPopupOption>((_, _) => new TrimTipTextBlock
        {
            [!TextBlock.TextProperty] = new Binding(nameof(CountedPopupOption.Summary))
        });
        DownloadsWatcherFilterPicker.ItemsSource = _downloadsWatcherFilterOptions;
        DownloadsWatcherFilterPicker.SelectedIndex = (int)_downloadsWatcherFilter;
        DownloadsWatcherFilterPicker.DropDownClosed += (_, _) => RenderDownloadsWatchers();
        DownloadsWatcherFilterPicker.SelectionChanged += (_, _) =>
        {
            int index = DownloadsWatcherFilterPicker.SelectedIndex;
            if (index < 0 || index == (int)_downloadsWatcherFilter) return;
            _downloadsWatcherMenu?.Close();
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
            ResetDownloadsWatcherGrid();
            ClearDownloadsWatcherInfoScope();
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
        InitializeDownloadsWatcherGrid();
        InitializeDownloadsWatcherInfo();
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

    private void ArrangeDownloadsTabsHeader()
    {
        double width = DownloadsListHeader.Bounds.Width;
        if (width <= 0) width = Bounds.Width;
        bool compact = width is > 0 and < 620;
        bool watchers = IsDownloadsWatcherTab;
        // Keep the setup button in its own trailing column as the watcher toolbar appears and disappears.
        WorkspaceListActions.HorizontalAlignment = watchers ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        double setupWidth = width < 460 ? 88 : 160;
        // Bound the tabs before the action slot is measured so localized tab titles
        // leave room for Search, Filter, Columns, Details and the overflow button.
        double tabSpace = width - (watchers ? setupWidth + 132 : 248);
        double tabShare = _config.ShowBooruTools ? 0.29 : 0.5;
        double minimumTabWidth = watchers ? 24 : 48;
        ThreadsTab.MaxWidth = BoardsTab.MaxWidth = compact ? Math.Max(minimumTabWidth, tabSpace * tabShare) : double.PositiveInfinity;
        BooruWatchersTab.MaxWidth = compact ? Math.Max(minimumTabWidth, tabSpace * 0.42) : double.PositiveInfinity;
        WorkspaceListActions.Margin = compact && !watchers ? default : new Thickness(WorkspaceMetrics.Space4, 0, 0, 0);
        DownloadsWatcherBrowse.MaxWidth = compact ? setupWidth : double.PositiveInfinity;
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
        string setupHint = Texts.T("downloads.watcher.setupHint");
        ToolTip.SetTip(DownloadsWatcherBrowse, setupHint);
        AutomationProperties.SetHelpText(DownloadsWatcherBrowse, setupHint);
        RenderDownloadsWatchers();
    }

    private void RefreshDownloadsWatcherVisit(bool coalesceProgress)
    {
        if (!_workspaceInitialized) return;
        if (!_config.ShowBooruTools && IsDownloadsWatcherTab) DownloadsTabs.SelectedItem = ThreadsTab;
        BooruWatchersTab.IsVisible = _config.ShowBooruTools;
        RefreshDownloadsWatcherSources();
        if (_galleryCoversWorkspace && _selectedPage == WorkspacePage.Downloads && IsDownloadsWatcherTab && !_isClosing) return;
        if (!DownloadsWatcherTabShowing)
        {
            DownloadsWatcherBrowse.IsVisible = false;
            EndDownloadsWatcherVisit();
            return;
        }

        bool entering = _downloadsWatcherVisit is null;
        _downloadsWatcherVisit ??= new();
        bool contentChanged = !ReferenceEquals(_downloadsWatcherContent, _session.BooruContent);
        if (contentChanged)
        {
            if (_downloadsWatcherContent is { } previous)
            {
                previous.Changed -= OnDownloadsWatcherRulesChanged;
                previous.PreviewPresentationChanged -= OnLocalBooruPreviewPresentationChanged;
            }
            _downloadsWatcherContent = _session.BooruContent;
            if (_downloadsWatcherContent is { } content)
            {
                content.Changed += OnDownloadsWatcherRulesChanged;
                content.PreviewPresentationChanged += OnLocalBooruPreviewPresentationChanged;
            }
            _downloadsWatcherDetails = null;
            ResetDownloadsWatcherGrid();
        }
        if (entering) _downloadsWatcherClock?.Start();
        if (entering || contentChanged) ReadDownloadsWatcherDetails();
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
            source.Invalidate = change => OnDownloadsWatcherFindingInvalidated(source, change);
            model.FindingInvalidated += source.Invalidate;
            source.UnspecifiedInvalidation = () => OnDownloadsWatcherUnspecifiedInvalidation(source);
            model.FindingsInvalidated += source.UnspecifiedInvalidation;
            services.Queue.LocalStatesChanged += OnDownloadsWatcherChanged;
            OpenActions.Start(model.RefreshAsync, "downloads.watcher.list");
        }
        UpdateDownloadsWatcherCount();
    }

    private void RemoveDownloadsWatcherSource(BooruWorkbenchServices services)
    {
        if (_downloadsWatcherSources.Remove(services, out WatcherSource? source))
        {
            source.Model.Changed -= OnDownloadsWatcherChanged;
            source.Model.FindingInvalidated -= source.Invalidate;
            source.Model.FindingsInvalidated -= source.UnspecifiedInvalidation;
        }
        services.Queue.LocalStatesChanged -= OnDownloadsWatcherChanged;
    }

    private void EndDownloadsWatcherVisit()
    {
        if (_downloadsWatcherVisit is not { } visit) return;
        _downloadsWatcherVisit = null;
        CancelDownloadsWatcherRemoval();
        _downloadsWatcherMenuCurrent = _downloadsWatcherDetailsMenuCurrent = null;
        _downloadsWatcherMenu?.Close();
        _downloadsWatcherDetailsMenu?.Close();
        ++_downloadsWatcherNavigationRevision;
        visit.Cancel();
        visit.Dispose();
        if (_downloadsWatcherContent is { } content)
        {
            content.Changed -= OnDownloadsWatcherRulesChanged;
            content.PreviewPresentationChanged -= OnLocalBooruPreviewPresentationChanged;
        }
        _downloadsWatcherContent = null;
        _downloadsWatcherClock?.Stop();
        _downloadsWatcherClockRequested = false;
        _downloadsWatcherReport.Clear();
        _downloadsWatcherClockParked = false;
        _downloadsWatcherDetails = null;
        ResetDownloadsWatcherFindingsVisit();
        _pendingWatcherDetails = null;
        ResetDownloadsWatcherGrid();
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
        if (_downloadsWatcherMenu?.OpenMenu is not null && _downloadsWatcherMenuCurrent?.Invoke() != true)
        {
            _downloadsWatcherMenuCurrent = null;
            _downloadsWatcherMenu.Close();
        }
        if (_downloadsWatcherDetailsMenu?.OpenMenu is not null && _downloadsWatcherDetailsMenuCurrent?.Invoke() != true)
        {
            _downloadsWatcherDetailsMenuCurrent = null;
            _downloadsWatcherDetailsMenu.Close();
        }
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
                    FormatDownloadsWatcherNextCheck(watcher, retry, blocked || sessionPaused, pausedBySession), state));
            }
        }
        if (!ReplaceDownloadsWatcherRows(rows))
        {
            RenderDownloadsWatcherInspector();
            return;
        }
        bool anyRows = watcherCount != 0;
        bool showContentChoice = !loading && contentProblem is not null
            && (anyRows || _downloadsWatcherContent?.Snapshot.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported);
        bool hasErrors = errors.Count != 0;
        bool emptyState = rows.Count == 0 && !loading && !showContentChoice && !hasErrors;
        string emptyKey = anyRows ? "downloads.watcher.filteredEmpty"
            : canCreateWatcher ? "downloads.watcher.empty" : "booru.ui.status.unavailable";
        if (loading) errors.Add(Texts.T("booru.ui.watchers.loading"));
        else
        {
            if (showContentChoice) errors.Add(contentProblem!);
            if (rows.Count == 0 && anyRows && !emptyState) errors.Add(Texts.T(emptyKey));
        }
        DownloadsWatchersEmptyState.IsVisible = emptyState;
        if (emptyState) DownloadsWatchersEmptyState.Show(Texts.T(emptyKey),
            title: Texts.T(anyRows ? "emptyState.filtered.title" : "emptyState.watchers.title"));
        SetInspectorText(DownloadsWatcherListState, string.Join(Environment.NewLine, errors));
        DownloadsWatcherListState.IsVisible = errors.Count != 0;
        DownloadsWatcherReload.IsVisible = _downloadsWatcherSources.Values.Any(source => source.Model.View.Status == BooruWatcherListStatus.Failed);
        DownloadsWatcherReload.IsEnabled = CanUseDownloadsWatchers;
        DownloadsWatcherContentRules.IsVisible = showContentChoice && CanOpenBooru;
        DownloadsWatcherContentRules.IsEnabled = CanUseDownloadsWatchers;
        DownloadsWatcherRecoveryActions.IsVisible = DownloadsWatcherReload.IsVisible || DownloadsWatcherContentRules.IsVisible;
        counts[(int)DownloadsWatcherFilter.All] = watcherCount;
        DownloadsWatcherBrowse.IsVisible = canCreateWatcher;
        DownloadsWatcherBrowse.IsEnabled = CanUseDownloadsWatchers;
        UpdateDownloadsWatcherFilters(counts, watcherCount > 1 || _downloadsWatcherFilter != DownloadsWatcherFilter.All);
        DownloadsWatcherListHeader.IsVisible = DownloadsWatcherFilterBar.IsVisible || DownloadsWatcherListState.IsVisible
            || DownloadsWatcherRecoveryActions.IsVisible;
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
        if (moveFocus && !DownloadsWatcherBrowse.Focus()) FocusDownloadsWatcherList();
    }

    private static string? FormatDownloadsWatcherNextCheck(BooruWatcherView watcher, DateTimeOffset? retry, bool blocked, bool pausedBySession)
    {
        if (watcher.PauseUntilUtc is { } pauseUntil)
            return Texts.T("downloads.watcher.pausedUntil", BooruText.Time(pauseUntil));
        if (pausedBySession) return null;
        string next = BooruText.Time(!blocked && watcher.Status is (BooruWatcherStatus.Active or BooruWatcherStatus.Cooldown)
            ? watcher.NextCheckAt : null, "booru.ui.watcher.notScheduled");
        return retry is { } at ? Texts.T("downloads.watcher.retryAt", BooruText.Time(at)) : Texts.T("booru.ui.watcher.nextCheck", next);
    }

    private bool ReplaceDownloadsWatcherRows(List<WatcherRow> rows)
    {
        if (_downloadsWatcherRows.SequenceEqual(rows) || TryPatchDownloadsWatcherTimes(rows)) return true;
        if (_downloadsWatcherMenu?.OpenMenu is { } menu && _downloadsWatcherMenuCurrent?.Invoke() == true)
        {
            // Keep the mounted anchor if the open menu's target is unchanged, for example when
            // another row updates or a queued refresh crosses a retry countdown boundary.
            menu.Closed -= RefreshDownloadsWatcherRowsAfterMenu;
            menu.Closed += RefreshDownloadsWatcherRowsAfterMenu;
            return false;
        }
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
        if (SelectedDownloadsWatcher is { } selected && !HasDownloadsWatcherDetailsScope(selected)
            && _pendingWatcherDetails is null && !_readingDownloadsWatcherDetails)
            ReadDownloadsWatcherDetails();
        RefreshDownloadsToolbarEmptiness(false);
        return true;
    }

    private void RefreshDownloadsWatcherRowsAfterMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu) menu.Closed -= RefreshDownloadsWatcherRowsAfterMenu;
        if (DownloadsWatcherTabShowing) _downloadsWatcherUpdate?.Request();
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
        DownloadsWatcherCheck, DownloadsWatcherPause, InspectorMoreActions, DownloadsWatcherOpenBooru,
        DownloadsWatcherOpenLatestLocal, DownloadsWatcherAccount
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

    internal Action? BeforeDownloadsWatcherScanForTests { get; set; }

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
                // This scan reads the latest state, including changes queued before selection or reentry.
                // Keep the scheduled list render, and let changes after this point request another scan.
                Interlocked.Exchange(ref _downloadsWatcherReadRequested, 0);
                long revision = _downloadsWatcherDetailsRevision;
                CancellationToken token = visit.Token;
                DesktopSessionHost session = _session;
                BooruContentFilter? filter = _downloadsWatcherContent?.Snapshot.Filter;
                long findingsRevision = selected.Owner.Model.FindingsRevision;
                var watcher = FindDownloadsWatcher(selected, selected.Owner.Model.View)?.Watcher;
                var report = watcher is { } currentWatcher && currentWatcher.FindingsRevision == findingsRevision
                    && ReferenceEquals(filter, currentWatcher.FindingsFilter) ? currentWatcher.LastCheckReport : null;
                bool hideSensitive = _downloadsWatcherContent?.Snapshot.Settings.SensitivePreviewTreatment == BooruPreviewTreatment.Hide;
                BooruCatalogSnapshot? catalog = null;
                DownloadsWatcherFindings? findings;
                try
                {
                    findings = await Task.Run(() =>
                    {
                        BeforeDownloadsWatcherScanForTests?.Invoke();
                        catalog = session.ReadBooruCatalog();
                        return DownloadsWatcherProjection.Findings(catalog, selected.Key, filter, token,
                            Storage.LegacyTrashStore.ReadReservations(session.ProfileDirectory), selected.Owner.Services.Queue, report,
                            hideSensitive: hideSensitive);
                    }, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { continue; }
                if (revision != _downloadsWatcherDetailsRevision || !ReferenceEquals(filter, _downloadsWatcherContent?.Snapshot.Filter)
                    || findingsRevision != selected.Owner.Model.FindingsRevision) continue;
                if (!token.IsCancellationRequested && ReferenceEquals(session, _session) && DownloadsWatcherTabShowing
                    && SelectedDownloadsWatcher is { } current && current.Key == selected.Key
                    && ReferenceEquals(current.Owner, selected.Owner) && IsDownloadsWatcherCurrent(selected))
                {
                    _pendingWatcherDetails = (new(selected.Owner, selected.Key, findings, filter, findingsRevision, catalog), revision);
                    _downloadsWatcherUpdate?.Request();
                }
                return;
            }
        }
        finally { _readingDownloadsWatcherDetails = false; }
    }

    private void RenderDownloadsWatcherInspector()
    {
        if (!DownloadsWatcherTabShowing || !WorkspaceInspector.IsVisible) return;
        RefreshDownloadsDetailsNavigation();
        if (SelectedDownloadsWatcher is not { } selected || FindDownloadsWatcher(selected, selected.Owner.Model.View) is not { } row)
        {
            _downloadsWatcherDetailsMenu?.Close();
            ClearDownloadsWatcherInfoScope();
            InspectorSelection.IsVisible = false;
            InspectorThreadStatus.Present(null, null);
            ShowInspectorProblems([]);
            DownloadsWatcherInspector.IsVisible = DownloadsWatcherResultsBody.IsVisible = InspectorPreviewHeader.IsVisible = false;
            InspectorMediaSection.IsVisible = false;
            InspectorEmptyState.IsVisible = true;
            LocalizeInspectorEmptyState();
            ResetDownloadsWatcherFindingsVisit();
            ResetDownloadsWatcherGrid();
            return;
        }
        InspectorEmptyState.IsVisible = false;
        InspectorSelection.IsVisible = true;
        InspectorPreviewHeader.IsVisible = !_downloadsDetailsBar;
        RenderDownloadsWatcherDetails(selected, row);
    }

    private void RenderDownloadsWatcherDetails(WatcherRow selected, BooruWatcherRowView row)
    {
        WatcherSource source = selected.Owner;
        BooruWatcherView watcher = row.Watcher;
        SynchronizeDownloadsWatcherInvalidations(selected);
        var findings = HasDownloadsWatcherDetailsScope(selected) ? _downloadsWatcherDetails?.Findings : null;
        if (findings is not null && (_withdrawnWatcherFindings.Count != 0 || _session.LocalMediaCatalog?.HasObservationsInProgress == true))
        {
            var allowed = findings.Rows.Where(row => WatcherFindingEvidenceAllows(row.Post)).ToArray();
            int[] counts = new int[findings.StateCounts.Length];
            foreach (var finding in allowed) counts[(int)finding.State]++;
            findings = findings with { Rows = allowed, StateCounts = counts };
        }
        string? contentProblem = DownloadsWatcherContentProblem();
        var accountState = GetWatcherAccountState(source.Services);
        string? account = BooruWatcherPresentation.AccountProblem(watcher, accountState.GrantProblem);
        DateTimeOffset now = source.Services.Clock.GetUtcNow();
        DateTimeOffset? retry = DownloadsWatcherProjection.RetryAt(watcher, now);
        List<string> reasons = new();
        if (contentProblem is not null) reasons.Add(contentProblem);
        if (account is not null) reasons.Add(Texts.T(account));
        if (!watcher.BaselineEstablished) reasons.Add(Texts.T("booru.ui.watcher.createHint"));
        var report = watcher.FindingsRevision == source.Model.FindingsRevision
            && ReferenceEquals(watcher.FindingsFilter, _downloadsWatcherContent?.Snapshot.Filter)
            ? watcher.LastCheckReport : null;
        if (report is not null && findings is not null)
        {
            var allowedPosts = findings.Rows.Select(finding => finding.Post.PostId).ToHashSet(StringComparer.Ordinal);
            if (report.Rows.Any(finding => !allowedPosts.Contains(finding.PostId)))
                report = report with { Rows = report.Rows.Where(finding => allowedPosts.Contains(finding.PostId)).ToArray() };
        }
        if (watcher.BudgetLimited) reasons.Add(Texts.T("booru.ui.watcher.budget"));
        if (watcher.Status == BooruWatcherStatus.Paused) reasons.Add(Texts.T("downloads.watcher.pausedHelp"));
        if (_session.Projection.IsPaused) reasons.Add(BooruText.CodeText(BooruCodes.SessionPaused));
        string? waitCode = watcher.ErrorCode ?? (retry.HasValue ? watcher.LastCheck?.Code : null);
        if (account is null && waitCode is not null && (watcher.Status == BooruWatcherStatus.Error || retry.HasValue))
            reasons.Add(waitCode is BooruCodes.SourceUnavailable or BooruCodes.WorkerUnavailable
                ? Texts.T("booru.failure.source_unavailable") : BooruText.CodeText(waitCode));
        var problems = HasDownloadsWatcherDetailsScope(selected)
            ? _downloadsWatcherDetails?.Findings?.Problems.Where(problem => WatcherFindingEvidenceAllows(problem.Finding.Post)).Select(finding => new InspectorProblem(
                finding.Failure is { } failure ? DiagnosticFailurePresentation.Short(failure, DiagnosticOperation.Media) : Texts.T(finding.CauseKey),
                finding.Name, finding.Detail, finding.Attempts, finding.FailedAt, finding.Source, Finding: finding)).ToArray() ?? []
            : [];
        PresentWatcherHeader(selected, row, findings);
        ShowInspectorProblems(problems, watcherDetailsCurrent: HasDownloadsWatcherDetails(selected));
        DownloadsWatcherInspector.IsVisible = !_downloadsDetailsBar && ActiveInspectorTab == InspectorDetailTab.Info;
        DownloadsWatcherResultsBody.IsVisible = !_downloadsDetailsBar && ActiveInspectorTab == InspectorDetailTab.Media;
        SetInspectorText(DownloadsWatcherReason, string.Join(Environment.NewLine, reasons));
        DownloadsWatcherReasonBlock.IsVisible = reasons.Count != 0;
        DownloadsWatcherReasonBlock.Type = account != null || contentProblem != null
            ? NotificationType.Warning : watcher.Status == BooruWatcherStatus.Error ? NotificationType.Error : NotificationType.Information;
        string? unavailable = DownloadsWatcherUnavailable(selected, source.Model.View);
        DownloadsWatcherRemoval.IsVisible = row.ConfirmingRemoval && _downloadsWatcherRemovalTarget?.Key == selected.Key && unavailable is null;
        SetInspectorText(DownloadsWatcherRemovePrompt, Texts.T("booru.ui.watcher.removeAsk", watcher.Query));
        string removeHelp = DownloadsWatcherRemovePrompt.Text + " " + Texts.T("booru.ui.watchers.removeNote");
        AutomationProperties.SetHelpText(DownloadsWatcherRemoveCancel, removeHelp);
        AutomationProperties.SetName(DownloadsWatcherRemoveConfirm, Texts.T("booru.ui.watcher.removeFor", watcher.Query));
        AutomationProperties.SetHelpText(DownloadsWatcherRemoveConfirm, removeHelp);
        DownloadsWatcherRemoveConfirm.IsEnabled = unavailable is null && source.Model.RemoveBlock(row) == BooruWatcherBlock.None;
        DownloadsWatcherAccount.IsVisible = account is not null && accountState.Scope is not null;
        SetDownloadsWatcherButton(DownloadsWatcherAccount, DownloadsWatcherActionLabelKey(WatcherAction.Account), null, unavailable);
        RenderDownloadsWatcherFindings(selected, watcher, findings);
        RenderDownloadsWatcherInfo(selected, row, findings, report);
    }

    private static void SetDownloadsWatcherButton(Button button, string labelKey, string? accessibleName, string? problem)
    {
        string label = Texts.T(labelKey);
        if (!Equals(button.Content, label)) button.Content = label;
        button.IsEnabled = problem is null;
        if (accessibleName is not null && AutomationProperties.GetName(button) != accessibleName)
            AutomationProperties.SetName(button, accessibleName);
        string? tip = problem ?? accessibleName;
        if (AutomationProperties.GetHelpText(button) != (tip ?? string.Empty))
            AutomationProperties.SetHelpText(button, tip ?? string.Empty);
        ToolTip.SetShowOnDisabled(button, true);
        SetInspectorTip(button, tip);
    }

    private void CompleteDownloadsWatcherRemoval(bool confirm)
    {
        if (_downloadsWatcherRemovalTarget is not { } target || SelectedDownloadsWatcher?.Key != target.Key) return;
        BooruWatcherListModel model = target.Owner.Model;
        BooruWatcherListView view = model.View;
        if (DownloadsWatcherUnavailable(target, view) is not null
            || FindDownloadsWatcher(target, view) is not { ConfirmingRemoval: true } row) return;
        if (confirm)
        {
            if (model.RemoveBlock(row) == BooruWatcherBlock.None)
            {
                int index = DownloadsWatcherList.SelectedIndex;
                DownloadsWatcherKey? next = index + 1 < _downloadsWatcherRows.Length ? _downloadsWatcherRows[index + 1].Key : null;
                DownloadsWatcherKey? previous = index > 0 ? _downloadsWatcherRows[index - 1].Key : null;
                bool fromDetails = _downloadsWatcherRemovalFromDetails;
                long navigation = _downloadsWatcherNavigationRevision;
                _downloadsWatcherRemovalTarget = null;
                _downloadsWatcherRemovalFromDetails = false;
                OpenActions.Start(async () =>
                {
                    BooruWatcherCommandResult? result = await model.ConfirmRemovalAsync(target.Key.WatcherId);
                    if (!DownloadsWatcherTabShowing || navigation != _downloadsWatcherNavigationRevision) return;
                    RenderDownloadsWatchers();
                    if (result?.Status != BooruWatcherCommandStatus.Done)
                    {
                        if (!fromDetails || !InspectorMoreActions.Focus()) FocusDownloadsWatcherList();
                        return;
                    }
                    if (_workspaceNarrowLayout || _downloadsWatcherRows.Length == 0)
                    {
                        _downloadsWatcherDetailsOpen = false;
                        UpdateWorkspaceLayout();
                    }
                    WatcherRow? neighbor = Array.Find(_downloadsWatcherRows, row => row.Key == next)
                        ?? Array.Find(_downloadsWatcherRows, row => row.Key == previous);
                    if (neighbor is null) DownloadsWatcherList.SelectedIndex = Math.Min(index, _downloadsWatcherRows.Length - 1);
                    else DownloadsWatcherList.SelectedItem = neighbor;
                    FocusDownloadsWatcherList();
                }, "booru.ui.watcher.remove");
            }
        }
        else
        {
            bool fromDetails = _downloadsWatcherRemovalFromDetails;
            CancelDownloadsWatcherRemoval();
            RenderDownloadsWatcherInspector();
            if (!fromDetails || !InspectorMoreActions.Focus()) FocusDownloadsWatcherList();
        }
    }

    private void CancelDownloadsWatcherRemoval()
    {
        if (_downloadsWatcherRemovalTarget is not { } target) return;
        _downloadsWatcherRemovalTarget = null;
        _downloadsWatcherRemovalFromDetails = false;
        target.Owner.Model.CancelRemoval(target.Key.WatcherId);
    }

    private bool HasDownloadsWatcherDetailsScope(WatcherRow target) =>
        _downloadsWatcherDetails is { } details && details.Key == target.Key && ReferenceEquals(details.Owner, target.Owner)
        && ReferenceEquals(details.Filter, _downloadsWatcherContent?.Snapshot.Filter);

    private bool HasDownloadsWatcherDetails(WatcherRow target) =>
        HasDownloadsWatcherDetailsScope(target) && _downloadsWatcherDetails?.FindingsRevision == target.Owner.Model.FindingsRevision;

    private bool CurrentDownloadsWatcherFinding(WatcherRow target, DownloadsWatcherFinding finding) =>
        HasDownloadsWatcherDetails(target) && IsDownloadsWatcherCurrent(target)
        && finding.Post.SourceId == target.Key.SourceId && finding.Post.InstanceId == target.Key.InstanceId
        && _downloadsWatcherDetails?.Findings?.Rows.Contains(finding) == true
        && WatcherFindingEvidenceAllows(finding.Post);

    private static WatcherAction DownloadsWatcherPauseAction(BooruWatcherRowView row) =>
        row.Watcher.Status == BooruWatcherStatus.Paused ? WatcherAction.Resume : WatcherAction.Pause;

    private static string DownloadsWatcherIconCommand(WatcherAction action) => action switch
    {
        WatcherAction.Check => "watch.check",
        WatcherAction.Pause or WatcherAction.PauseForOneHour or WatcherAction.PauseUntilTomorrow => "video.pause",
        WatcherAction.Resume => "video.play",
        WatcherAction.Remove => "watch.remove",
        WatcherAction.OpenBooru => "navigation.booru",
        WatcherAction.Account => "navigation.settings",
        WatcherAction.OpenPost => "import.open",
        WatcherAction.OpenLatestLocal => "gallery.open",
        WatcherAction.OpenOriginal => "thread.show-in-media",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private static string DownloadsWatcherActionLabelKey(WatcherAction action) => action switch
    {
        WatcherAction.Check => "booru.ui.watcher.checkNow",
        WatcherAction.Pause => "booru.ui.watcher.pause",
        WatcherAction.PauseForOneHour => "downloads.watcher.pauseForOneHour",
        WatcherAction.PauseUntilTomorrow => "downloads.watcher.pauseUntilTomorrow",
        WatcherAction.Resume => "booru.ui.watcher.resume",
        WatcherAction.Remove => "booru.ui.watcher.remove",
        WatcherAction.OpenBooru => "downloads.watcher.openBooru",
        WatcherAction.Account => "downloads.watcher.account",
        WatcherAction.OpenPost => "downloads.watcher.fetchPost",
        WatcherAction.OpenLatestLocal => "downloads.watcher.openLatestLocal",
        WatcherAction.OpenOriginal => "booru.ui.result.showInMedia",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private string? DownloadsWatcherUnavailable(WatcherRow target, BooruWatcherListView view)
    {
        WatcherSource source = target.Owner;
        if (!CanUseDownloadsWatchers || !ReferenceEquals(_downloadsWatcherSources.GetValueOrDefault(source.Services), source)
            || !IsDownloadsWatcherSourceActive(source))
            return Texts.T("booru.ui.status.unavailable");
        return view.Status switch
        {
            BooruWatcherListStatus.Ready => null,
            BooruWatcherListStatus.Loading => Texts.T("booru.ui.watchers.loading"),
            BooruWatcherListStatus.Failed => Texts.T("booru.ui.watchers.loadFailed", BooruText.CodeText(view.Code)),
            _ => BooruText.WatcherBlock(BooruWatcherBlock.Removed, null)
        };
    }

    private bool DownloadsWatcherHasNoLatestLocal(WatcherSource source, BooruWatcherRowView row) =>
        _downloadsWatcherDetails is { Findings: { } findings } details
        && ReferenceEquals(details.Owner, source) && details.Key.WatcherId == row.WatcherId
        && ReferenceEquals(details.Filter, _downloadsWatcherContent?.Snapshot.Filter)
        && details.FindingsRevision == source.Model.FindingsRevision && findings.LatestLocal is null;

    private string? DownloadsWatcherActionProblem(WatcherSource source, BooruWatcherRowView row, WatcherAction action)
    {
        if (action is WatcherAction.OpenBooru or WatcherAction.OpenPost)
            return CanOpenBooru ? null : Texts.T("booru.ui.status.unavailable");
        if (action == WatcherAction.OpenLatestLocal)
        {
            if (DownloadsWatcherContentProblem() is { } problem) return problem;
            return DownloadsWatcherHasNoLatestLocal(source, row) ? Texts.T("downloads.watcher.noLatestLocal") : null;
        }
        if (action == WatcherAction.Remove)
        {
            BooruWatcherBlock removal = source.Model.RemoveBlock(row);
            return removal == BooruWatcherBlock.None ? null : BooruText.WatcherBlock(removal, null);
        }
        if (action is not (WatcherAction.Check or WatcherAction.Pause or WatcherAction.PauseForOneHour
            or WatcherAction.PauseUntilTomorrow or WatcherAction.Resume)) return null;
        if (DownloadsWatcherContentProblem() is { } content) return content;
        if (action == WatcherAction.Check)
        {
            if (GetWatcherAccountState(source.Services).CheckProblem is { } account) return Texts.T(account);
            if (DownloadsWatcherProjection.RetryAt(row.Watcher, source.Services.Clock.GetUtcNow()) is { } retry)
                return BooruText.WatcherBlock(BooruWatcherBlock.CoolingDown, retry);
        }
        BooruWatcherBlock block = action switch
        {
            WatcherAction.Check => source.Model.CheckBlock(row),
            WatcherAction.Resume => source.Model.ResumeBlock(row),
            _ => source.Model.PauseBlock(row)
        };
        return block == BooruWatcherBlock.None ? null : BooruText.WatcherBlock(block, row.Watcher.CooldownUntil);
    }

    private ContextMenuBuilder? ComposeDownloadsWatcherMenu(WatcherRow target)
    {
        BooruWatcherListView view = target.Owner.Model.View;
        if (!DownloadsWatcherTabShowing || FindDownloadsWatcher(target, view) is not { } row) return null;
        Func<bool> scope = CaptureDownloadsWatcherMenuScope(target, view, row);
        _downloadsWatcherMenuCurrent = scope;
        bool Current() => ReferenceEquals(_downloadsWatcherMenuCurrent, scope) && scope();
        void Run(WatcherAction action, DownloadsWatcherFinding? finding = null)
        {
            if (Current() && _downloadsWatcherMenu?.OpenMenu is not null)
                RunDownloadsWatcherAction(target, action, finding);
        }
        string? unavailable = DownloadsWatcherUnavailable(target, view);
        string? Problem(WatcherAction action) => unavailable ?? DownloadsWatcherActionProblem(target.Owner, row, action);
        string? checkProblem = Problem(WatcherAction.Check);
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(target.Source + " · " + row.Watcher.Query)
            .Command("watch.check", () => Run(WatcherAction.Check),
                checkProblem is null, checkProblem, label: Texts.T("booru.ui.watcher.checkNow"),
                availableWhen: () => checkProblem is null && Current());

        void Add(WatcherAction action, DownloadsWatcherFinding? finding = null)
        {
            string labelKey = DownloadsWatcherActionLabelKey(action);
            string? problem = Problem(action);
            builder.Item(labelKey, Texts.T(labelKey), () => Run(action, finding),
                problem is null, problem, availableWhen: () => Problem(action) is null && Current(),
                reasonWhen: () => Problem(action),
                icon: CommandCatalog.Get(DownloadsWatcherIconCommand(action)).Icon);
        }

        WatcherAction pauseAction = DownloadsWatcherPauseAction(row);
        Add(pauseAction);
        if (pauseAction == WatcherAction.Pause)
        {
            Add(WatcherAction.PauseForOneHour);
            Add(WatcherAction.PauseUntilTomorrow);
        }
        builder.Section();
        Add(WatcherAction.OpenBooru);
        Add(WatcherAction.OpenLatestLocal);
        if (GetWatcherAccount(target.Owner.Services) is not null) Add(WatcherAction.Account);
        if (SelectedDownloadsWatcherFinding(target) is { State: DownloadsWatcherFindingState.Local } original)
            Add(WatcherAction.OpenOriginal, original);
        builder.Section();
        string? removalProblem = Problem(WatcherAction.Remove);
        builder.Command("watch.remove", () => Run(WatcherAction.Remove), removalProblem is null, removalProblem,
            availableWhen: () => removalProblem is null && Current());
        return builder;
    }

    private Func<bool> CaptureDownloadsWatcherMenuScope(WatcherRow target, BooruWatcherListView view, BooruWatcherRowView row)
    {
        long revision = _downloadsWatcherNavigationRevision;
        BooruWatcherListStatus status = view.Status;
        BooruWatcherView watcher = row.Watcher;
        return () =>
        {
            if (revision != _downloadsWatcherNavigationRevision || !DownloadsWatcherTabShowing
                || !IsDownloadsWatcherSourceActive(target.Owner)) return false;
            BooruWatcherListView currentView = target.Owner.Model.View;
            if (currentView.Status != status || FindDownloadsWatcher(target, currentView) is not { } current) return false;
            return current.Watcher.Query == watcher.Query && current.Watcher.CreatedAt == watcher.CreatedAt
                && current.Watcher.Status == watcher.Status && current.Watcher.PauseUntilUtc == watcher.PauseUntilUtc
                && current.Watcher.CooldownUntil == watcher.CooldownUntil && current.Busy == row.Busy
                && current.ConfirmingRemoval == row.ConfirmingRemoval;
        };
    }

    private IEnumerable<WatcherAction> DownloadsWatcherDetailActions(WatcherSource source, BooruWatcherRowView row)
    {
        WatcherAction pause = DownloadsWatcherPauseAction(row);
        if (pause == WatcherAction.Pause)
        {
            if (DownloadsWatcherActionProblem(source, row, WatcherAction.PauseForOneHour) is null)
                yield return WatcherAction.PauseForOneHour;
            if (DownloadsWatcherActionProblem(source, row, WatcherAction.PauseUntilTomorrow) is null)
                yield return WatcherAction.PauseUntilTomorrow;
        }
        if (!ActionLabelRow.OnRow(DownloadsWatcherPause) && DownloadsWatcherActionProblem(source, row, pause) is null) yield return pause;
        if (!ActionLabelRow.OnRow(DownloadsWatcherOpenBooru) && DownloadsWatcherActionProblem(source, row, WatcherAction.OpenBooru) is null)
            yield return WatcherAction.OpenBooru;
        if (!ActionLabelRow.OnRow(DownloadsWatcherOpenLatestLocal) || DownloadsWatcherHasNoLatestLocal(source, row))
            yield return WatcherAction.OpenLatestLocal;
        if (!row.ConfirmingRemoval
            && DownloadsWatcherActionProblem(source, row, WatcherAction.Remove) is null)
            yield return WatcherAction.Remove;
    }

    private ContextMenuBuilder? ComposeDownloadsWatcherDetailsMenu(WatcherRow target)
    {
        BooruWatcherListView view = target.Owner.Model.View;
        if (!InspectorMoreActions.IsEffectivelyVisible || DownloadsWatcherUnavailable(target, view) is not null
            || FindDownloadsWatcher(target, view) is not { } row) return null;

        Func<bool> scope = CaptureDownloadsWatcherMenuScope(target, view, row);
        bool TargetCurrent() => scope() && InspectorMoreActions.IsEffectivelyVisible
            && SelectedDownloadsWatcher is { } selected && selected.Key == target.Key && ReferenceEquals(selected.Owner, target.Owner)
            && DownloadsWatcherUnavailable(target, target.Owner.Model.View) is null;
        Func<bool> guard = TargetCurrent;
        _downloadsWatcherDetailsMenuCurrent = guard;
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(target.Source + " · " + row.Watcher.Query);
        bool Current() => ReferenceEquals(_downloadsWatcherDetailsMenuCurrent, guard) && guard()
            && _downloadsWatcherDetailsMenu?.OpenMenu is not null;

        var actions = DownloadsWatcherDetailActions(target.Owner, row).ToArray();
        foreach (WatcherAction action in actions.Where(action => action != WatcherAction.Remove))
        {
            string key = DownloadsWatcherActionLabelKey(action);
            string? Problem() => DownloadsWatcherActionProblem(target.Owner, row, action);
            string? problem = Problem();
            builder.Item(key, Texts.T(key), () =>
            {
                if (Current()) RunDownloadsWatcherAction(target, action, fromDetails: true);
            }, problem is null, problem, availableWhen: () => Problem() is null,
                reasonWhen: Problem, icon: CommandCatalog.Get(DownloadsWatcherIconCommand(action)).Icon);
        }

        builder.Section();
        bool infoValuesAvailable = WatcherInfoAccessProblem(target) is null;
        bool CanUseInfoValue() => Current() && WatcherInfoAccessProblem(target) is null;
        if (!_watcherInfoCopyQuery.IsEffectivelyVisible && infoValuesAvailable)
            builder.Item("watcher.copy-query", Texts.T("downloads.watcher.details.copyQuery"),
                () => { if (CanUseInfoValue()) CopyWatcherText(row.Watcher.Query); }, icon: "copy");
        if (WatcherSearchLink(target) is { } link)
            builder.Item("watcher.copy-search-link", Texts.T("action.copyUrl"),
                () => { if (Current()) CopyWatcherText(link); }, icon: "link");
        if (_session.ConfirmedDownloadRoot?.Path is { } directory && infoValuesAvailable)
        {
            if (!_watcherInfoCopyDirectory.IsEffectivelyVisible)
                builder.Item("watcher.copy-directory", Texts.T("detail.copyDirectory"),
                    () => { if (CanUseInfoValue() && directory == _session.ConfirmedDownloadRoot?.Path) CopyWatcherText(directory); }, icon: "copy");
            if (!_watcherInfoOpenDirectory.IsEffectivelyVisible)
                builder.Command("location.open-folder", () =>
                {
                    bool PathCurrent() => TargetCurrent() && WatcherInfoAccessProblem(target) is null
                        && directory == _session.ConfirmedDownloadRoot?.Path;
                    if (Current() && PathCurrent()) OpenDirectory(directory, localError: null, allowed: PathCurrent);
                });
        }
        builder.Section();
        if (!_watcherSettings.IsEffectivelyVisible)
            builder.Item("watcher.settings", Texts.T("downloads.watcher.details.globalSettings"),
                () => { if (Current()) ShowSettingsAt(nameof(Config.BooruWatcherIntervalMinutes)); }, icon: "settings");
        if (!_watcherRules.IsEffectivelyVisible)
            builder.Item("watcher.rules", Texts.T("booru.content.title"),
                () => { if (Current()) RequestBooruContentChoice(); }, icon: "shield");
        if (actions.Contains(WatcherAction.Remove))
            builder.Section().Command("watch.remove", () =>
            {
                if (Current()) RunDownloadsWatcherAction(target, WatcherAction.Remove, fromDetails: true);
            });
        return builder;
    }

    private void RunDownloadsWatcherAction(WatcherRow? target, WatcherAction action, DownloadsWatcherFinding? finding = null,
        bool fromDetails = false)
    {
        if (target is null) return;
        WatcherSource source = target.Owner;
        BooruWatcherListView view = source.Model.View;
        if (DownloadsWatcherUnavailable(target, view) is not null || FindDownloadsWatcher(target, view) is not { } row
            || DownloadsWatcherActionProblem(source, row, action) is not null) return;
        string id = target.Key.WatcherId;
        switch (action)
        {
            case WatcherAction.Check:
                OpenActions.Start(() => source.Model.CheckNowAsync(id), "downloads.watcher.check");
                break;
            case WatcherAction.Pause:
                OpenActions.Start(() => source.Model.PauseAsync(id), "downloads.watcher.pause");
                break;
            case WatcherAction.PauseForOneHour:
                OpenActions.Start(() => source.Model.PauseForOneHourAsync(id), "downloads.watcher.pauseForOneHour");
                break;
            case WatcherAction.PauseUntilTomorrow:
                OpenActions.Start(() => source.Model.PauseUntilTomorrowAsync(id), "downloads.watcher.pauseUntilTomorrow");
                break;
            case WatcherAction.Resume:
                OpenActions.Start(() => source.Model.ResumeAsync(id), "downloads.watcher.resume");
                break;
            case WatcherAction.Remove:
                if (Array.Find(_downloadsWatcherRows, candidate => candidate.Key == target.Key
                    && ReferenceEquals(candidate.Owner, source)) is not { } currentRow) return;
                DownloadsWatcherList.SelectedItem = currentRow;
                _downloadsWatcherRemovalTarget = currentRow;
                _downloadsWatcherRemovalFromDetails = fromDetails;
                InspectorPreviewTabs.SelectedItem = InspectorInfoTab;
                source.Model.RequestRemoval(id);
                ShowDownloadsWatcherDetails();
                DownloadsWatcherRemoveCancel.Focus();
                DownloadsWatcherRemoveCancel.BringIntoView();
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_isClosing && DownloadsWatcherRemoval.IsEffectivelyVisible && !DownloadsWatcherRemoval.IsKeyboardFocusWithin)
                    {
                        DownloadsWatcherRemoveCancel.Focus();
                        DownloadsWatcherRemoveCancel.BringIntoView();
                    }
                }, DispatcherPriority.Loaded);
                break;
            case WatcherAction.OpenBooru:
                OpenActions.Start(() => OpenDownloadsWatcherInBooruAsync(target), "downloads.watcher.open");
                break;
            case WatcherAction.Account:
                if (GetWatcherAccount(source.Services) is { } account)
                    OpenBooruAccount(account.Scope, () => IsDownloadsWatcherCurrent(target));
                break;
            case WatcherAction.OpenPost:
                if (finding is not null && CurrentDownloadsWatcherFinding(target, finding))
                    OpenActions.Start(() => OpenDownloadsWatcherInBooruAsync(target, finding), "downloads.watcher.post");
                break;
            case WatcherAction.OpenLatestLocal:
                OpenActions.Start(() => OpenDownloadsWatcherLatestLocalAsync(target), "downloads.watcher.openLatestLocal");
                break;
            case WatcherAction.OpenOriginal:
                if (finding is { State: DownloadsWatcherFindingState.Local } original)
                    OpenActions.Start(() => OpenDownloadsWatcherOriginalAsync(target, original), "downloads.watcher.media");
                break;
        }
    }

    private bool RouteDownloadsWatcherKey(KeyEventArgs e)
    {
        if (!CanUseDownloadsWatchers || e.Source is not Visual source
            || !source.GetSelfAndVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, DownloadsWatcherList)
                || ReferenceEquals(ancestor, InspectorLayout))) return false;
        if (DownloadsMatches(e, "watch.check"))
        {
            WatcherRow? target = ItemActivation.ItemAt<WatcherRow>(e.Source, DownloadsWatcherList) ?? SelectedDownloadsWatcher;
            if (target is null) return false;
            RunDownloadsWatcherAction(target, WatcherAction.Check);
        }
        else if (DownloadsMatches(e, "watch.retry-media") && ActiveInspectorTab == InspectorDetailTab.Problems
            && InspectorMediaRetryButton.IsEffectivelyVisible && InspectorMediaRetryButton.IsEffectivelyEnabled)
            OpenActions.Start(() => RetryDownloadsWatcherProblemsAsync(), "media.retry");
        else if (SelectedDownloadsWatcher is not null && DownloadsMatches(e, "thread.details")) ToggleWorkspaceDetails();
        else return false;
        e.Handled = true;
        return true;
    }

    // The Booru card links to this exact watcher's local view, including when a Downloads status filter
    // previously hid the row. The profile-owned model has already loaded it on the Booru page.
    private bool ShowDownloadsWatcherFindings(IBooruSearchPort search, string watcherId)
    {
        if (!_session.ActiveBooruServices.Any(source => ReferenceEquals(source.Search, search)))
            return false;
        var key = DownloadsWatcherKey.From(search, watcherId);
        if (!NavigateWorkspace(WorkspacePage.Downloads)) return false;
        DownloadsTabs.SelectedItem = BooruWatchersTab;
        bool Match(WatcherRow row) => row.Key == key && ReferenceEquals(row.Owner.Services.Search, search);
        if (!_downloadsWatcherRows.Any(Match))
            DownloadsWatcherFilterPicker.SelectedIndex = (int)DownloadsWatcherFilter.All;
        if (_downloadsWatcherRows.FirstOrDefault(Match) is not { } target || !IsDownloadsWatcherCurrent(target)) return false;
        DownloadsWatcherList.SelectedItem = target;
        ShowDownloadsWatcherDetails();
        InspectorPreviewTabs.SelectedItem = InspectorMediaTab;
        FocusDownloadsWatcherArrival(target);
        return true;
    }

    private async Task OpenDownloadsWatcherSetupAsync()
    {
        DesktopSessionHost session = _session;
        int navigation = _mediaPageNavigationRevision;
        if (!CanUseDownloadsWatchers || !DownloadsWatcherBrowse.IsEffectivelyVisible
            || !await EnsureBooruContentChoiceAsync(this) || !CanUseDownloadsWatchers
            || !ReferenceEquals(session, _session) || navigation != _mediaPageNavigationRevision
            || !NavigateWorkspace(WorkspacePage.Booru) || _booruPage is not { } page) return;

        navigation = _mediaPageNavigationRevision;
        await page.SearchTabsReady;
        if (ReferenceEquals(session, _session) && navigation == _mediaPageNavigationRevision
            && _selectedPage == WorkspacePage.Booru && ReferenceEquals(page, _booruPage))
            page.View.ShowSearchForWatcherSetup();
    }

    private async Task OpenDownloadsWatcherInBooruAsync(WatcherRow target, DownloadsWatcherFinding? finding = null, bool openGallery = false)
    {
        WatcherSource source = target.Owner;
        DesktopSessionHost session = _session;
        BooruContentFilter? filter = _downloadsWatcherDetails?.Filter;
        long findingsRevision = source.Model.FindingsRevision;
        bool FindingCurrent() => finding is null || (ReferenceEquals(filter, session.BooruContent?.Snapshot.Filter)
            && findingsRevision == source.Model.FindingsRevision);
        long request = ++_downloadsWatcherNavigationRevision;
        bool LocalCurrent() => request == _downloadsWatcherNavigationRevision && ReferenceEquals(session, _session)
            && CanUseDownloadsWatchers && IsDownloadsWatcherCurrent(target) && FindingCurrent();
        if (!LocalCurrent() || !await EnsureBooruContentChoiceAsync(this) || !LocalCurrent()
            || (finding is not null && (!CurrentDownloadsWatcherFinding(target, finding)
                || !await source.Model.CanOpenFindingAsync(target.Key.WatcherId, finding.Post) || !LocalCurrent()))) return;
        if (!NavigateWorkspace(WorkspacePage.Booru) || _booruPage is not { } page) return;
        // Leaving Downloads normally tears down the visit and invalidates its pending reads.
        long entered = _downloadsWatcherNavigationRevision;
        int navigation = _mediaPageNavigationRevision;
        bool Current() => ReferenceEquals(session, _session) && entered == _downloadsWatcherNavigationRevision
            && navigation == _mediaPageNavigationRevision && _selectedPage == WorkspacePage.Booru && ReferenceEquals(_booruPage, page)
            && page.Model.Sources.Contains(source.Services) && IsDownloadsWatcherCurrent(target) && FindingCurrent();
        await page.SearchTabsReady;
        if (!Current()) return;
        await page.ActivateAsync();
        if (!Current()) return;
        if (finding is not null)
        {
            if (await source.Model.CanOpenFindingAsync(target.Key.WatcherId, finding.Post) && Current())
                await page.View.OpenExactInputAsync(source.Services.Search, BooruInputMode.Post, finding.Post.PostId,
                    openGallery ? Current : null);
            return;
        }
        if (!await page.View.ShowWatcherAsync(source.Services.Search, target.Key.WatcherId, Current) && Current())
            ShowNotification(Texts.T("downloads.watcher.tab"), Texts.T("downloads.watcher.navigationFailed"),
                NotificationType.Warning, operation: "downloads.watcher.open");
    }

    private async Task OpenDownloadsWatcherLatestLocalAsync(WatcherRow target)
    {
        if (_downloadsWatcherVisit is not { } visit) return;
        DesktopSessionHost session = _session;
        BooruContentFilter? filter = session.BooruContent?.Snapshot.Filter;
        long findingsRevision = target.Owner.Model.FindingsRevision;
        bool hideSensitive = session.BooruContent?.Snapshot.Settings.SensitivePreviewTreatment == BooruPreviewTreatment.Hide;
        long request = ++_downloadsWatcherNavigationRevision;
        bool ScopeCurrent() => ReferenceEquals(session, _session) && IsDownloadsWatcherCurrent(target)
            && ReferenceEquals(filter, session.BooruContent?.Snapshot.Filter)
            && findingsRevision == target.Owner.Model.FindingsRevision;
        bool RequestCurrent() => CanUseDownloadsWatchers && request == _downloadsWatcherNavigationRevision && ScopeCurrent();
        if (!RequestCurrent()) return;

        CancellationToken token = visit.Token;
        DownloadsWatcherFindings? findings;
        try
        {
            findings = await Task.Run(() => DownloadsWatcherProjection.Findings(session.ReadBooruCatalog(),
                target.Key, filter, token, Storage.LegacyTrashStore.ReadReservations(session.ProfileDirectory), hideSensitive: hideSensitive), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        if (!RequestCurrent()) return;
        if (findings?.LatestLocal is not { } original)
        {
            string key = findings is null ? "downloads.watcher.detailsUnavailable" : "downloads.watcher.noLatestLocal";
            ShowNotification(Texts.T("downloads.watcher.openLatestLocal"), Texts.T(key), NotificationType.Warning,
                operation: "downloads.watcher.openLatestLocal");
            return;
        }

        if (!await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, original.Post) || !RequestCurrent()
            || !NavigateWorkspace(WorkspacePage.Media) || _mediaPage is not { } page) return;

        long entered = _downloadsWatcherNavigationRevision;
        Func<bool> navigation = CaptureMediaPageMenuGuard();
        Func<bool> interaction = page.CaptureBooruHandoffInteraction();
        bool Current() => entered == _downloadsWatcherNavigationRevision && navigation() && interaction() && ScopeCurrent();
        Task activate = page.ActivateAsync();
        if (page.IsIndexBlockingActions
            || MediaPage.SavedBooruOriginalAvailability(page.Snapshot, original.Post) != MediaPage.BooruOriginalAvailability.Present)
            await activate;
        if (!Current() || !await page.ShowBooruPostAsync(original.Post, Current) || !Current()
            || !await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, original.Post) || !Current()) return;
        if (page.ShownEntries.FirstOrDefault(entry => MediaPage.IsSavedBooruEntry(entry, original.Post)) is { } entry)
            await OpenMediaLibraryGalleryAsync([entry], 0, Current, useThreadCount: false, continuesBooruHandoff: true);
    }

    private async Task OpenDownloadsWatcherOriginalAsync(WatcherRow target, DownloadsWatcherFinding original)
    {
        if (!HasDownloadsWatcherDetails(target) || _downloadsWatcherDetails is not { } details
            || !CurrentDownloadsWatcherFinding(target, original) || original.State != DownloadsWatcherFindingState.Local) return;
        DesktopSessionHost session = _session;
        long request = ++_downloadsWatcherNavigationRevision;
        if (!await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, original.Post)
            || request != _downloadsWatcherNavigationRevision || !ReferenceEquals(session, _session)
            || !CanUseDownloadsWatchers || !IsDownloadsWatcherCurrent(target) || !CurrentDownloadsWatcherFinding(target, original)) return;
        if (!NavigateWorkspace(WorkspacePage.Media) || _mediaPage is not { } page) return;
        long entered = _downloadsWatcherNavigationRevision;
        Func<bool> navigation = CaptureMediaPageMenuGuard();
        Func<bool> interaction = page.CaptureBooruHandoffInteraction();
        bool Current() => ReferenceEquals(session, _session) && entered == _downloadsWatcherNavigationRevision && navigation()
            && IsDownloadsWatcherCurrent(target) && ReferenceEquals(details.Filter, session.BooruContent?.Snapshot.Filter)
            && details.FindingsRevision == target.Owner.Model.FindingsRevision;
        Task activate = page.ActivateAsync();
        if (page.IsIndexBlockingActions
            || MediaPage.SavedBooruOriginalAvailability(page.Snapshot, original.Post) != MediaPage.BooruOriginalAvailability.Present)
            await activate;
        if (Current() && interaction() && await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, original.Post)
            && Current() && interaction()) await page.ShowBooruPostAsync(original.Post, Current);
    }
}
