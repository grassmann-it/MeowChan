using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Diagnostics;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    internal static readonly string NewSearchTabName = "BooruNewSearchTab";
    internal static readonly string DownloadAllName = "BooruDownloadAll";
    internal const string DownloadPageName = "BooruDownloadPage";
    internal static readonly string BulkStatusName = "BooruBulkStatus";

    internal const string ReopenSearchTabCommand = "booru.tabs.reopen";
    internal const string NewSearchTabCommand = "booru.tabs.new";
    internal const string CloseSearchTabCommand = "booru.tabs.close";
    internal const string PreviousSearchTabCommand = "booru.tabs.previous";
    internal const string NextSearchTabCommand = "booru.tabs.next";
    internal static readonly string SubmitCommand = "booru.search.submit";
    internal static readonly string AlternateSubmitCommand = "booru.search.alternate";
    internal static readonly string OpenWatchersName = "BooruOpenWatchers";
    internal static readonly string WatchersTabName = "BooruWatchersTab";
    internal static readonly string CloseWatchersName = "BooruCloseWatchers";
    internal static readonly string CloseSearchTabName = "BooruCloseSearchTab";
    internal static readonly string TabDraftMarkerName = "BooruTabPendingDraft";
    internal static readonly string TabLimitNoticeName = "BooruTabLimitNotice";
    internal const string PortabilityNoticeName = "BooruQueryPortabilityNotice";

    private sealed record TabHeader(TextBlock Title, Button Close, ContentControl Draft);
    private sealed record TabResults(BooruTabPosition Position, long ResultId, HashSet<string> Selected);
    private sealed record TabScroll(BooruResultRevision Revision, BooruTabPosition Position);
    private sealed class SearchTabControl(TabItem item, TabHeader header, Func<ContextMenuBuilder> compose, Action fallbackFocus) : IDisposable
    {
        private readonly ContextMenuHost _menu = new(item, compose, fallbackFocus);
        internal TabItem Item { get; } = item;
        internal TabHeader Header { get; } = header;
        internal void CloseMenu() => _menu.Close();
        public void Dispose() => _menu.Dispose();
    }

    private readonly Button _openWatchers = new() { Name = OpenWatchersName };
    private readonly TextBlock _tabLimitText = new() { Name = TabLimitNoticeName, TextWrapping = TextWrapping.Wrap };
    private readonly Border _tabLimitHost = new() { Classes = { "workspace-status", "workspace-status-warning" }, IsVisible = false };
    private TabHeader? _watcherHeader;
    private int? _refusedTabLimit;

    internal const string AlternateSubmitName = "BooruSubmitNewTab";
    private readonly Button _alternateSubmit = new() { Name = AlternateSubmitName };
    private readonly Button _downloadAll = new() { Name = DownloadAllName };
    private readonly Button _downloadPage = new() { Name = DownloadPageName, Classes = { "booru-search-action" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _bulkHost = new() { Name = BulkStatusName, Classes = { "workspace-status" }, IsVisible = false };
    private long? _renderedBulkOperationId;
    private readonly TextBlock _bulkText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _portabilityNotice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _portabilityHost = new() { Classes = { "workspace-status", "workspace-status-warning" }, IsVisible = false };
    private readonly StackPanel _searchNotices = new() { Spacing = WorkspaceTokens.Space(8), IsVisible = false };
    private readonly Dictionary<int, (IBooruSearchPort Source, BooruQueryPortability Query)> _portableQueries = new();
    private readonly Button _newTabButton = new() { Name = NewSearchTabName, VerticalAlignment = VerticalAlignment.Center };
    private readonly TabItem _addTab = new() { Focusable = false, IsTabStop = false, Classes = { "booru-add-tab" } };
    private readonly Control _watchersContent;
    private readonly Dictionary<int, SearchTabControl> _searchItems = new();
    private readonly MiddleClickTracker _tabMiddleClick = new();
    private IInputElement? _backgroundTabFocus;
    private readonly Dictionary<int, TabResults> _tabResults = new();
    private BooruSearchTabs? _searchTabs;
    private int? _renderedSearchTab;
    private TabScroll? _pendingTabScroll;
    private bool _watchersOpen;
    private bool _syncingTabs;
    private bool _selectNewTab;
    private long _savedTabTrace;
    private BooruResultRevision? _savedTabRevision;
    private HashSet<BooruPostKey>? _savedTabImages;
    private bool _savedTabTileSeen;

    /// <summary>The setting that limits the total number of search tabs (read at each use); the default without a host.</summary>
    internal Func<int>? SearchTabsLimit { get; set; }

    /// <summary>The setting that limits how many closed search tabs can be reopened in this session; the default without a host.</summary>
    internal Func<int>? ClosedTabsDepth { get; set; }

    internal BooruSearchTabs SearchTabs => _searchTabs ?? throw new InvalidOperationException("The search tabs are built with the body.");

    internal void SetSearchTabsRestoring(bool restoring)
    {
        Body.IsEnabled = Header.IsEnabled = !restoring;
        if (restoring) DismissSearchPopups();
        else Render(force: false);
    }

    internal void RestoreSearchTabs(BooruSearchTabState state, int tabLimit, int resultLimit)
    {
        _selectNewTab = true;
        try { SearchTabs.RestoreTargets(state, tabLimit, resultLimit, _model.Services.Source); }
        finally { _selectNewTab = false; }
        if (_savedTabTrace != 0)
        {
            BooruSearchView restored = _model.Search.View;
            _savedTabRevision = restored.ResultRevision;
            PerformanceDiagnostics.Record("booru.tabs.preview.file", request: _savedTabTrace,
                value: restored.Rows.Count(row => row.FromSavedPreview && row.PreviewBytes is not null));
        }
        Render(force: true);
    }

    internal void TrackSavedTabRestore(long trace)
    {
        _savedTabTrace = trace;
        bool recorded = false;
        ThumbnailViewport.TrackWindow(this, shown =>
        {
            if (!shown || recorded) return;
            recorded = true;
            PerformanceDiagnostics.Record("booru.tabs.page.shown", request: trace);
        });
    }

    private void RecordSavedTabVisibility(BooruResultRowView row, bool hasImage)
    {
        if (_savedTabRevision is not { } revision || revision != _model.Search.View.ResultRevision
            || !PerformanceDiagnostics.Enabled || !IsCurrentSearchSurface()) return;
        if (!_savedTabTileSeen)
        {
            _savedTabTileSeen = true;
            PerformanceDiagnostics.Record("booru.tabs.tile.visible", request: _savedTabTrace);
        }
        if (hasImage && (_savedTabImages ??= []).Add(row.Post.Identity))
            PerformanceDiagnostics.Record("booru.tabs.preview.visible", row.FromSavedPreview ? "file" : "loaded",
                request: _savedTabTrace, value: _savedTabImages.Count);
    }

    private void InitializeSearchTabs()
    {
        _searchTabs = new BooruSearchTabs(_model.Search,
            () => SearchTabsLimit?.Invoke() ?? _listProfile?.BooruSearchTabs ?? Config.BooruSearchTabsDefault,
            () => ClosedTabsDepth?.Invoke() ?? _listProfile?.BooruClosedTabsDepth ?? Config.BooruClosedTabsDepthDefault);
        AutomationProperties.SetAutomationId(_tabs, TabsName);
        AutomationProperties.SetAutomationId(_newTabButton, NewSearchTabName);
        AutomationProperties.SetAutomationId(_openWatchers, OpenWatchersName);
        AutomationProperties.SetAutomationId(_watchersTab, WatchersTabName);
        AutomationProperties.SetAutomationId(_tabLimitText, TabLimitNoticeName);
        AutomationProperties.SetAutomationId(_downloadAll, DownloadAllName);
        AutomationProperties.SetAutomationId(_downloadPage, DownloadPageName);
        AutomationProperties.SetAutomationId(_bulkHost, BulkStatusName);
        AutomationProperties.SetAccessibilityView(_addTab, AccessibilityView.Raw);
        _tabs.Items.Add(_addTab);
        ViewportToolTip.OpenAbove(_newTabButton);
        _newTabButton.Click += (_, _) => OpenNewSearchTab();
        InitializeTabStrip();
        _watcherHeader = MakeClosableHeader(_watchersTab, CloseWatchers, CloseWatchersName);
        _searchTabs.Changed += SyncSearchTabs;
        _tabs.SelectionChanged += OnTabsSelectionChanged;
        _tabs.AddHandler(KeyDownEvent, OnTabHeaderKeyDown, RoutingStrategies.Tunnel);
        _tabs.AddHandler(PointerPressedEvent, OnTabPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _tabs.AddHandler(PointerReleasedEvent, OnTabPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        SyncSearchTabs();
    }

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        BeginTabDrag(e);
        TabItem? target = MiddleClickTracker.IsPress(e, _tabs) ? ClosableTabAt(e.Source) : null;
        if (target is not null) CancelTabDrag();
        _tabMiddleClick.Pressed(target);
        _backgroundTabFocus = target is { IsSelected: false } ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() : null;
        if (target is not null) e.Handled = true;
    }

    private void OnTabPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (CompleteTabDrag(e)) return;
        if (_closed || !MiddleClickTracker.IsRelease(e)) return;
        IInputElement? focus = _backgroundTabFocus;
        _backgroundTabFocus = null;
        TabItem? tab = ClosableTabAt(MiddleClickTracker.HitAt(e, _tabs));
        if (!_tabMiddleClick.Released(tab)) return;
        e.Handled = true;
        if (tab?.Tag is int id) CloseSearchTab(id);
        else CloseWatchers();
        focus?.Focus();
    }

    private TabItem? ClosableTabAt(object? source)
    {
        if (source is not Visual visual) return null;
        foreach (Visual ancestor in visual.GetSelfAndVisualAncestors())
        {
            if (ReferenceEquals(ancestor, _tabs) || ancestor is Button) break;
            if (ancestor is TabItem item && (item.Tag is int || ReferenceEquals(item, _watchersTab)))
                return item;
        }
        return null;
    }

    private StackPanel BuildBulkStatus()
    {
        AutomationProperties.SetAutomationId(_portabilityNotice, PortabilityNoticeName);
        AutomationProperties.SetLiveSetting(_portabilityNotice, AutomationLiveSetting.Polite);
        _portabilityHost.Child = _portabilityNotice;
        _bulkHost.Child = new WrapPanel
        {
            ItemSpacing = WorkspaceTokens.Space(8), LineSpacing = WorkspaceTokens.Space(4),
            Children = { _bulkText, _downloadAll, _downloadPage }
        };
        AutomationProperties.SetLiveSetting(_bulkText, AutomationLiveSetting.Polite);
        _downloadAll.Click += (_, _) => StopRenderedBulk(pageOnly: false);
        _downloadPage.Click += (_, _) => StopRenderedBulk(pageOnly: true);
        _searchNotices.Children.AddRange([_portabilityHost, _bulkHost]);
        return _searchNotices;
    }

    // ---- empty results, result summary in the page menu and on the filter --------------------------------------

    private readonly Button _resetLoadFilter = new()
    {
        Name = "BooruResetLoadFilter", Classes = { "primary" }, IsVisible = false
    };
    private WorkspaceEmptyState _emptySearchResults = null!;

    // When the content rules hide every hit, the empty state's one action opens them (the shield's command).
    private readonly Button _emptyOpenRules = new()
    {
        Name = "BooruEmptyOpenRules", Classes = { "primary" }, IsVisible = false
    };

    private WorkspaceEmptyState BuildEmptySearchResults()
    {
        AutomationProperties.SetAutomationId(_emptyOpenRules, _emptyOpenRules.Name);
        CommandBindings.EnsureIconBeforeText(_emptyOpenRules, "shield", wrapLabel: true);
        _emptyOpenRules.Click += (_, _) =>
        {
            if (!_closed && _contentRules.IsEffectivelyVisible && _contentRules.IsEffectivelyEnabled
                && _model.Services.Content is not null) EditContent?.Invoke();
        };
        StackPanel actions = new() { Classes = { "workspace-empty-actions" }, Children = { _resetLoadFilter, _emptyOpenRules } };
        _emptySearchResults = WorkspaceEmptyState.Create("BooruEmptySearchResults", string.Empty, actions);
        _emptySearchResults.Classes.Add("workspace-empty-icon-state");
        _emptySearchResults.IsVisible = false;
        AutomationProperties.SetLiveSetting(_emptySearchResults.Sentence!, AutomationLiveSetting.Polite);
        CommandBindings.EnsureIconBeforeText(_resetLoadFilter, "filter", wrapLabel: true);
        _resetLoadFilter.Click += (_, _) =>
        {
            _searchOverflow.Focus(NavigationMethod.Tab);
            _model.Search.SetLoadFilter(BooruLoadFilter.All);
        };
        return _emptySearchResults;
    }

    private Control BuildRestoredSearchState()
    {
        _restoredState = WorkspaceEmptyState.Create(RestoredStateName, string.Empty);
        _restoredState.IsVisible = false;
        AutomationProperties.SetAutomationId(_restoredState, RestoredStateName);
        return _restoredState;
    }

    /// <summary>Shows a themed empty state for a restored search tab that has not been loaded yet.</summary>
    private bool RenderRestoredSearchState(BooruSearchView view, bool otherState)
    {
        bool show = !otherState && !IsWatchersTabSelected && view.Status == BooruSearchStatus.Idle
            && view.NeedsLoad && view.CanRetry && !BooruText.SearchShowsRepair(view, _repair);
        bool hadFocus = !show && _restoredState.IsVisible && _restoredState.IsKeyboardFocusWithin && !IsWatchersTabSelected;
        _restoredState.IsVisible = show;
        if (show)
        {
            _retry.Classes.Set("stretch-action", false);
            _retry.Classes.Set("primary", true);
            _retry.HorizontalAlignment = HorizontalAlignment.Center;
            _restoredState.Show(Texts.T("emptyState.booru.restoredDescription"), _retry, Texts.T("emptyState.booru.restoredTitle"));
            return true;
        }
        if (ReferenceEquals(_restoredState.Action, _retry))
            _restoredState.Show(string.Empty, action: null);
        if (!ReferenceEquals(_retry.Parent, _statusStack))
        {
            if (_retry.Parent is Panel previous) previous.Children.Remove(_retry);
            _statusStack.Children.Insert(_statusStack.Children.IndexOf((Control)_statusText.Parent!) + 1, _retry);
        }
        _retry.Classes.Set("primary", false);
        _retry.Classes.Set("stretch-action", true);
        _retry.ClearValue(HorizontalAlignmentProperty);
        if (hadFocus)
        {
            if (_cancel.IsEffectivelyVisible) _cancel.Focus(NavigationMethod.Tab);
            else if (_input.IsEffectivelyVisible) FocusSearchInput();
        }
        return false;
    }

    /// <summary>
    /// Empty results are a state in the viewport. Populated results say nothing under themselves: the load-filter and content-rule summary
    /// heads the page menu when present. The navigation keeps the status as help text, and a paused search uses the notice band.
    /// </summary>
    private void RenderBottomStatus(BooruSearchView view)
    {
        bool below = view.Status is BooruSearchStatus.Results or BooruSearchStatus.Empty && !_retry.IsVisible;
        bool empty = below && view.VisibleRows.IsEmpty;
        _emptySearchResults.IsVisible = empty;
        if (empty)
        {
            bool filtered = LoadFilterSummary(view, 0) is not null;
            _emptySearchResults.Title = Texts.T(filtered ? "emptyState.filtered.title" : "emptyState.booru.emptyTitle");
            _emptySearchResults.Sentence!.Text = _statusText.Text;
            _emptySearchResults.RefreshAutomation();
            _resetLoadFilter.IsVisible = filtered;
            _resetLoadFilter.Content = Texts.T("booru.ui.loadFilter.all");
            // One action: the load filter when it hides the hits, else the content rules when they hide them all.
            _emptyOpenRules.IsVisible = !_resetLoadFilter.IsVisible && view.Rows.IsEmpty && view.HiddenCount > 0
                && _model.Services.Content is not null && EditContent is not null;
            _emptyOpenRules.Content = Texts.T("booru.preview.openRules");
        }
        string? summary = below && !empty ? ResultSummary(view) : null;
        bool paused = below && _model.Search.IsPaused;
        _pausedText.Text = paused ? BooruText.SearchStatus(view, paused: true) : null;
        AutomationProperties.SetName(_pausedText, _pausedText.Text);
        _pausedHost.IsVisible = paused;
        if (paused) ApplyTone(_pausedHost, BooruNoticeKind.Warning);
        // Cancel stays in the Search slot while the result area shows the pending search.
        bool searching = view.Status == BooruSearchStatus.Searching;
        _searchWaitState.IsVisible = searching && view.VisibleRows.IsEmpty;
        if (_searchWaitState.IsVisible) _searchWaitState.Sentence!.Text = _statusText.Text;
        bool otherState = below || searching || _disabledSourceHost.IsVisible;
        bool newTab = RenderNewTabState(view, otherState);
        bool restored = RenderRestoredSearchState(view, otherState || newTab);
        WorkViewElement.SetStateVisible(_statusHost, !otherState && !newTab && !restored);
        string? details = below && !empty ? BooruText.SearchStatus(view, paused: false) : null;
        string help = string.Join(Environment.NewLine, new[] { details, summary }.OfType<string>());
        _pageStepper.PresentSummary(_canPage && help.Length > 0 ? help : null);
    }

    /// <summary>"12 hidden by the content rules" and "3 of 20 shown, filter: to download" for the visible results, or null.</summary>
    private static string? ResultSummary(BooruSearchView view)
    {
        string? hidden = view.HiddenCount > 0 ? Texts.T("booru.content.hidden", view.HiddenCount) : null;
        string? filter = LoadFilterSummary(view, view.VisibleRows.Length);
        return hidden is null ? filter : filter is null ? hidden : hidden + Environment.NewLine + filter;
    }

    private static string? LoadFilterSummary(BooruSearchView view, int visibleCount)
    {
        if (view.LoadFilter == BooruLoadFilter.All || view.Rows.IsEmpty) return null;
        string filter = Texts.T(view.LoadFilter == BooruLoadFilter.ToLoad ? "booru.ui.loadFilter.toLoad" : "booru.ui.loadFilter.saved");
        string counts = Texts.T("booru.ui.loadFilter.summary", visibleCount, view.Rows.Length, filter, view.Rows.Length - visibleCount);
        return visibleCount == 0 ? Texts.T("booru.ui.loadFilter.noMatches", filter) + Environment.NewLine + counts : counts;
    }

    // ---- tabs ------------------------------------------------------------------------------------------

    internal async Task SubmitSearchAsync(bool alternate = false)
    {
        if (_closed) return;
        BooruSearchModel search = _model.Search;
        search.SetInput(_input.Text); // The field's change event may still be queued.
        if (!search.CanSubmit) return;
        if (alternate && SearchTabs.ActiveId.HasValue)
        {
            BooruSearchView draft = search.View;
            bool isSafebooru = SearchTabs.ActiveIsSafebooru;
            if (!OpenSearchTab()) return;
            if (isSafebooru) SearchTabs.MarkActiveAsSafebooru();
            search.SetMode(draft.Mode);
            search.SetInput(draft.Input);
        }
        else ClearTabLimitNotice();
        bool keepInputFocus = SearchTabs.ActiveId is null && _input.IsKeyboardFocusWithin;
        Task pending = search.SubmitAsync(remember: true);
        if (keepInputFocus && SearchTabs.ActiveId is { } first) QueueSearchInputFocus(first);
        await pending;
    }

    private void RenderSearchActions(BooruSearchView view)
    {
        BooruSearchModel model = _model.Search;
        string label = Texts.T(view.Mode == BooruInputMode.Post ? "booru.ui.lookup" : "booru.ui.search");
        SetSearchCaption(_submitLabel, label);
        AutomationProperties.SetName(_submit, label);
        _submit.IsEnabled = model.CanSubmit;
        string? tip = view.Parsed.Kind == BooruInputKind.Invalid ? BooruText.Issue(view.Parsed.Issue)
            : model.IsPaused ? BooruText.SearchStatus(view, paused: true) : null;
        if (_submit.IsEnabled && CommandCatalog.ShortcutTooltipDisplay(SubmitCommand, "booru") is { } shortcut)
            tip = label + " · " + shortcut;
        string alternateLabel = Texts.T("booru.tabs.searchNewShort");
        _alternateSubmit.Content = alternateLabel;
        _alternateSubmit.IsEnabled = model.CanSubmit;
        AutomationProperties.SetName(_alternateSubmit, alternateLabel);
        string? alternateKey = CommandCatalog.ShortcutTooltipDisplay(AlternateSubmitCommand, "booru");
        string alternateTip = alternateKey == null ? alternateLabel : alternateLabel + " · " + alternateKey;
        ToolTip.SetTip(_alternateSubmit, alternateTip);
        AutomationProperties.SetHelpText(_alternateSubmit, alternateTip);
        ToolTip.SetTip(_submit, tip ?? label);
        ToolTip.SetShowOnDisabled(_submit, true);
        AutomationProperties.SetHelpText(_submit, tip ?? string.Empty);
    }

    internal static bool MatchesSearchShortcut(KeyEventArgs e, string command, EffectiveShortcutBindings bindings) =>
        bindings.Matches(e, command, "booru");

    internal bool TryShowQueryInNewTab(string query, IBooruSearchPort? source = null, bool isSafebooru = false)
    {
        if (source is not null && !_model.Sources.Any(item => ReferenceEquals(item.Search, source))) return false;
        if (!OpenSearchTab()) return false;
        if (source is not null) SearchTabs.SelectSource(source.ProviderId, source.InstanceId);
        if (isSafebooru) SearchTabs.MarkActiveAsSafebooru();
        ShowQuery(query);
        return true;
    }

    // Both watcher entry points use the ordinary search/lookup tab and its provider and content gates.
    internal async Task<bool> OpenExactInputAsync(IBooruSearchPort source, BooruInputMode mode, string input,
        Func<bool>? openGalleryWhen = null)
    {
        if (!TryPrepareExactInput(source, mode, input)) return false;
        var tab = SearchTabs.ActiveId;
        BooruSearchView view = _model.Search.View;
        BooruInputKind kind = mode == BooruInputMode.Tags ? BooruInputKind.Tags : BooruInputKind.Post;
        if (view.Parsed.Kind == kind && view.Status is not (BooruSearchStatus.Results or BooruSearchStatus.Empty or BooruSearchStatus.Searching))
            await _model.Search.SubmitAsync();
        if (openGalleryWhen == null) return true;
        BooruSearchView current = _model.Search.View;
        return tab == SearchTabs.ActiveId && current.ProviderId == source.ProviderId && current.InstanceId == source.InstanceId
            && current.Parsed.Kind == BooruInputKind.Post && current.Input == input && openGalleryWhen() && OpenGallery(input);
    }

    internal bool TryPrepareExactInput(IBooruSearchPort source, BooruInputMode mode, string input)
    {
        if (_closed) return false;
        if (!_model.Sources.Any(item => ReferenceEquals(item.Search, source)))
        {
            if (TryBeginLinkAction(out long revision)) SetLinkNote(("booru.ui.status.unavailable", string.Empty, true), revision);
            return false;
        }
        bool reusable = SearchTabs.FindExactInput(source, mode, input) is { } matching && SearchTabs.Select(matching);
        if (reusable)
        {
            _tabs.SelectedItem = ActiveSearchItem;
            ClearTabLimitNotice();
            QueueSearchInputFocus(SearchTabs.ActiveId);
        }
        else
        {
            if (!TryShowQueryInNewTab(input, source)) return false;
            _model.Search.SetMode(mode);
        }
        return true;
    }

    private void SearchOtherSource(string query, IBooruSearchPort source)
    {
        BooruQueryPortability portable = BooruQueryPortability.ForOtherSource(query);
        if (!TryShowQueryInNewTab(portable.Query, source)) return;
        if (portable.RemovedTerms.Length > 0 && SearchTabs.ActiveId is { } id)
        {
            _portableQueries[id] = (source, portable);
            RenderPortabilityNotice(_model.Search.View);
        }
        if (portable.Query.Length > 0)
            OpenActions.Start(() => SubmitSearchAsync(), "booru.search.other-source");
    }

    private void RenderPortabilityNotice(BooruSearchView view)
    {
        string? notice = null;
        if (SearchTabs.ActiveId is { } id)
        {
            if (_portableQueries.TryGetValue(id, out var entry)
                && view.ProviderId == entry.Source.ProviderId && view.InstanceId == entry.Source.InstanceId
                && view.Input == entry.Query.Query)
                notice = Texts.T("booru.tabs.searchOtherSource.removed", entry.Query.RemovedTerms);
            else if (_portableDisabledQueries.TryGetValue(id, out var disabledEntry)
                && view.ProviderId == disabledEntry.SourceId && view.Input == disabledEntry.Query.Query)
                notice = Texts.T("booru.tabs.searchOtherSource.removed", disabledEntry.Query.RemovedTerms);
        }
        _portabilityNotice.Text = notice;
        _portabilityHost.IsVisible = _portabilityNotice.Text is not null;
        _searchNotices.IsVisible = _portabilityHost.IsVisible || _bulkHost.IsVisible;
    }

    private bool OpenSearchTab(int? copyFrom = null)
    {
        if (_closed || _searchTabs is not { } tabs) return false;
        string? copiedCursor = copyFrom is not { } source ? null
            : source == tabs.ActiveId ? _resultViewer?.CurrentPostId ?? _cursorPostId
            : _tabResults.GetValueOrDefault(source)?.Position.Cursor;
        int id;
        _selectNewTab = true;
        try { id = tabs.Add(copyFrom); }
        finally { _selectNewTab = false; }
        if (id < 0)
        {
            _refusedTabLimit = tabs.Limit;
            RenderTabLimitNotice();
            return false;
        }
        ClearTabLimitNotice();
        SetCursor(copiedCursor);
        QueueSearchInputFocus(id);
        return true;
    }

    internal bool CanOpenNewSearchTab => !_closed && Body.IsEnabled && _searchTabs is not null;

    internal void OpenNewSearchTab()
    {
        if (!CanOpenNewSearchTab) return;
        if (OpenSearchTab()) return;
        if (IsSearchItem(_tabs.SelectedItem)) FocusSearchInput();
        else _watchersTab.Focus();
    }

    internal bool CanCloseActiveTab => !_closed && Body.IsEnabled
        && (_tabs.SelectedItem is TabItem { Tag: int } || ReferenceEquals(_tabs.SelectedItem, _watchersTab));

    internal bool CloseActiveTab()
    {
        if (!CanCloseActiveTab) return false;
        if (_tabs.SelectedItem is TabItem { Tag: int id })
        {
            CloseSearchTab(id);
            return true;
        }
        if (ReferenceEquals(_tabs.SelectedItem, _watchersTab))
        {
            CloseWatchers();
            return true;
        }
        return false;
    }

    private List<TabItem> NavigableTabs() =>
        _tabs.Items.OfType<TabItem>()
            .Where(item => item.Tag is int || ReferenceEquals(item, _watchersTab))
            .ToList();

    internal bool CanSwitchSearchTab => !_closed && Body.IsEnabled && NavigableTabs().Count > 1;

    internal bool SelectAdjacentTab(int delta)
    {
        if (!CanSwitchSearchTab || delta == 0) return false;
        List<TabItem> tabs = NavigableTabs();
        int count = tabs.Count;
        if (count <= 1) return false;
        int current = _tabs.SelectedItem is TabItem selected ? tabs.IndexOf(selected) : -1;
        int target = current < 0 ? (delta > 0 ? 0 : count - 1) : ((current + delta) % count + count) % count;
        TabItem next = tabs[target];
        _tabs.SelectedItem = next;
        if (next.Tag is int id) QueueSearchInputFocus(id);
        else if (ReferenceEquals(next, _watchersTab)) _watchersTab.Focus();
        return true;
    }

    internal bool TryHandleTabShortcut(KeyEventArgs e)
    {
        if (_closed || !Body.IsEnabled || e.Handled || ShortcutServiceCapturing()) return false;
        EffectiveShortcutBindings bindings = ShortcutService.Current;
        if (MatchesSearchShortcut(e, NewSearchTabCommand, bindings))
        {
            e.Handled = true;
            if (CanOpenNewSearchTab) OpenNewSearchTab();
            return true;
        }
        if (MatchesSearchShortcut(e, CloseSearchTabCommand, bindings))
        {
            e.Handled = true;
            if (CanCloseActiveTab) CloseActiveTab();
            return true;
        }
        if (MatchesSearchShortcut(e, ReopenSearchTabCommand, bindings))
        {
            e.Handled = true;
            if (CanReopenSearchTab) ReopenSearchTab();
            return true;
        }
        if (MatchesSearchShortcut(e, PreviousSearchTabCommand, bindings))
        {
            e.Handled = true;
            if (CanSwitchSearchTab) SelectAdjacentTab(-1);
            return true;
        }
        if (MatchesSearchShortcut(e, NextSearchTabCommand, bindings))
        {
            e.Handled = true;
            if (CanSwitchSearchTab) SelectAdjacentTab(1);
            return true;
        }
        return false;
    }

    private bool MoveSearchTab(int id, int delta) => !_closed && _searchTabs?.Move(id, delta) == true;

    internal bool CanReopenSearchTab => !_closed && Body.IsEnabled && _searchTabs?.HasClosedTab == true;

    internal void ReopenSearchTab()
    {
        if (!CanReopenSearchTab) return;
        _selectNewTab = true;
        (int Id, BooruTabPosition? Position, bool Refresh)? reopened;
        try { reopened = SearchTabs.ReopenLast(); }
        finally { _selectNewTab = false; }
        if (reopened is not { } tab)
        {
            _refusedTabLimit = SearchTabs.Limit;
            RenderTabLimitNotice();
            return;
        }

        ClearTabLimitNotice();
        if (tab.Position is { } position) _pendingTabScroll = new(_model.Search.View.ResultRevision, position);
        if (tab.Refresh)
            OpenActions.Start(() => RetrySearchAsync(rememberSearch: false), "booru.tabs.reopen");
        QueueSearchInputFocus(tab.Id);
    }

    private Task RetrySearchAsync(bool rememberSearch = true)
    {
        BooruSearchView before = _model.Search.View;
        Task retry = _model.Search.RetryAsync(rememberSearch);
        if (_pendingTabScroll is { } scroll && scroll.Revision == before.ResultRevision)
            _pendingTabScroll = scroll with { Revision = _model.Search.View.ResultRevision };
        return retry;
    }

    private void QueueSearchInputFocus(int? id) => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed && SearchTabs.ActiveId == id && IsSearchItem(_tabs.SelectedItem)) FocusSearchInput();
    }, DispatcherPriority.Loaded);

    private void ClearTabLimitNotice()
    {
        if (_refusedTabLimit is null) return;
        _refusedTabLimit = null;
        RenderTabLimitNotice();
    }

    private void RenderTabLimitNotice()
    {
        _tabLimitText.Text = _refusedTabLimit is { } limit ? Texts.T("booru.tabs.limit", limit) : string.Empty;
        _tabLimitHost.IsVisible = _refusedTabLimit.HasValue;
        if (Footer is not null) Footer.IsVisible = _linkNote.IsVisible || _tabLimitHost.IsVisible;
    }

    private TabItem ActiveSearchItem => SearchTabs.ActiveId is { } id ? _searchItems[id].Item : _addTab;

    private IBooruSearchPort? _watchersSource;
    private BooruWorkbenchModel.WatcherBinding DisplayedWatcherBinding => _model.WatchersFor(_watchersSource);
    private BooruWatcherListModel DisplayedWatchers => DisplayedWatcherBinding.List;
    internal bool IsWatchersTabSelected => ReferenceEquals(_tabs.SelectedItem, _watchersTab);
    internal Action? WatchersTabChanged { get; set; }

    internal void ShowSearchForWatcherSetup()
    {
        if (_closed || _searchTabs is null) return;
        _tabs.SelectedItem = ActiveSearchItem;
        QueueSearchInputFocus(SearchTabs.ActiveId);
    }

    internal void ShowWatchers(IBooruSearchPort? source = null)
    {
        if (_closed || _searchTabs is null) return;
        if (!ReferenceEquals(_watchersSource, source)) DismissActionMenus();
        _watchersSource = source;
        _watchersOpen = true;
        SyncSearchTabs();
        _tabs.SelectedItem = _watchersTab;
        _watchersTab.Focus();
        OnModelChanged();
    }

    internal async Task<bool> ShowWatcherAsync(IBooruSearchPort source, string watcherId, Func<bool> isCurrent)
    {
        if (_closed || !isCurrent()) return false;
        ShowWatchers(source);
        Render(force: false);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_closed || !isCurrent() || !ReferenceEquals(_watchersSource, source)
                || !ReferenceEquals(_tabs.SelectedItem, _watchersTab)) return false;
            if (_watchers.Children.OfType<Border>().FirstOrDefault(card => card.Name == "BooruWatcher:" + watcherId) is not { } target)
                return false;
            target.BringIntoView();
            return target.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    internal void CloseWatchers()
    {
        if (_closed || !_watchersOpen) return;
        bool wasActive = ReferenceEquals(_tabs.SelectedItem, _watchersTab);
        _watchersSource = null;
        _watchersOpen = false;
        SyncSearchTabs();
        if (wasActive) QueueSearchInputFocus(SearchTabs.ActiveId);
    }

    private bool IsSearchItem(object? item) => item is TabItem { Tag: int } || ReferenceEquals(item, _addTab);

    private void OnTabHeaderKeyDown(object? sender, KeyEventArgs e)
    {
        if (_closed || e.Key is not (Key.Left or Key.Right)
            || e.Source is not TabItem item || ShortcutServiceCapturing()) return;
        bool forward = (e.Key == Key.Right) != (item.FlowDirection == FlowDirection.RightToLeft);
        int step = forward ? 1 : -1;
        if (e.KeyModifiers == KeyModifiers.Shift)
        {
            if (item.Tag is int tabId && MoveSearchTab(tabId, step))
            {
                if (!item.Focus(NavigationMethod.Directional))
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_closed && _searchItems.ContainsKey(tabId)) item.Focus(NavigationMethod.Directional);
                    }, DispatcherPriority.Loaded);
                e.Handled = true;
            }
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        int index = _tabs.Items.IndexOf(item);
        if (index < 0) return;
        for (index += step; index >= 0 && index < _tabs.ItemCount; index += step)
        {
            if (_tabs.Items[index] is not TabItem { Focusable: true } next) continue;
            e.Handled = next.Focus(NavigationMethod.Directional);
            return;
        }
    }

    private void OnTabsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_closed || e.Source != _tabs) return;
        DismissTileHoverPreview();
        if (_syncingTabs || _tabs.SelectedItem is not TabItem item) return;
        if (ReferenceEquals(item, _addTab) && SearchTabs.ActiveId.HasValue)
        {
            _tabs.SelectedItem = ActiveSearchItem;
            return;
        }
        _resultMiddleClick.Cancel();
        DismissActionMenus();
        ClearTabLimitNotice();
        SyncTabContent();
        QueueActiveTabReveal();
        OnModelChanged();
        if (item.Tag is int searchId) SearchTabs.Select(searchId);
    }

    private void SyncTabContent()
    {
        bool showWatchers = IsWatchersTabSelected;
        if (_watchersContent.IsVisible == showWatchers) return;
        if (showWatchers)
        {
            DismissSearchPopups();
            _inputIssue.IsVisible = false;
            // The header leaves the hidden search host before the watchers show.
            PlaceHeaderBelowTopDock(false);
        }
        // The result slots of row 2 leave the focus and reading order with the search on the watcher tab.
        SearchContent.IsVisible = _searchHead.IsVisible = !showWatchers;
        SyncToolbarTrailingSlots();
        _watchersContent.IsVisible = showWatchers;
        WatchersTabChanged?.Invoke();
    }

    private void DismissSearchPopups()
    {
        DismissLocalTags();
        _mode.IsDropDownOpen = _sourcePicker.IsDropDownOpen = false;
        DismissActionMenus();
    }

    private BooruTabPosition? CurrentTabPosition(BooruSearchView view)
    {
        if (_pendingTabScroll is { } pending && pending.Revision == view.ResultRevision) return pending.Position;
        if (_renderedResultRevision != view.ResultRevision) return null;
        return new(_resultScroll.Offset.Y, _resultViewer?.CurrentPostId ?? _cursorPostId);
    }

    private void QueueTabScroll(BooruSearchView view)
    {
        if (_pendingTabScroll is not { } pending) return;
        if (pending.Revision != view.ResultRevision)
        {
            _pendingTabScroll = null;
            return;
        }
        if (view.Status != BooruSearchStatus.Results || view.VisibleRows.IsEmpty) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || !IsEffectivelyVisible || _pendingTabScroll != pending || _model.Search.View.ResultRevision != pending.Revision
                || !IsSearchItem(_tabs.SelectedItem)) return;
            _pendingTabScroll = null;
            _resultScroll.Offset = new Vector(_resultScroll.Offset.X, pending.Position.Offset);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Brings the strip and shared search surface in line with the tab model.</summary>
    private void SyncSearchTabs()
    {
        if (_closed || _searchTabs is not { } tabs) return;
        if (_renderedSearchTab != tabs.ActiveId)
        {
            DismissSearchPopups();
            if (_renderedSearchTab is { } previous && tabs.ViewOf(previous) is { } previousView)
            {
                BooruTabPosition position = CurrentTabPosition(previousView)
                    ?? new(0, _resultViewer?.CurrentPostId ?? _cursorPostId);
                _tabResults[previous] = new(position, previousView.ResultId, _selectedResults);
            }
            _pendingTabScroll = null;
            _renderedSearchTab = tabs.ActiveId;
            DismissResultViewer();
            ReleaseGallery();
            ClearResultPreviewSources();
            TabResults? restored = tabs.ActiveId is { } active ? _tabResults.GetValueOrDefault(active) : null;
            _cursorPostId = restored?.Position.Cursor;
            BooruSearchView current = _model.Search.View;
            if (restored is not null && restored.ResultId == current.ResultId)
            {
                _pendingTabScroll = new(current.ResultRevision, restored.Position);
                _selectedResults = restored.Selected;
            }
            else _selectedResults = new HashSet<string>(StringComparer.Ordinal);
            _selectionPage = SelectionPage(current);
            _resultsLayout = null;
        }
        _syncingTabs = true;
        try
        {
            IReadOnlyList<int> ids = tabs.Ids;
            HashSet<int> wanted = ids.ToHashSet();
            bool keepWatchers = _watchersOpen && !_selectNewTab && ReferenceEquals(_tabs.SelectedItem, _watchersTab);
            foreach (int id in _tabResults.Keys.Where(id => !wanted.Contains(id)).ToArray())
                _tabResults.Remove(id);
            foreach (int id in _searchItems.Keys.Where(id => !wanted.Contains(id)).ToArray())
            {
                _tabs.Items.Remove(_searchItems[id].Item);
                _searchItems[id].Dispose();
                _searchItems.Remove(id);
                _portableQueries.Remove(id);
                _portableDisabledQueries.Remove(id);
                if (_autoSubmitOnEnableTabId == id) _autoSubmitOnEnableTabId = null;
            }
            TabItem nextItem = _tabs.Items.Contains(_watchersTab) ? _watchersTab : _addTab;
            foreach (int id in ids)
            {
                if (_searchItems.ContainsKey(id)) continue;
                TabItem item = new() { Tag = id };
                TabHeader header = MakeClosableHeader(item, () => CloseSearchTab(id));
                item.DoubleTapped += (_, e) =>
                {
                    if (ClosableTabAt(e.Source) != item) return;
                    e.Handled = true;
                    RequestSearchTabRename(id);
                };
                item.KeyDown += (_, e) =>
                {
                    if (!IsSearchTabRenameGesture(e) || ClosableTabAt(e.Source) != item) return;
                    e.Handled = true;
                    RequestSearchTabRename(id);
                };
                _searchItems[id] = new(item, header, () => BuildSearchTabMenu(id), FocusSearchInput);
                _tabs.Items.Insert(_tabs.Items.IndexOf(nextItem), item);
            }
            for (int target = 0; target < ids.Count; target++)
            {
                TabItem expected = _searchItems[ids[target]].Item;
                int current = _tabs.Items.IndexOf(expected);
                if (current != target)
                {
                    _tabs.Items.RemoveAt(current);
                    _tabs.Items.Insert(target, expected);
                }
            }

            if (_watchersOpen && !_tabs.Items.Contains(_watchersTab)) _tabs.Items.Insert(_tabs.Items.IndexOf(_addTab), _watchersTab);
            if (!_watchersOpen) _tabs.Items.Remove(_watchersTab);
            _tabs.SelectedItem = keepWatchers ? _watchersTab : ActiveSearchItem;
            SyncTabContent();
        }
        finally { _syncingTabs = false; }
        QueueActiveTabReveal();
        OnModelChanged();
    }

    internal Action<string, string?>? ShowTabSettings { get; set; }

    private ContextMenuBuilder BuildSearchTabMenu(int id)
    {
        ContextMenuBuilder menu = new ContextMenuBuilder()
            .Item("booru.tabs.rename", Texts.T("booru.tabs.rename"), () => RequestSearchTabRename(id), icon: "edit-2")
            .Item("booru.tabs.duplicate", Texts.T("booru.tabs.duplicate"), () => OpenSearchTab(id),
                SearchTabs.CanAdd, reason: SearchTabs.CanAdd ? null : Texts.T("booru.tabs.limit", SearchTabs.Limit),
                availableWhen: () => SearchTabs.CanAdd && _searchItems.ContainsKey(id), icon: "copy")
            .Item("booru.tabs.moveLeft", Texts.T("booru.tabs.moveLeft"), () => MoveSearchTab(id, -1),
                SearchTabs.CanMove(id, -1), availableWhen: () => _searchItems.ContainsKey(id) && SearchTabs.CanMove(id, -1), icon: "arrow-left")
            .Item("booru.tabs.moveRight", Texts.T("booru.tabs.moveRight"), () => MoveSearchTab(id, 1),
                SearchTabs.CanMove(id, 1), availableWhen: () => _searchItems.ContainsKey(id) && SearchTabs.CanMove(id, 1), icon: "arrow-right");

        if (ShowTabSettings is { } showSettings)
        {
            menu.Section()
                .Item("booru.tabs.settings.format", Texts.T("settings.booru.tabTitleFormat") + "…",
                    () => showSettings(SettingsFieldId.BooruTabTitleFormat, null), availableWhen: CanShowSettings, icon: "settings")
                .Item("booru.tabs.settings.prefix", Texts.T("settings.booru.tabSourcePrefix") + "…",
                    () => showSettings(SettingsFieldId.BooruTabSourcePrefix, SearchTabs.TitleSourceKey(id)),
                    availableWhen: CanShowSettings, icon: "settings");
        }

        string? ReopenReason() => !CanReopenSearchTab ? null : SearchTabs.CanAdd ? null : Texts.T("booru.tabs.limit", SearchTabs.Limit);
        return menu
            .Section()
            .Command(ReopenSearchTabCommand, ReopenSearchTab, available: CanReopenSearchTab && SearchTabs.CanAdd,
                reason: ReopenReason(), availableWhen: () => CanReopenSearchTab && SearchTabs.CanAdd,
                reasonWhen: ReopenReason, keyContext: "booru")
            .Command(CloseSearchTabCommand, () => CloseSearchTab(id), available: _searchItems.ContainsKey(id),
                availableWhen: () => _searchItems.ContainsKey(id), keyContext: "booru")
            .Item("booru.tabs.closeOthers", Texts.T("booru.tabs.closeOthers"), () =>
            {
                foreach (int other in SearchTabs.Ids.Where(other => other != id)) CloseSearchTab(other);
            }, SearchTabs.Ids.Count > 1, availableWhen: () => _searchItems.ContainsKey(id) && SearchTabs.Ids.Count > 1, icon: "x");

        bool CanShowSettings() => !_closed && _searchItems.ContainsKey(id);
    }

    private TabHeader MakeClosableHeader(TabItem item, Action closeTab, string? closeName = null)
    {
        TextBlock title = new()
        {
            MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        closeName ??= CloseSearchTabName;
        Button close = new() { Name = closeName, Focusable = false, IsTabStop = false, Classes = { "ghost", "booru-tab-close" } };
        AutomationProperties.SetAutomationId(close, closeName);
        close.Content = WorkspaceIcons.Create(WorkspaceIcons.CloseSmall);
        close.Click += (_, e) => { e.Handled = true; closeTab(); };
        ContentControl draft = new()
        {
            Name = TabDraftMarkerName, VerticalAlignment = VerticalAlignment.Center, IsVisible = false
        };
        AutomationProperties.SetAutomationId(draft, TabDraftMarkerName);
        AutomationProperties.SetAccessibilityView(draft, AccessibilityView.Raw);
        draft.AttachedToVisualTree += (_, _) => draft.Content ??= CommandBindings.NamedIcon("edit-2", 12);
        Grid header = new() { ColumnDefinitions = new("*,Auto,Auto"), Children = { title, draft, close } };
        Grid.SetColumn(draft, 1);
        Grid.SetColumn(close, 2);
        draft.Margin = new Thickness(WorkspaceTokens.Space(4), 0);
        item.Header = header;
        ApplyTabWidth(item);
        item.SizeChanged += (_, e) => { if (e.WidthChanged && item.IsSelected) QueueActiveTabReveal(); };
        return new TabHeader(title, close, draft);
    }

    internal bool TryCloseActiveTab(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.Current.Platform != ShortcutPlatform.MacOS
            || e.Source is not Visual source || (source != this && !this.IsVisualAncestorOf(source))
            || !CommandBindings.Matches(e, "window.close")) return false;
        if (!CloseActiveTab()) return false;
        e.Handled = true;
        return true;
    }

    private void CloseSearchTab(int id)
    {
        if (_closed || _searchTabs is not { } tabs) return;
        bool wasActive = tabs.ActiveId == id;
        BooruTabPosition? position = tabs.ViewOf(id) is not { } view ? null
            : wasActive ? CurrentTabPosition(view)
            : _tabResults.GetValueOrDefault(id) is { } results && results.ResultId == view.ResultId ? results.Position : null;
        if (!tabs.Close(id, position)) return;
        ClearTabLimitNotice();
        if (wasActive && IsSearchItem(_tabs.SelectedItem)) QueueSearchInputFocus(tabs.ActiveId);
    }

    private void RenderTabHeader(TabItem item, TabHeader header, string title, BooruSearchView? search = null)
    {
        ApplyTabWidth(item);
        header.Title.Text = title;
        string accessibleTitle = search is { ProviderId: AIBooruSource.Id or "safebooruorg" or "gelbooru"
            or "konachan" or "yandere" or DerpibooruRules.SourceId }
            ? $"{title} · {BooruText.ProviderName(search.ProviderId)}" : title;
        string? draft = search != null ? DraftSearchText(search) : null;
        string? executed = search != null ? ExecutedSearchText(search) : null;
        string? details = draft == null ? null : string.Join(Environment.NewLine, new[] { executed, draft }.OfType<string>());
        string tip = details is null ? accessibleTitle : accessibleTitle + Environment.NewLine + details;
        string? menuHint = item.Tag is int ? Texts.T("booru.tabs.menuHint") : null;
        if (menuHint != null) tip += Environment.NewLine + menuHint;
        header.Draft.IsVisible = draft != null;
        ToolTip.SetTip(header.Title, tip);
        ToolTip.SetTip(header.Draft, tip);
        ToolTip.SetTip(item, tip);
        AutomationProperties.SetHelpText(item, draft == null ? menuHint ?? string.Empty : tip);
        string closeName = Texts.T("booru.tabs.closeFor", title);
        ToolTip.SetTip(header.Close, closeName);
        AutomationProperties.SetName(header.Close, closeName);
        AutomationProperties.SetName(item, accessibleTitle);
    }

    // ---- render ----------------------------------------------------------------------------------------

    /// <summary>Tab titles, the buttons next to "Create watcher" and the bulk status; called with every render.</summary>
    private void RenderSearchTabs(BooruSearchView view, BooruWatcherListView watchers)
    {
        if (_searchTabs is not { } tabs) return;
        RenderBottomStatus(view);
        RenderPortabilityNotice(view);
        foreach (var (id, tab) in _searchItems)
        {
            BooruSearchView? snapshot = tabs.TabView(id);
            string title = tabs.Title(id, snapshot, _listProfile, Texts.T("booru.tabs.blank"), postId => Texts.T("booru.tabs.post", postId));
            RenderTabHeader(tab.Item, tab.Header, title, snapshot);
        }
        if (_watcherHeader is { } header)
        {
            string title = watchers.Status is BooruWatcherListStatus.Ready or BooruWatcherListStatus.Empty
                ? Texts.Count("booru.ui.tab.watchers", watchers.Rows.Count(row => row.Watcher.Status != BooruWatcherStatus.Removed))
                : Texts.T("downloads.watcher.tab");
            RenderTabHeader(_watchersTab, header, title);
        }
        // The header button counts what the tab counts (every watcher that is not removed) and names how many of them are active
        // (booru-design-final 3.6); on the watcher tab it shows that tab's source.
        BooruWatcherListView buttonWatchers = IsWatchersTabSelected ? watchers : _model.WatchersFor(view).List.View;
        int totalWatchers = buttonWatchers.Rows.Count(row => row.Watcher.Status != BooruWatcherStatus.Removed);
        int activeWatchers = buttonWatchers.Rows.Count(row => row.Watcher.Status is not (BooruWatcherStatus.Paused or BooruWatcherStatus.Removed));
        string watcherSource = IsWatchersTabSelected ? DisplayedWatcherBinding.Source.ProviderName : view.ProviderName;
        string watchersLabel = Texts.Count("booru.ui.tab.watchers", totalWatchers);
        string watchersTip = Texts.T("booru.tabs.watchersSummary", watcherSource, totalWatchers, activeWatchers);
        _openWatchers.IsVisible = IsWatchersTabSelected || _model.Search.SupportsWatchers(view);
        SetWatcherCaption(watchersLabel, totalWatchers);
        AutomationProperties.SetName(_openWatchers, watchersLabel);
        AutomationProperties.SetHelpText(_openWatchers, watchersTip + Environment.NewLine + Texts.Count("booru.tabs.watchersTip", activeWatchers));
        ToolTip.SetTip(_openWatchers, watchersTip);
        RenderTabLimitNotice();
        RenderTabScrollButtons();
        string newTabName = Texts.T("booru.tabs.new");
        IconButtons.Apply(_newTabButton, "plus", newTabName);
        ToolTip.SetTip(_newTabButton, AddSearchShortcut(newTabName, NewSearchTabCommand));

        BooruSearchModel model = _model.Search;
        BooruBulkView bulk = model.Bulk;
        bool belongsToTab = bulk.TabId == tabs.ActiveId && bulk.Scope == (view.ProviderId, view.InstanceId);
        bool running = bulk.IsRunning && belongsToTab;
        _renderedBulkOperationId = running ? bulk.OperationId : null;
        bool runningAll = running && !bulk.PageOnly;
        bool runningPage = running && bulk.PageOnly;
        string stop = Texts.T("booru.bulk.stop");
        if (running && bulk.ResultId != view.ResultId) stop += " · " + bulk.Query;
        RenderStopButton(_downloadAll, runningAll, stop, DownloadAllCommand);
        RenderStopButton(_downloadPage, runningPage, stop);

        // The counts belong to one search: they are shown only beside the results of that same search.
        bool showBulk = running || (belongsToTab && bulk.Phase == BooruBulkPhase.Finished && bulk.ResultId == view.ResultId);
        _bulkHost.IsVisible = showBulk;
        _searchNotices.IsVisible = _portabilityHost.IsVisible || showBulk;
        if (!showBulk) return;
        if (running)
        {
            _bulkText.Text = bulk.PageOnly
                ? Texts.T("booru.bulk.pageRunning", bulk.PageNumber ?? 1, bulk.Query, bulk.Found, bulk.Queued)
                : Texts.T("booru.bulk.running", bulk.Query, bulk.PagesRead, bulk.PagerLimits.Pages, bulk.Found, bulk.Queued);
            if (bulk.HiddenCount > 0) _bulkText.Text += " " + Texts.T("booru.content.hidden", bulk.HiddenCount);
            ApplyTone(_bulkHost, BooruNoticeKind.Info);
            return;
        }
        if (bulk.PageOnly)
        {
            _bulkText.Text = Texts.T("booru.bulk.pageResult", bulk.PageNumber ?? 1, bulk.Query, bulk.Found, bulk.Queued,
                bulk.AlreadyQueued, bulk.AlreadySaved, bulk.NoOriginal, bulk.Failed);
            if (bulk.End == BooruBulkEnd.Canceled) _bulkText.Text += " " + Texts.T("booru.bulk.endCanceled");
            if (bulk.HiddenCount > 0) _bulkText.Text += " " + Texts.T("booru.content.hidden", bulk.HiddenCount);
            ApplyTone(_bulkHost, bulk.End == BooruBulkEnd.Canceled || bulk.Failed > 0 ? BooruNoticeKind.Warning : BooruNoticeKind.Info);
            return;
        }
        string end = Texts.T(bulk.End switch
        {
            BooruBulkEnd.PageLimit => "booru.bulk.endLimit",
            BooruBulkEnd.SourceEnd => "booru.bulk.endEnd",
            BooruBulkEnd.Canceled => "booru.bulk.endCanceled",
            _ => "booru.bulk.endBlocked"
        });
        _bulkText.Text = Texts.T("booru.bulk.result", bulk.Query, bulk.Found, bulk.PagesRead, bulk.PagerLimits.Pages, bulk.Queued,
            bulk.AlreadyQueued, bulk.AlreadySaved, bulk.NoOriginal, bulk.Failed) + " " + end;
        if (bulk.HiddenCount > 0) _bulkText.Text += " " + Texts.T("booru.content.hidden", bulk.HiddenCount);
        ApplyTone(_bulkHost, bulk.End is BooruBulkEnd.Blocked or BooruBulkEnd.Canceled || bulk.Failed > 0 ? BooruNoticeKind.Warning : BooruNoticeKind.Info);
    }
    private void StopRenderedBulk(bool pageOnly)
    {
        if (_renderedBulkOperationId is { } operationId) CancelCurrentBulk(pageOnly, operationId);
    }

    private void RenderStopButton(Button button, bool visible, string label, string? command = null)
    {
        bool hadFocus = button.IsFocused;
        button.IsVisible = visible;
        button.IsEnabled = visible;
        if (visible)
        {
            button.Content = label;
            if (IconButtons.KeyOf(button) != "square") CommandBindings.ShowIconBeforeText(button, "square");
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, command is null ? label : AddSearchShortcut(label, command));
        }
        else if (hadFocus && !_searchOverflow.Focus())
            FocusSearchInput();
    }

    private bool CancelCurrentBulk(bool pageOnly, long? operationId = null)
    {
        if (!IsCurrentSearchSurface()) return false;
        BooruSearchView view = _model.Search.View;
        BooruBulkView bulk = _model.Search.Bulk;
        if (!bulk.IsRunning || bulk.TabId != SearchTabs.ActiveId || bulk.Scope != (view.ProviderId, view.InstanceId)
            || bulk.PageOnly != pageOnly) return false;
        return _model.Search.CancelBulk(bulk.TabId, operationId ?? bulk.OperationId);
    }

}
