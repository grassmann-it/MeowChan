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
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan;

public partial class MainWindow
{
    private sealed record WatcherSource(BooruWorkbenchServices Services, BooruWatcherListModel Model);
    private sealed record WatcherRow(DownloadsWatcherKey Key, string Source, string Query, string Status, string Next);
    private sealed record WatcherFilterChoice(DownloadsWatcherFilter Filter, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record WatcherOriginalChoice(BooruPostKey Post)
    {
        public override string ToString() => Texts.T("booru.media.tile.post", Post.PostId);
    }

    private readonly Dictionary<BooruWorkbenchServices, WatcherSource> _downloadsWatcherSources = new();
    private readonly Dictionary<BooruWorkbenchServices, BooruAccountStatus> _downloadsWatcherAccounts = new();
    private CoalescedUiUpdate? _downloadsWatcherUpdate;
    private DispatcherTimer? _downloadsWatcherClock;
    private CancellationTokenSource? _downloadsWatcherVisit;
    private BooruWorkspaceContent? _downloadsWatcherContent;
    private DownloadsWatcherFilter _downloadsWatcherFilter;
    private DownloadsWatcherKey? _downloadsWatcherSelection;
    private bool _restoringDownloadsWatcherSelection;
    private bool _downloadsWatcherDetailsOpen;
    private bool _downloadsWatcherHasRetry;
    private long _downloadsWatcherNavigationRevision;
    private long _downloadsWatcherDetailsRevision;
    private bool _readingDownloadsWatcherDetails;
    private (DownloadsWatcherKey Key, DownloadsWatcherFindings? Findings, BooruContentFilter? Filter)? _downloadsWatcherDetails;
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
            content.Children.Add(WatcherRowText(row.Next, "workspace-meta"));
            return content;
        });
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
            if (SelectedDownloadsWatcher is not null) ShowDownloadsWatcherDetails();
            ReadDownloadsWatcherDetails();
        };
        DownloadsWatcherList.Tapped += (_, e) =>
        {
            if (e.Source is Visual visual && visual.GetSelfAndVisualAncestors().OfType<ListBoxItem>().Any(item => item.IsSelected))
                ShowDownloadsWatcherDetails();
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
        DownloadsWatcherCheck.Click += (_, _) => RunDownloadsWatcherCommand(check: true);
        DownloadsWatcherPause.Click += (_, _) => RunDownloadsWatcherCommand(check: false);
        DownloadsWatcherReload.Click += (_, _) => RefreshDownloadsWatcherLists();
        DownloadsWatcherContentRules.Click += (_, _) => { if (CanUseDownloadsWatchers) RequestBooruContentChoice(); };
        DownloadsWatcherBrowse.Click += (_, _) => { if (CanUseDownloadsWatchers) ShowBooruWorkbench(); };
        DownloadsWatcherOpenBooru.Click += (_, _) => OpenActions.Start(OpenDownloadsWatcherInBooruAsync, "downloads.watcher.open");
        DownloadsWatcherAccount.Click += (_, _) => OpenDownloadsWatcherAccount();
        DownloadsWatcherOpenMedia.Click += (_, _) => OpenActions.Start(OpenDownloadsWatcherOriginalAsync, "downloads.watcher.media");
    }

    private void ArrangeDownloadsTabsHeader()
    {
        bool stack = _config.ShowBooruTools && Bounds.Width is > 0 and < 560;
        double width = stack ? Math.Max(48, (Bounds.Width - 48) / 3) : double.PositiveInfinity;
        foreach (TabItem tab in new[] { ThreadsTab, BoardsTab, BooruWatchersTab }) tab.MaxWidth = width;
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
        BooruWatchersTab.Header = Texts.T("downloads.watcher.tab");
        AutomationProperties.SetName(BooruWatchersTab, Texts.T("downloads.watcher.tab"));
        AutomationProperties.SetName(DownloadsWatcherList, Texts.T("downloads.watcher.tab"));
        AutomationProperties.SetName(DownloadsWatcherFilterPicker, Texts.T("downloads.watcher.filter"));
        AutomationProperties.SetName(DownloadsWatcherOriginal, Texts.T("downloads.watcher.original"));
        WatcherFilterChoice[] filters = Enum.GetValues<DownloadsWatcherFilter>().Select(filter => new WatcherFilterChoice(filter,
            Texts.T("downloads.watcher.state." + filter))).ToArray();
        DownloadsWatcherFilterPicker.ItemsSource = filters;
        DownloadsWatcherFilterPicker.SelectedItem = filters.First(choice => choice.Filter == _downloadsWatcherFilter);
        // Refresh the native selection-box text for an existing local original on language changes.
        object? original = DownloadsWatcherOriginal.SelectedItem;
        DownloadsWatcherOriginal.SelectedItem = null;
        DownloadsWatcherOriginal.SelectedItem = original;
        RenderDownloadsWatchers();
    }

    private void RefreshDownloadsWatcherVisit()
    {
        if (!_workspaceInitialized) return;
        if (!_config.ShowBooruTools && IsDownloadsWatcherTab) DownloadsTabs.SelectedItem = ThreadsTab;
        BooruWatchersTab.IsVisible = _config.ShowBooruTools;
        if (!DownloadsWatcherTabShowing)
        {
            EndDownloadsWatcherVisit();
            return;
        }

        bool entering = _downloadsWatcherVisit is null;
        CancellationTokenSource visit = _downloadsWatcherVisit ??= new();
        if (!ReferenceEquals(_downloadsWatcherContent, _session.BooruContent))
        {
            if (_downloadsWatcherContent is { } previous) previous.Changed -= OnDownloadsWatcherChanged;
            _downloadsWatcherContent = _session.BooruContent;
            if (_downloadsWatcherContent is { } content) content.Changed += OnDownloadsWatcherChanged;
            _downloadsWatcherDetails = null;
            ReadDownloadsWatcherDetails();
        }
        BooruWorkbenchServices[] active = _session.ActiveBooruServices.Where(source => source.SupportsWatchers).ToArray();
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
            if (GetDownloadsWatcherAccount(services) is { Descriptor.Access: BooruAccountAccess.Required } account)
                OpenActions.Start(() => ReadDownloadsWatcherAccountAsync(source, account, visit.Token), "downloads.watcher.account");
        }
        if (entering)
        {
            _downloadsWatcherClock?.Start();
            ReadDownloadsWatcherDetails();
        }
        RenderDownloadsWatchers();
    }

    private void RemoveDownloadsWatcherSource(BooruWorkbenchServices services)
    {
        if (_downloadsWatcherSources.Remove(services, out WatcherSource? source))
            source.Model.Changed -= OnDownloadsWatcherChanged;
        services.Queue.LocalStatesChanged -= OnDownloadsWatcherChanged;
        _downloadsWatcherAccounts.Remove(services);
    }

    private void EndDownloadsWatcherVisit()
    {
        if (_downloadsWatcherVisit is not { } visit) return;
        _downloadsWatcherVisit = null;
        ++_downloadsWatcherNavigationRevision;
        visit.Cancel();
        visit.Dispose();
        foreach (var services in _downloadsWatcherSources.Keys.ToArray()) RemoveDownloadsWatcherSource(services);
        if (_downloadsWatcherContent is { } content) content.Changed -= OnDownloadsWatcherChanged;
        _downloadsWatcherContent = null;
        _downloadsWatcherClock?.Stop();
        _downloadsWatcherDetails = null;
    }

    private void OnDownloadsWatcherChanged() => _downloadsWatcherUpdate?.Request();

    private void RefreshDownloadsWatcherLists()
    {
        if (!CanUseDownloadsWatchers) return;
        foreach (WatcherSource source in _downloadsWatcherSources.Values)
            OpenActions.Start(source.Model.RefreshAsync, "downloads.watcher.list");
    }

    internal Func<BooruWorkbenchServices, BooruAccountManagement?>? DownloadsWatcherAccountForTests { get; set; }

    private BooruAccountManagement? GetDownloadsWatcherAccount(BooruWorkbenchServices services) =>
        DownloadsWatcherAccountForTests is { } overrideAccount
            ? overrideAccount(services)
            : _session.Plugins?.GetBooruAccounts().FirstOrDefault(account => account.Scope.PluginId == services.PluginId
                && account.Scope.SourceId == services.Search.ProviderId && account.Scope.InstanceId == services.Search.InstanceId
                && account.Descriptor.Operations.HasFlag(BooruAccountOperations.Watcher));

    private async Task ReadDownloadsWatcherAccountAsync(WatcherSource source, BooruAccountManagement account, CancellationToken token)
    {
        BooruAccountStatus status;
        try { status = await account.StatusAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        if (!token.IsCancellationRequested && DownloadsWatcherTabShowing
            && ReferenceEquals(_downloadsWatcherSources.GetValueOrDefault(source.Services), source)
            && GetDownloadsWatcherAccount(source.Services)?.Scope == account.Scope)
        {
            _downloadsWatcherAccounts[source.Services] = status;
            RenderDownloadsWatchers();
        }
    }

    private bool DownloadsWatcherNeedsContentChoice => _downloadsWatcherContent?.HasChoice == false;

    private string? DownloadsWatcherContentProblem()
    {
        if (_downloadsWatcherContent is not { HasChoice: false } content) return null;
        return content.Snapshot.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported
            ? Texts.T("booru.content.readError", BooruContentProfileStore.FileName)
            : Texts.T("booru.content.prompt");
    }

    private bool DownloadsWatcherAccountPending(WatcherSource source) =>
        GetDownloadsWatcherAccount(source.Services) is { Descriptor.Access: BooruAccountAccess.Required }
        && !_downloadsWatcherAccounts.ContainsKey(source.Services);

    private string? DownloadsWatcherGrantProblem(WatcherSource source) =>
        _downloadsWatcherAccounts.TryGetValue(source.Services, out var account)
            ? DownloadsWatcherProjection.AccountProblem(account, errorCode: null) : null;

    private string? DownloadsWatcherAccountProblem(WatcherSource source, BooruWatcherView watcher) =>
        DownloadsWatcherGrantProblem(source) ?? DownloadsWatcherProjection.AccountProblem(null, watcher.ErrorCode);

    private void RenderDownloadsWatchers()
    {
        if (!DownloadsWatcherTabShowing) return;
        List<WatcherRow> rows = new();
        List<string> errors = new();
        bool loading = !_restoreCompleted;
        bool anyRows = false;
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
            anyRows |= !view.Rows.IsEmpty;
            DateTimeOffset now = source.Services.Clock.GetUtcNow();
            foreach (BooruWatcherRowView row in view.Rows)
            {
                BooruWatcherView watcher = row.Watcher;
                DateTimeOffset? retry = DownloadsWatcherProjection.RetryAt(watcher, now);
                _downloadsWatcherHasRetry |= retry.HasValue;
                bool blocked = contentBlocked || view.Status == BooruWatcherListStatus.Failed || DownloadsWatcherAccountProblem(source, watcher) is not null;
                DownloadsWatcherFilter state = DownloadsWatcherProjection.State(watcher, retry, blocked, sessionPaused);
                if (_downloadsWatcherFilter != DownloadsWatcherFilter.All && state != _downloadsWatcherFilter) continue;
                rows.Add(new(DownloadsWatcherKey.From(search, row.WatcherId), name, watcher.Query,
                    Texts.T("downloads.watcher.state." + state), DownloadsWatcherNextCheck(watcher, retry, blocked || sessionPaused)));
            }
        }
        ReplaceDownloadsWatcherRows(rows);
        bool showContentChoice = !loading && contentProblem is not null
            && (anyRows || _downloadsWatcherContent?.Snapshot.State is BooruContentProfileState.Unreadable or BooruContentProfileState.Unsupported);
        if (loading) errors.Add(Texts.T("booru.ui.watchers.loading"));
        else
        {
            if (showContentChoice) errors.Add(contentProblem!);
            if (rows.Count == 0 && (anyRows || (errors.Count == 0 && !showContentChoice)))
                errors.Add(Texts.T(anyRows ? "downloads.watcher.filteredEmpty"
                    : CanOpenBooru ? "downloads.watcher.empty" : "booru.ui.status.unavailable"));
        }
        DownloadsWatcherListState.Text = string.Join(Environment.NewLine, errors);
        DownloadsWatcherListState.IsVisible = errors.Count != 0;
        DownloadsWatcherReload.IsVisible = _downloadsWatcherSources.Values.Any(source => source.Model.View.Status == BooruWatcherListStatus.Failed);
        DownloadsWatcherReload.IsEnabled = CanUseDownloadsWatchers;
        DownloadsWatcherContentRules.IsVisible = showContentChoice && CanOpenBooru;
        DownloadsWatcherContentRules.IsEnabled = CanUseDownloadsWatchers;
        DownloadsWatcherBrowse.IsVisible = !loading && !anyRows && !showContentChoice && CanOpenBooru;
        DownloadsWatcherBrowse.IsEnabled = CanUseDownloadsWatchers;
        RenderDownloadsWatcherInspector();
    }

    private static string DownloadsWatcherNextCheck(BooruWatcherView watcher, DateTimeOffset? retry, bool blocked)
    {
        string next = BooruText.Time(!blocked && watcher.Status is (BooruWatcherStatus.Active or BooruWatcherStatus.Cooldown)
            ? watcher.NextCheckAt : null, "booru.ui.watcher.notScheduled");
        return retry is { } at ? Texts.T("downloads.watcher.retryAt", BooruText.Time(at)) : Texts.T("booru.ui.watcher.nextCheck", next);
    }

    private void ReplaceDownloadsWatcherRows(List<WatcherRow> rows)
    {
        if (_downloadsWatcherRows.SequenceEqual(rows)) return;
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
        if (SelectedDownloadsWatcher is { } selected && _downloadsWatcherDetails?.Key != selected.Key)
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
        _downloadsWatcherDetailsOpen = true;
        UpdateWorkspaceLayout();
        RenderDownloadsWatcherInspector();
    }

    private bool FocusFirstDownloadsWatcherAction() => new[]
    {
        DownloadsWatcherCheck, DownloadsWatcherPause, DownloadsWatcherOpenBooru, DownloadsWatcherAccount, DownloadsWatcherOpenMedia
    }.FirstOrDefault(button => button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)?.Focus() == true;

    private WatcherSource? ResolveDownloadsWatcherSource(DownloadsWatcherKey key) => _downloadsWatcherSources.Values
        .FirstOrDefault(source => source.Services.Search.ProviderId == key.SourceId && source.Services.Search.InstanceId == key.InstanceId);

    private bool IsDownloadsWatcherCurrent(WatcherSource source, DownloadsWatcherKey key) =>
        !_isClosing && _profileDialog is null && _config.ShowBooruTools && _session.State == DesktopSessionState.Ready
        && _session.ActiveBooruServices.Contains(source.Services)
        && source.Model.View is { Status: BooruWatcherListStatus.Ready } view
        && view.Rows.Any(row => DownloadsWatcherKey.From(source.Services.Search, row.WatcherId) == key);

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
            while (DownloadsWatcherTabShowing && SelectedDownloadsWatcher is { } selected)
            {
                long revision = _downloadsWatcherDetailsRevision;
                CancellationToken token = _downloadsWatcherVisit?.Token ?? new CancellationToken(canceled: true);
                BooruContentFilter? filter = _downloadsWatcherContent?.Snapshot.Filter;
                DownloadsWatcherFindings? findings = await Task.Run(() =>
                    DownloadsWatcherProjection.Findings(_session.ReadBooruCatalog(), selected.Key, filter));
                if (revision != _downloadsWatcherDetailsRevision || !ReferenceEquals(filter, _downloadsWatcherContent?.Snapshot.Filter)) continue;
                if (!token.IsCancellationRequested && DownloadsWatcherTabShowing && SelectedDownloadsWatcher?.Key == selected.Key)
                {
                    _downloadsWatcherDetails = (selected.Key, findings, filter);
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
        if (SelectedDownloadsWatcher is not { } selected || ResolveDownloadsWatcherSource(selected.Key) is not { } source
            || source.Model.View.Rows.FirstOrDefault(row => row.WatcherId == selected.Key.WatcherId) is not { } row)
        {
            DownloadsWatcherInspector.IsVisible = false;
            InspectorEmptyState.IsVisible = true;
            return;
        }
        InspectorEmptyState.IsVisible = false;
        DownloadsWatcherInspector.IsVisible = true;
        RenderDownloadsWatcherDetails(selected, source, row);
    }

    private void RenderDownloadsWatcherDetails(WatcherRow selected, WatcherSource source, BooruWatcherRowView row)
    {
        BooruWatcherView watcher = row.Watcher;
        DownloadsWatcherQuery.Text = watcher.Query;
        DownloadsWatcherTiming.Text = selected.Source + " · " + selected.Status + Environment.NewLine
            + Texts.T("booru.ui.watcher.lastCheck", BooruText.Time(watcher.LastCheckedAt, "booru.ui.watcher.never")) + Environment.NewLine + selected.Next;
        string? contentProblem = DownloadsWatcherContentProblem();
        string? account = DownloadsWatcherAccountProblem(source, watcher);
        DateTimeOffset? retry = DownloadsWatcherProjection.RetryAt(watcher, source.Services.Clock.GetUtcNow());
        List<string> reasons = new();
        if (contentProblem is not null) reasons.Add(contentProblem);
        if (account is not null) reasons.Add(Texts.T(account));
        if (!watcher.BaselineEstablished) reasons.Add(Texts.T("booru.ui.watcher.createHint"));
        else if (watcher.LastCheck?.Kind == DanbooruWatcherCheckKind.BaselineEstablished)
            reasons.Add(Texts.T("downloads.watcher.baselineSet"));
        if (watcher.BudgetLimited) reasons.Add(Texts.T("booru.ui.watcher.budget"));
        if (watcher.Status == BooruWatcherStatus.Paused) reasons.Add(Texts.T("downloads.watcher.pausedHelp"));
        else if (_session.Projection.IsPaused) reasons.Add(BooruText.CodeText(BooruCodes.SessionPaused));
        string? waitCode = watcher.ErrorCode ?? (retry.HasValue ? watcher.LastCheck?.Code : null);
        if (account is null && waitCode is not null && (watcher.Status == BooruWatcherStatus.Error || retry.HasValue))
            reasons.Add(waitCode is BooruCodes.SourceUnavailable or BooruCodes.WorkerUnavailable
                ? Texts.T("booru.failure.source_unavailable") : BooruText.CodeText(waitCode));
        else if (retry is { } until) reasons.Add(Texts.T("booru.ui.watcher.cooldown", BooruText.Time(until)));
        DownloadsWatcherReason.Text = string.Join(Environment.NewLine, reasons);
        DownloadsWatcherReason.IsVisible = reasons.Count != 0;
        DownloadsWatcherMessage.Text = row.Message is { } notice ? BooruText.Notice(notice) : string.Empty;
        DownloadsWatcherMessage.IsVisible = row.Message is not null;

        bool enabled = CanUseDownloadsWatchers && source.Model.View.Status == BooruWatcherListStatus.Ready;
        bool contentBlocked = contentProblem is not null;
        bool paused = watcher.Status == BooruWatcherStatus.Paused;
        SetDownloadsWatcherButton(DownloadsWatcherPause, paused ? "booru.ui.watcher.resume" : "booru.ui.watcher.pause",
            paused ? "booru.ui.watcher.resumeFor" : "booru.ui.watcher.pauseFor", watcher.Query,
            enabled && !contentBlocked, paused ? source.Model.ResumeBlock(row) : source.Model.PauseBlock(row), retry, contentProblem);
        string? grantProblem = DownloadsWatcherGrantProblem(source);
        bool accountPending = DownloadsWatcherAccountPending(source);
        string? checkProblem = contentProblem ?? (grantProblem is not null ? Texts.T(grantProblem)
            : accountPending ? Texts.T("booru.ui.watchers.loading") : null);
        BooruWatcherBlock checkBlock = retry.HasValue ? BooruWatcherBlock.CoolingDown : source.Model.CheckBlock(row);
        SetDownloadsWatcherButton(DownloadsWatcherCheck, "downloads.watcher.check", "booru.ui.watcher.checkNowFor", watcher.Query,
            enabled && checkProblem is null, checkBlock, retry, checkProblem);
        DownloadsWatcherOpenBooru.IsEnabled = enabled && CanOpenBooru;
        DownloadsWatcherAccount.IsVisible = GetDownloadsWatcherAccount(source.Services) is not null;
        DownloadsWatcherAccount.IsEnabled = enabled;
        RenderDownloadsWatcherFindings(selected.Key, watcher.LastCheck);
    }

    private static void SetDownloadsWatcherButton(Button button, string label, string name, string query,
        bool enabled, BooruWatcherBlock block, DateTimeOffset? retry, string? problemText = null)
    {
        button.Content = Texts.T(label);
        button.IsEnabled = enabled && block == BooruWatcherBlock.None;
        string accessible = Texts.T(name, query);
        string tip = problemText ?? (block == BooruWatcherBlock.None ? accessible : BooruText.WatcherBlock(block, retry));
        AutomationProperties.SetName(button, accessible);
        AutomationProperties.SetHelpText(button, tip);
        ToolTip.SetShowOnDisabled(button, true);
        ToolTip.SetTip(button, tip);
    }

    private void RenderDownloadsWatcherFindings(DownloadsWatcherKey key, DanbooruWatcherCheckSummary? lastCheck)
    {
        bool loaded = _downloadsWatcherDetails is { } loadedDetails && loadedDetails.Key == key
            && ReferenceEquals(loadedDetails.Filter, _downloadsWatcherContent?.Snapshot.Filter);
        DownloadsWatcherFindings? findings = loaded ? _downloadsWatcherDetails?.Findings : null;
        string count = findings is { } known
            ? Texts.T("downloads.watcher.counts", known.Hits, known.Pending, known.Cancelled, known.Originals.Length)
            : Texts.T(loaded ? "downloads.watcher.detailsUnavailable" : "downloads.watcher.detailsLoading");
        if (lastCheck is { Manual: false } check && DownloadsWatcherProjection.VisibleNewPosts(check) is > 0 and int visibleNew)
            count += Environment.NewLine + Texts.T("booru.ui.watcher.msg.checked", visibleNew, check.Queued);
        DownloadsWatcherCounts.Text = count;
        if (DownloadsWatcherOriginal.ItemsSource is not WatcherOriginalChoice[] previous
            || !previous.Select(choice => choice.Post).SequenceEqual(findings?.Originals ?? []))
        {
            var original = (DownloadsWatcherOriginal.SelectedItem as WatcherOriginalChoice)?.Post;
            WatcherOriginalChoice[] choices = findings?.Originals.Select(post => new WatcherOriginalChoice(post)).ToArray() ?? [];
            DownloadsWatcherOriginal.ItemsSource = choices;
            DownloadsWatcherOriginal.SelectedItem = choices.FirstOrDefault(choice => choice.Post == original) ?? choices.FirstOrDefault();
        }
        DownloadsWatcherOriginal.IsVisible = DownloadsWatcherOpenMedia.IsVisible = findings?.Originals.Length > 0;
        DownloadsWatcherOpenMedia.IsEnabled = CanUseDownloadsWatchers;
    }

    private void RunDownloadsWatcherCommand(bool check)
    {
        if (!CanUseDownloadsWatchers || DownloadsWatcherNeedsContentChoice || SelectedDownloadsWatcher is not { } selected
            || ResolveDownloadsWatcherSource(selected.Key) is not { } source || !IsDownloadsWatcherCurrent(source, selected.Key)) return;
        string id = selected.Key.WatcherId;
        BooruWatcherRowView? row = source.Model.View.Rows.FirstOrDefault(item => item.WatcherId == id);
        if (row is null) return;
        if (check)
        {
            if (!DownloadsWatcherAccountPending(source) && DownloadsWatcherGrantProblem(source) is null
                && DownloadsWatcherProjection.RetryAt(row.Watcher, source.Services.Clock.GetUtcNow()) is null)
                OpenActions.Start(() => source.Model.CheckNowAsync(id), "downloads.watcher.check");
        }
        else if (row.Watcher.Status == BooruWatcherStatus.Paused)
            OpenActions.Start(() => source.Model.ResumeAsync(id), "downloads.watcher.resume");
        else OpenActions.Start(() => source.Model.PauseAsync(id), "downloads.watcher.pause");
    }

    private bool RouteDownloadsWatcherKey(KeyEventArgs e)
    {
        if (!CanUseDownloadsWatchers || e.Source is not Visual source || SelectedDownloadsWatcher is null
            || !source.GetSelfAndVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, DownloadsWatcherList)
                || ReferenceEquals(ancestor, DownloadsWatcherInspector))) return false;
        if (DownloadsMatches(e, "watch.check")) RunDownloadsWatcherCommand(check: true);
        else if (DownloadsMatches(e, "thread.details")) ToggleWorkspaceDetails();
        else return false;
        e.Handled = true;
        return true;
    }

    private async Task OpenDownloadsWatcherInBooruAsync()
    {
        if (!CanUseDownloadsWatchers || SelectedDownloadsWatcher is not { } selected
            || ResolveDownloadsWatcherSource(selected.Key) is not { } source) return;
        DesktopSessionHost session = _session;
        long request = ++_downloadsWatcherNavigationRevision;
        bool LocalCurrent() => request == _downloadsWatcherNavigationRevision && ReferenceEquals(session, _session)
            && CanUseDownloadsWatchers && SelectedDownloadsWatcher?.Key == selected.Key && IsDownloadsWatcherCurrent(source, selected.Key);
        if (!LocalCurrent() || !await EnsureBooruContentChoiceAsync(this) || !LocalCurrent()
            || !NavigateWorkspace(WorkspacePage.Booru) || _booruPage is not { } page) return;
        // Leaving Downloads normally tears down the visit and invalidates its pending reads.
        long entered = _downloadsWatcherNavigationRevision;
        int navigation = _mediaPageNavigationRevision;
        bool Current() => ReferenceEquals(session, _session) && entered == _downloadsWatcherNavigationRevision
            && navigation == _mediaPageNavigationRevision && _selectedPage == WorkspacePage.Booru && ReferenceEquals(_booruPage, page)
            && page.Model.Sources.Contains(source.Services) && IsDownloadsWatcherCurrent(source, selected.Key);
        await page.SearchTabsReady;
        if (!Current()) return;
        await page.ActivateAsync();
        if (Current() && !await page.View.ShowWatcherAsync(source.Services.Search, selected.Key.WatcherId, Current) && Current())
            ShowNotification(Texts.T("downloads.watcher.tab"), Texts.T("downloads.watcher.navigationFailed"),
                NotificationType.Warning, operation: "downloads.watcher.open");
    }

    private void OpenDownloadsWatcherAccount()
    {
        if (CanUseDownloadsWatchers && SelectedDownloadsWatcher is { } selected
            && ResolveDownloadsWatcherSource(selected.Key) is { } source && IsDownloadsWatcherCurrent(source, selected.Key)
            && GetDownloadsWatcherAccount(source.Services) is { } account)
            OpenBooruAccount(account.Scope, () => IsDownloadsWatcherCurrent(source, selected.Key));
    }

    private async Task OpenDownloadsWatcherOriginalAsync()
    {
        if (!CanUseDownloadsWatchers || SelectedDownloadsWatcher is not { } selected
            || ResolveDownloadsWatcherSource(selected.Key) is not { } source || !IsDownloadsWatcherCurrent(source, selected.Key)
            || _downloadsWatcherDetails is not { } details || details.Key != selected.Key
            || !ReferenceEquals(details.Filter, _downloadsWatcherContent?.Snapshot.Filter)
            || DownloadsWatcherOriginal.SelectedItem is not WatcherOriginalChoice original
            || details.Findings?.Originals.Contains(original.Post) != true) return;
        if (!NavigateWorkspace(WorkspacePage.Media) || _mediaPage is not { } page) return;
        long entered = _downloadsWatcherNavigationRevision;
        Func<bool> navigation = CaptureMediaPageMenuGuard();
        Func<bool> interaction = page.CaptureBooruHandoffInteraction();
        bool Current() => entered == _downloadsWatcherNavigationRevision && navigation()
            && IsDownloadsWatcherCurrent(source, selected.Key) && ReferenceEquals(details.Filter, _session.BooruContent?.Snapshot.Filter);
        await page.ActivateAsync();
        if (Current() && interaction()) await page.ShowBooruPostAsync(original.Post, Current);
    }
}
