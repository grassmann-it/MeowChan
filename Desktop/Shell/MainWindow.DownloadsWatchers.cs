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
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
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
    private sealed record WatcherRow(WatcherSource Owner, DownloadsWatcherKey Key, string Source, string Query, string Status, string? Next);
    private enum WatcherAction
    {
        Check, Pause, PauseForOneHour, PauseUntilTomorrow, Resume, Remove, OpenBooru, Account, OpenPost, OpenOriginal, OpenLatestLocal
    }
    private sealed record WatcherFilterChoice(DownloadsWatcherFilter Filter, string Label)
    {
        public override string ToString() => Label;
    }
    private readonly Dictionary<BooruWorkbenchServices, WatcherSource> _downloadsWatcherSources = new();
    private CoalescedUiUpdate? _downloadsWatcherUpdate;
    private ContextMenuHost? _downloadsWatcherMenu;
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
    private int _downloadsWatcherFindingsPage;
    private WatcherRow[] _downloadsWatcherRows = [];

    private bool IsDownloadsWatcherTab => ReferenceEquals(DownloadsTabs.SelectedItem, BooruWatchersTab);
    private bool DownloadsWatcherTabShowing => _workspaceInitialized && _selectedPage == WorkspacePage.Downloads
        && IsDownloadsWatcherTab && _config.ShowBooruTools && !_isClosing && !_galleryCoversWorkspace && !_largeReaderOpen;
    private bool CanUseDownloadsWatchers => DownloadsWatcherTabShowing && _restoreCompleted && !WorkspaceCommandBusy
        && _session.State == DesktopSessionState.Ready && _profileDialog is null && IsEnabled;
    private WatcherRow? SelectedDownloadsWatcher => DownloadsWatcherList.SelectedItem as WatcherRow;

    private void InitializeDownloadsWatchers()
    {
        _downloadsWatcherUpdate = new(() =>
        {
            RenderDownloadsWatchers();
            ReadDownloadsWatcherDetails();
        });
        _downloadsWatcherClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _downloadsWatcherClock.Tick += (_, _) =>
        {
            if (_downloadsWatcherHasRetry) RenderDownloadsWatchers();
        };
        var tabLabel = new FuncDataTemplate<string>((label, _) => new TextBlock
        {
            Text = label, TextTrimming = TextTrimming.CharacterEllipsis
        });
        foreach (TabItem tab in new[] { ThreadsTab, BoardsTab, BooruWatchersTab }) tab.HeaderTemplate = tabLabel;
        DownloadsWatcherList.ItemTemplate = new FuncDataTemplate<WatcherRow>((row, _) =>
        {
            StackPanel content = new() { Spacing = 2, Margin = new Thickness(4) };
            if (row is null) return content;
            content.Children.Add(WatcherRowText(row.Query, "card-title"));
            content.Children.Add(WatcherRowText(row.Source + " · " + row.Status, "workspace-meta"));
            if (row.Next is { } next) content.Children.Add(WatcherRowText(next, "workspace-meta"));
            return content;
        });
        AttachDownloadsWatcherMenu();
        DownloadsWatcherFilterPicker.SelectionChanged += (_, _) =>
        {
            if (DownloadsWatcherFilterPicker.SelectedItem is not WatcherFilterChoice choice) return;
            if (choice.Filter != _downloadsWatcherFilter) ++_downloadsWatcherNavigationRevision;
            _downloadsWatcherFilter = choice.Filter;
            RenderDownloadsWatchers();
        };
        DownloadsWatcherList.SelectionChanged += (_, _) =>
        {
            if (_restoringDownloadsWatcherSelection || !DownloadsWatcherTabShowing) return;
            _downloadsWatcherSelection = SelectedDownloadsWatcher?.Key;
            ++_downloadsWatcherNavigationRevision;
            _downloadsWatcherDetails = null;
            ResetDownloadsWatcherFindingsVisit();
            DownloadsWatcherInspector.Offset = default;
            _downloadsWatcherFindingsPage = 0;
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
            if (!DownloadsWatcherTabShowing || !ItemActivation.IsPrimaryKey(e)) return;
            Control? container = ItemActivation.ContainerAt(e.Source, DownloadsWatcherList);
            if (container is null)
            {
                if (!ReferenceEquals(e.Source, DownloadsWatcherList) || SelectedDownloadsWatcher is null) return;
            }
            else if (ItemActivation.IsOwnedByInteractivePart(e.Source, DownloadsWatcherList)) return;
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
        DownloadsWatcherRemove.Click += (_, _) => RunDownloadsWatcherAction(SelectedDownloadsWatcher, WatcherAction.Remove);
        DownloadsWatcherRemoveCancel.Click += (_, _) => CompleteDownloadsWatcherRemoval(confirm: false);
        DownloadsWatcherRemoveConfirm.Click += (_, _) => CompleteDownloadsWatcherRemoval(confirm: true);
        DownloadsWatcherAccount.Click += (_, _) => RunDownloadsWatcherAction(SelectedDownloadsWatcher, WatcherAction.Account);
        DownloadsWatcherOpenLatestLocal.Click += (_, _) => RunDownloadsWatcherAction(SelectedDownloadsWatcher, WatcherAction.OpenLatestLocal);
        DownloadsWatcherOpenMedia.Click += (_, _) => RunSelectedDownloadsWatcherFindingAction(WatcherAction.OpenOriginal);
        DownloadsWatcherOpenPost.Click += (_, _) => RunSelectedDownloadsWatcherFindingAction(WatcherAction.OpenPost);
        DownloadsWatcherFindingsList.ItemTemplate = new FuncDataTemplate<DownloadsWatcherFinding>((row, _) =>
            row is null ? new TextBlock() : new TextBlock
            {
                Text = DownloadsWatcherFindingText(row), TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4), [ToolTip.TipProperty] = DownloadsWatcherFindingText(row, fullTime: true)
            });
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
        DownloadsWatcherFindingsList.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!ItemActivation.IsPrimaryKey(e)
                || ItemActivation.ItemAt<DownloadsWatcherFinding>(e.Source, DownloadsWatcherFindingsList) is not { } finding) return;
            DownloadsWatcherFindingsList.SelectedItem = finding;
            e.Handled = true;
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
            () => origin is { DataContext: WatcherRow target } row ? ComposeDownloadsWatcherMenu(row, target) : null,
            fallbackFocus: FocusDownloadsWatcherList, resolveOrigin: () => (Control?)origin ?? list,
            acceptSource: source => (origin = ReferenceEquals(source, list) && list.SelectedIndex >= 0
                ? list.ContainerFromIndex(list.SelectedIndex) as ListBoxItem : RowAt(source)) is not null);
    }

    private void ArrangeDownloadsTabsHeader()
    {
        bool compact = _config.ShowBooruTools && Bounds.Width is > 0 and < 560;
        bool stack = compact && !IsDownloadsWatcherTab;
        // Reserve room for the labeled Details button when the watcher tools share this row.
        double tabSpace = Bounds.Width - (stack ? 48 : 156);
        ThreadsTab.MaxWidth = BoardsTab.MaxWidth = compact ? Math.Max(48, tabSpace * 0.29) : double.PositiveInfinity;
        BooruWatchersTab.MaxWidth = compact ? Math.Max(48, tabSpace * 0.42) : double.PositiveInfinity;
        Grid.SetColumnSpan(DownloadsTabs, stack ? 2 : 1);
        Grid.SetRow(WorkspaceListActions, stack ? 1 : 0);
        Grid.SetColumn(WorkspaceListActions, stack ? 0 : 1);
        Grid.SetColumnSpan(WorkspaceListActions, stack ? 2 : 1);
    }

    private static TextBlock WatcherRowText(string text, string style)
    {
        TextBlock block = new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { style } };
        ToolTip.SetTip(block, text);
        return block;
    }

    private void LocalizeDownloadsWatchers()
    {
        AutomationProperties.SetName(DownloadsWatcherList, Texts.T("downloads.watcher.tab"));
        WatcherFilterChoice[] filters = Enum.GetValues<DownloadsWatcherFilter>().Select(filter => new WatcherFilterChoice(filter,
            Texts.T("downloads.watcher.state." + filter))).ToArray();
        DownloadsWatcherFilterPicker.ItemsSource = filters;
        DownloadsWatcherFilterPicker.SelectedItem = filters.First(choice => choice.Filter == _downloadsWatcherFilter);
        // Recreate only the displayed labels, keeping the exact post selection.
        SetDownloadsWatcherFindingRows(DownloadsWatcherFindingsList.ItemsSource as DownloadsWatcherFinding[] ?? [], force: true);
        RenderDownloadsWatchers();
    }

    private void RefreshDownloadsWatcherVisit()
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
        if (!ReferenceEquals(_downloadsWatcherContent, _session.BooruContent))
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
        RenderDownloadsWatchers();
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
        _downloadsWatcherMenu?.Close();
        ++_downloadsWatcherNavigationRevision;
        visit.Cancel();
        visit.Dispose();
        if (_downloadsWatcherContent is { } content) content.Changed -= OnDownloadsWatcherChanged;
        _downloadsWatcherContent = null;
        _downloadsWatcherClock?.Stop();
        _downloadsWatcherDetails = null;
        ResetDownloadsWatcherFindingsVisit();
        _downloadsWatcherFindingsPage = 0;
        SetDownloadsWatcherFindingRows([]);
        DownloadsWatcherFindingsPanel.IsVisible = false;
    }

    private void OnDownloadsWatcherChanged() => _downloadsWatcherUpdate?.Request();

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

    private static string? DownloadsWatcherAccountProblem(string? grantProblem, BooruWatcherView watcher) =>
        grantProblem ?? BooruWatcherPresentation.AccountProblem(null, watcher.ErrorCode);

    private void RenderDownloadsWatchers()
    {
        int watcherCount = UpdateDownloadsWatcherCount();
        if (!DownloadsWatcherTabShowing) return;
        List<WatcherRow> rows = new();
        List<string> errors = new();
        bool canCreateWatcher = CanOpenBooru && _session.ActiveBooruServices.Any(source => source.SupportsWatchers);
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
                DateTimeOffset? retry = DownloadsWatcherProjection.RetryAt(watcher, now);
                _downloadsWatcherHasRetry |= retry.HasValue;
                bool blocked = contentBlocked || view.Status == BooruWatcherListStatus.Failed
                    || DownloadsWatcherAccountProblem(grantProblem, watcher) is not null;
                bool pausedBySession = !blocked && BooruWatcherPresentation.PausedBySession(watcher, sessionPaused);
                DownloadsWatcherFilter state = DownloadsWatcherProjection.State(watcher, retry, blocked, pausedBySession);
                if (_downloadsWatcherFilter != DownloadsWatcherFilter.All && state != _downloadsWatcherFilter) continue;
                rows.Add(new(source, DownloadsWatcherKey.From(search, row.WatcherId), name, watcher.Query,
                    Texts.T("downloads.watcher.state." + state),
                    DownloadsWatcherNextCheck(watcher, retry, blocked || sessionPaused, pausedBySession)));
            }
        }
        ReplaceDownloadsWatcherRows(rows);
        bool anyRows = watcherCount != 0;
        bool showContentChoice = !loading && contentProblem is not null
            && (anyRows || _downloadsWatcherContent?.Snapshot.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported);
        if (loading) errors.Add(Texts.T("booru.ui.watchers.loading"));
        else
        {
            if (showContentChoice) errors.Add(contentProblem!);
            if (rows.Count == 0 && (anyRows || (errors.Count == 0 && !showContentChoice)))
                errors.Add(Texts.T(anyRows ? "downloads.watcher.filteredEmpty"
                    : canCreateWatcher ? "downloads.watcher.empty" : "booru.ui.status.unavailable"));
        }
        DownloadsWatcherListState.Text = string.Join(Environment.NewLine, errors);
        DownloadsWatcherListState.IsVisible = errors.Count != 0;
        DownloadsWatcherReload.IsVisible = _downloadsWatcherSources.Values.Any(source => source.Model.View.Status == BooruWatcherListStatus.Failed);
        DownloadsWatcherReload.IsEnabled = CanUseDownloadsWatchers;
        DownloadsWatcherContentRules.IsVisible = showContentChoice && CanOpenBooru;
        DownloadsWatcherContentRules.IsEnabled = CanUseDownloadsWatchers;
        DownloadsWatcherBrowse.IsVisible = canCreateWatcher;
        DownloadsWatcherBrowse.IsEnabled = CanUseDownloadsWatchers;
        RenderDownloadsWatcherInspector();
    }

    private int UpdateDownloadsWatcherCount()
    {
        int count = _downloadsWatcherSources.Values.Sum(source => source.Model.Count);
        string title = Texts.T("downloads.watcher.tabCount", count);
        if (Equals(BooruWatchersTab.Header, title)) return count;
        BooruWatchersTab.Header = title;
        AutomationProperties.SetName(BooruWatchersTab, title);
        ToolTip.SetTip(BooruWatchersTab, title);
        return count;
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

    private void FocusDownloadsWatcherList()
    {
        if (SelectedDownloadsWatcher is not { } row) { DownloadsWatcherFilterPicker.Focus(); return; }
        DownloadsWatcherList.ScrollIntoView(row);
        (DownloadsWatcherList.ContainerFromItem(row) ?? DownloadsWatcherList).Focus();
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
        DownloadsWatcherCheck, DownloadsWatcherPause, DownloadsWatcherOpenBooru, DownloadsWatcherRemove,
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
            DownloadsWatcherInspector.IsVisible = false;
            InspectorEmptyState.IsVisible = true;
            ResetDownloadsWatcherFindingsVisit();
            SetDownloadsWatcherFindingRows([]);
            DownloadsWatcherFindingsPanel.IsVisible = false;
            return;
        }
        InspectorEmptyState.IsVisible = false;
        DownloadsWatcherInspector.IsVisible = true;
        RenderDownloadsWatcherDetails(selected, row);
    }

    private void RenderDownloadsWatcherDetails(WatcherRow selected, BooruWatcherRowView row)
    {
        WatcherSource source = selected.Owner;
        BooruWatcherView watcher = row.Watcher;
        DownloadsWatcherQuery.Text = watcher.Query;
        DownloadsWatcherTiming.Text = Texts.T("booru.ui.watcher.lastCheck", BooruText.Time(watcher.LastCheckedAt, "booru.ui.watcher.never"));
        string? contentProblem = DownloadsWatcherContentProblem();
        var accountState = GetWatcherAccountState(source.Services);
        string? account = DownloadsWatcherAccountProblem(accountState.GrantProblem, watcher);
        DateTimeOffset now = source.Services.Clock.GetUtcNow();
        DateTimeOffset? retry = DownloadsWatcherProjection.RetryAt(watcher, now);
        if (watcher.PauseUntilUtc is not null && retry is { } retryAt)
            DownloadsWatcherTiming.Text += Environment.NewLine + Texts.T("downloads.watcher.retryAt", BooruText.Time(retryAt));
        List<string> reasons = new();
        if (contentProblem is not null) reasons.Add(contentProblem);
        if (account is not null) reasons.Add(Texts.T(account));
        if (!watcher.BaselineEstablished) reasons.Add(Texts.T("booru.ui.watcher.createHint"));
        var report = watcher.FindingsRevision == source.Model.FindingsRevision
            && ReferenceEquals(watcher.FindingsFilter, _downloadsWatcherContent?.Snapshot.Filter)
            ? watcher.LastCheckReport : null;
        if (watcher.BudgetLimited) reasons.Add(Texts.T("booru.ui.watcher.budget"));
        if (watcher.Status == BooruWatcherStatus.Paused) reasons.Add(Texts.T("downloads.watcher.pausedHelp"));
        if (_session.Projection.IsPaused) reasons.Add(BooruText.CodeText(BooruCodes.SessionPaused));
        string? waitCode = watcher.ErrorCode ?? (retry.HasValue ? watcher.LastCheck?.Code : null);
        if (account is null && waitCode is not null && (watcher.Status == BooruWatcherStatus.Error || retry.HasValue))
            reasons.Add(waitCode is BooruCodes.SourceUnavailable or BooruCodes.WorkerUnavailable
                ? Texts.T("booru.failure.source_unavailable") : BooruText.CodeText(waitCode));
        DownloadsWatcherReason.Text = string.Join(Environment.NewLine, reasons);
        DownloadsWatcherReason.IsVisible = reasons.Count != 0;
        DownloadsWatcherMessage.Text = row.Message is { } notice ? BooruText.Notice(notice)
            : contentProblem is null ? DownloadsWatcherCheckResult(watcher, report, now) : string.Empty;
        DownloadsWatcherMessage.IsVisible = DownloadsWatcherMessage.Text.Length > 0;

        string? unavailable = DownloadsWatcherUnavailable(selected, source.Model.View);
        _downloadsWatcherPauseAction = DownloadsWatcherPauseAction(row);
        string pauseActionName = _downloadsWatcherPauseAction == WatcherAction.Resume
            ? "booru.ui.watcher.resumeFor" : "booru.ui.watcher.pauseFor";
        SetDownloadsWatcherButton(DownloadsWatcherPause, DownloadsWatcherActionLabelKey(_downloadsWatcherPauseAction),
            Texts.T(pauseActionName, watcher.Query),
            unavailable ?? DownloadsWatcherActionProblem(source, row, _downloadsWatcherPauseAction));
        SetDownloadsWatcherButton(DownloadsWatcherCheck, "booru.ui.watcher.checkNow",
            Texts.T(BooruText.WatcherCheckName(watcher), watcher.Query),
            unavailable ?? DownloadsWatcherActionProblem(source, row, WatcherAction.Check));
        SetDownloadsWatcherButton(DownloadsWatcherOpenBooru, DownloadsWatcherActionLabelKey(WatcherAction.OpenBooru), null,
            unavailable ?? DownloadsWatcherActionProblem(source, row, WatcherAction.OpenBooru));
        SetDownloadsWatcherButton(DownloadsWatcherRemove, DownloadsWatcherActionLabelKey(WatcherAction.Remove),
            Texts.T("booru.ui.watcher.removeFor", watcher.Query),
            unavailable ?? DownloadsWatcherActionProblem(source, row, WatcherAction.Remove));
        DownloadsWatcherRemoval.IsVisible = row.ConfirmingRemoval && unavailable is null;
        DownloadsWatcherRemovePrompt.Text = Texts.T("booru.ui.watcher.removeAsk", watcher.Query);
        DownloadsWatcherRemoveConfirm.IsEnabled = DownloadsWatcherRemove.IsEnabled;
        SetDownloadsWatcherButton(DownloadsWatcherOpenLatestLocal, DownloadsWatcherActionLabelKey(WatcherAction.OpenLatestLocal), null,
            unavailable ?? DownloadsWatcherActionProblem(source, row, WatcherAction.OpenLatestLocal));
        DownloadsWatcherAccount.IsVisible = accountState.Scope is not null;
        SetDownloadsWatcherButton(DownloadsWatcherAccount, DownloadsWatcherActionLabelKey(WatcherAction.Account), null, unavailable);
        RenderDownloadsWatcherFindings(selected, watcher);
    }

    private static string DownloadsWatcherCheckResult(BooruWatcherView watcher, BooruWatcherCheckReportView? report, DateTimeOffset now)
    {
        if (DownloadsWatcherProjection.CheckNotice(watcher, report, now) is { } key) return Texts.T(key);
        var check = watcher.LastCheck;
        return (check?.Kind ?? report?.Kind) switch
        {
            DanbooruWatcherCheckKind.Completed when check is not null =>
                Texts.T("booru.ui.watcher.msg.checked", DownloadsWatcherProjection.VisibleNewPosts(check), check.Queued),
            DanbooruWatcherCheckKind.BaselineEstablished => Texts.T("downloads.watcher.baselineSet"),
            { } kind => Texts.T("booru.ui.watcher.checkReport.kind" + kind),
            null => string.Empty
        };
    }

    private static void SetDownloadsWatcherButton(Button button, string labelKey, string? accessibleName, string? problem)
    {
        button.Content = Texts.T(labelKey);
        button.IsEnabled = problem is null;
        if (accessibleName is not null) AutomationProperties.SetName(button, accessibleName);
        string? tip = problem ?? accessibleName;
        AutomationProperties.SetHelpText(button, tip ?? string.Empty);
        ToolTip.SetShowOnDisabled(button, true);
        ToolTip.SetTip(button, tip);
    }

    private void CompleteDownloadsWatcherRemoval(bool confirm)
    {
        if (SelectedDownloadsWatcher is not { } target) return;
        BooruWatcherListModel model = target.Owner.Model;
        BooruWatcherListView view = model.View;
        if (DownloadsWatcherUnavailable(target, view) is not null
            || FindDownloadsWatcher(target, view) is not { ConfirmingRemoval: true } row) return;
        if (confirm)
        {
            if (model.RemoveBlock(row) == BooruWatcherBlock.None)
            {
                FocusDownloadsWatcherList();
                OpenActions.Start(() => model.ConfirmRemovalAsync(target.Key.WatcherId), "booru.ui.watcher.remove");
            }
        }
        else
        {
            model.CancelRemoval(target.Key.WatcherId);
            RenderDownloadsWatcherInspector();
            DownloadsWatcherRemove.Focus();
        }
    }

    private bool HasDownloadsWatcherDetails(WatcherRow target) =>
        _downloadsWatcherDetails is { } details && details.Key == target.Key && ReferenceEquals(details.Owner, target.Owner)
        && ReferenceEquals(details.Filter, _downloadsWatcherContent?.Snapshot.Filter)
        && details.FindingsRevision == target.Owner.Model.FindingsRevision;

    private void RenderDownloadsWatcherFindings(WatcherRow target, BooruWatcherView watcher)
    {
        bool current = IsDownloadsWatcherCurrent(target);
        bool loaded = current && HasDownloadsWatcherDetails(target);
        DownloadsWatcherFindings? findings = loaded ? _downloadsWatcherDetails?.Findings : null;
        string count = findings is { } known
            ? Texts.T("downloads.watcher.counts", known.Hits, known.Pending, known.Cancelled, known.Local)
            : Texts.T(loaded || !current ? "downloads.watcher.detailsUnavailable" : "downloads.watcher.detailsLoading");
        DownloadsWatcherCounts.Text = count;
        DownloadsWatcherFinding[] rows = RenderDownloadsWatcherVisit(target, findings, watcher);
        int total = rows.Length;
        int lastPage = Math.Max(0, (total - 1) / DownloadsWatcherFindingsPageSize);
        if (loaded) _downloadsWatcherFindingsPage = Math.Min(_downloadsWatcherFindingsPage, lastPage);
        int start = _downloadsWatcherFindingsPage * DownloadsWatcherFindingsPageSize;
        SetDownloadsWatcherFindingRows(rows.Skip(start).Take(DownloadsWatcherFindingsPageSize).ToArray());
        DownloadsWatcherFindingsPanel.IsVisible = total > 0 || DownloadsWatcherNoNewFindings.IsVisible;
        DownloadsWatcherFindingsList.IsVisible = DownloadsWatcherOpenPost.IsVisible = total > 0;
        DownloadsWatcherFindingsPage.IsVisible = DownloadsWatcherFindingsPrevious.IsVisible
            = DownloadsWatcherFindingsNext.IsVisible = lastPage > 0;
        DownloadsWatcherFindingsPage.Text = Texts.T("downloads.watcher.findingsPage",
            start + 1, Math.Min(start + DownloadsWatcherFindingsPageSize, total), total);
        DownloadsWatcherFindingsPrevious.IsEnabled = CanUseDownloadsWatchers && _downloadsWatcherFindingsPage > 0;
        DownloadsWatcherFindingsNext.IsEnabled = CanUseDownloadsWatchers && _downloadsWatcherFindingsPage < lastPage;
        UpdateDownloadsWatcherFindingActions();
        QueueDownloadsWatcherArrivalFocus(target);
    }

    private string DownloadsWatcherFindingText(DownloadsWatcherFinding finding, bool fullTime = false)
    {
        string status = Texts.T("downloads.watcher.finding." + finding.State);
        if (_downloadsWatcherFindingsVisit?.IsNew(finding) == true)
            status = Texts.T("downloads.watcher.visit.newRow", status);
        DateTimeOffset now = _downloadsWatcherFindingsVisit?.Owner.Services.Clock.GetUtcNow() ?? DateTimeOffset.UtcNow;
        string time = fullTime ? BooruText.Time(finding.FoundAtUtc) : BooruText.ShortFindingTime(finding.FoundAtUtc, now);
        return $"{status} · #{finding.Post.PostId} · {time}";
    }

    private void SetDownloadsWatcherFindingRows(DownloadsWatcherFinding[] rows, bool force = false)
    {
        if (!force && DownloadsWatcherFindingsList.ItemsSource is DownloadsWatcherFinding[] previous && previous.SequenceEqual(rows)) return;
        BooruPostKey? selected = (DownloadsWatcherFindingsList.SelectedItem as DownloadsWatcherFinding)?.Post;
        _rebindingDownloadsWatcherFindings = true;
        try
        {
            DownloadsWatcherFindingsList.ItemsSource = rows;
            DownloadsWatcherFindingsList.SelectedItem = rows.FirstOrDefault(row => row.Post == selected) ?? rows.FirstOrDefault();
        }
        finally { _rebindingDownloadsWatcherFindings = false; }
    }

    private void UpdateDownloadsWatcherFindingActions()
    {
        var finding = SelectedDownloadsWatcherFinding(SelectedDownloadsWatcher);
        DownloadsWatcherOpenPost.IsEnabled = CanUseDownloadsWatchers && CanOpenBooru && finding is not null;
        DownloadsWatcherOpenMedia.IsVisible = finding?.State == DownloadsWatcherFindingState.Local;
        DownloadsWatcherOpenMedia.IsEnabled = CanUseDownloadsWatchers && DownloadsWatcherOpenMedia.IsVisible;
    }

    private bool CurrentDownloadsWatcherFinding(WatcherRow target, DownloadsWatcherFinding finding) =>
        HasDownloadsWatcherDetails(target) && IsDownloadsWatcherCurrent(target)
        && finding.Post.SourceId == target.Key.SourceId && finding.Post.InstanceId == target.Key.InstanceId
        && _downloadsWatcherDetails?.Findings?.Rows.Contains(finding) == true;

    private DownloadsWatcherFinding? SelectedDownloadsWatcherFinding(WatcherRow? target) =>
        target is not null && DownloadsWatcherFindingsList.SelectedItem is DownloadsWatcherFinding finding
            && CurrentDownloadsWatcherFinding(target, finding) ? finding : null;

    private void RunSelectedDownloadsWatcherFindingAction(WatcherAction action)
    {
        WatcherRow? target = SelectedDownloadsWatcher;
        RunDownloadsWatcherAction(target, action, SelectedDownloadsWatcherFinding(target));
    }

    private void ChangeDownloadsWatcherFindingsPage(int step)
    {
        Button action = step < 0 ? DownloadsWatcherFindingsPrevious : DownloadsWatcherFindingsNext;
        if (!CanUseDownloadsWatchers || !action.IsEffectivelyEnabled) return;
        ++_downloadsWatcherNavigationRevision;
        _downloadsWatcherFindingsPage += step;
        RenderDownloadsWatcherInspector();
        if (!action.IsEnabled) (DownloadsWatcherFindingsList.ContainerFromIndex(0) ?? DownloadsWatcherFindingsList).Focus();
    }

    private static WatcherAction DownloadsWatcherPauseAction(BooruWatcherRowView row) =>
        row.Watcher.Status == BooruWatcherStatus.Paused ? WatcherAction.Resume : WatcherAction.Pause;

    private static string DownloadsWatcherActionLabelKey(WatcherAction action) => action switch
    {
        WatcherAction.Pause => "booru.ui.watcher.pause",
        WatcherAction.PauseForOneHour => "downloads.watcher.pauseForOneHour",
        WatcherAction.PauseUntilTomorrow => "downloads.watcher.pauseUntilTomorrow",
        WatcherAction.Resume => "booru.ui.watcher.resume",
        WatcherAction.Remove => "booru.ui.watcher.remove",
        WatcherAction.OpenBooru => "downloads.watcher.openBooru",
        WatcherAction.Account => "booru.accounts.title",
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

    private string? DownloadsWatcherActionProblem(WatcherSource source, BooruWatcherRowView row, WatcherAction action)
    {
        if (action is WatcherAction.OpenBooru or WatcherAction.OpenPost)
            return CanOpenBooru ? null : Texts.T("booru.ui.status.unavailable");
        if (action == WatcherAction.OpenLatestLocal) return DownloadsWatcherContentProblem();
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

    private ContextMenuBuilder? ComposeDownloadsWatcherMenu(ListBoxItem origin, WatcherRow target)
    {
        BooruWatcherListView view = target.Owner.Model.View;
        if (!DownloadsWatcherTabShowing || FindDownloadsWatcher(target, view) is not { } row) return null;
        // Keep the detail selection independent of the menu. Focusing the row lets the host restore it on Escape.
        origin.Focus();
        string? unavailable = DownloadsWatcherUnavailable(target, view);
        string? Problem(WatcherAction action) => unavailable ?? DownloadsWatcherActionProblem(target.Owner, row, action);
        string? checkProblem = Problem(WatcherAction.Check);
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(target.Source + " · " + row.Watcher.Query)
            .Command("watch.check", () => RunDownloadsWatcherAction(target, WatcherAction.Check),
                checkProblem is null, checkProblem, label: Texts.T("booru.ui.watcher.checkNow"));

        void Add(WatcherAction action, DownloadsWatcherFinding? finding = null)
        {
            string labelKey = DownloadsWatcherActionLabelKey(action);
            string? problem = Problem(action);
            builder.Item(labelKey, Texts.T(labelKey), () => RunDownloadsWatcherAction(target, action, finding), problem is null, problem);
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
        return builder;
    }

    private void RunDownloadsWatcherAction(WatcherRow? target, WatcherAction action, DownloadsWatcherFinding? finding = null)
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
                source.Model.RequestRemoval(id);
                RenderDownloadsWatcherInspector();
                DownloadsWatcherRemoveCancel.Focus();
                DownloadsWatcherRemoveCancel.BringIntoView();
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
                || ReferenceEquals(ancestor, DownloadsWatcherInspector))) return false;
        if (DownloadsMatches(e, "watch.check"))
        {
            WatcherRow? target = ItemActivation.ItemAt<WatcherRow>(e.Source, DownloadsWatcherList) ?? SelectedDownloadsWatcher;
            if (target is null) return false;
            RunDownloadsWatcherAction(target, WatcherAction.Check);
        }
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
            DownloadsWatcherFilterPicker.SelectedItem = DownloadsWatcherFilterPicker.Items.OfType<WatcherFilterChoice>()
                .First(choice => choice.Filter == DownloadsWatcherFilter.All);
        if (_downloadsWatcherRows.FirstOrDefault(Match) is not { } target || !IsDownloadsWatcherCurrent(target)) return false;
        _downloadsWatcherFindingsPage = 0;
        DownloadsWatcherList.SelectedItem = target;
        ShowDownloadsWatcherDetails();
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

    private async Task OpenDownloadsWatcherInBooruAsync(WatcherRow target, DownloadsWatcherFinding? finding = null)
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
                await page.View.OpenExactInputAsync(source.Services.Search, BooruInputMode.Post, finding.Post.PostId);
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
                target.Key, filter, token, Storage.LegacyTrashStore.ReadReservations(session.ProfileDirectory)), token);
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
        await page.ActivateAsync();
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
        await page.ActivateAsync();
        if (Current() && interaction() && await target.Owner.Model.CanOpenFindingAsync(target.Key.WatcherId, original.Post)
            && Current() && interaction()) await page.ShowBooruPostAsync(original.Post, Current);
    }
}
