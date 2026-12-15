using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginSdk;

namespace MeowChan;

public partial class PluginsPage
{
    private PluginSelectionList PluginList => C<PluginSelectionList>("PluginCards");
    private PluginSelectionList? _sourceList;
    private PluginSelectionList ActiveList => Filter == SourcesPluginsFilter.Sources && _sourceList != null ? _sourceList : PluginList;
    private List<PluginListRow>? _pluginRows;
    private string? _selectionGroup;
    private readonly Dictionary<SourcesPluginsFilter, string> _listSelection = new();
    private readonly HashSet<string> _bulkMarks = new(StringComparer.Ordinal);
    private bool _bulkMode;
    private bool _localizingList;

    private void InitializeLists()
    {
        PluginList.Opened += row =>
        {
            Select(EntryKeyForRow(row));
            FocusPluginHeading();
        };
        PluginList.AddHandler(KeyDownEvent, (_, e) => TryHandlePluginActionKeyDown(e), RoutingStrategies.Tunnel);
        ConfigureList(PluginList);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            KeyModifiers primary = ShortcutService.Current.Platform == ShortcutPlatform.MacOS
                ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Handled || ShortcutService.IsCapturing || !CanUseLists() || e.Key != Key.F || e.KeyModifiers != primary) return;
            if (!C<Grid>("PluginListTools").IsEffectivelyVisible)
            {
                if (CurrentDraft?.HasDiscardableChanges == true && C<Border>("PluginDetailCard").IsEffectivelyVisible) return;
                TryNavigateBack();
                _restoreSourceList?.Invoke();
            }
            var search = C<TextBox>("PluginListSearch");
            search.Focus(); search.SelectAll();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        foreach (string part in new[] { "PluginListSearch", "PluginCategory", "PluginListFilter", "PluginListReset", "PluginListSelect", "PluginListMatch", "PluginListEnable", "PluginListDisable" })
            AutomationProperties.SetAutomationId(C<Control>(part), part);
    }

    private Action? _restoreSourceList;

    internal void AttachSourceList(PluginSelectionList list, Action restore)
    {
        _sourceList = list;
        _restoreSourceList = restore;
        ConfigureList(list);
        list.AttachTypeAhead();
    }

    private void ConfigureList(PluginSelectionList list)
    {
        list.CanInteract = CanUseLists;
        list.RowClearing += item =>
        {
            if (ReferenceEquals(PluginActionMenu?.PlacementTarget, item)) ClosePluginActionMenu();
        };
        list.RepairRequested += row =>
        {
            if (list == _sourceList)
            {
                if (ResolveSourcePlugin?.Invoke(row.Id) is not { } entry) return;
                OpenSourceWatches?.Invoke(row.Id);
                SelectSourcePlugin(RepresentativeOrSelf(entry).Key);
                ReviewSourceRepair();
            }
            else
            {
                Select(row.Target);
                OnPluginReviewRepairClick(C<Button>("PluginReviewRepair"), new RoutedEventArgs());
            }
        };
        list.ToggleRequested += (row, origin) => OpenActions.Start(() => ToggleListRowAsync(list, row, origin), "plugins.list.toggle");
        list.MarkRequested += row =>
        {
            if (!_bulkMarks.Add(row.Id)) _bulkMarks.Remove(row.Id);
            ProjectActiveList();
        };
    }

    private bool _sourceListHidden;

    internal void SetSourceListHidden(bool hidden)
    {
        _sourceListHidden = hidden;
        FitListTools();
        FitHeaderActions();
    }

    private void FitListTools()
    {
        bool sourceOverview = Filter == SourcesPluginsFilter.Sources && _sourceList != null && !ShowingSourcePluginDetails;
        bool singlePaneDetail = sourceOverview ? _sourceListHidden : _narrow && _showDetails;
        C<Grid>("PluginListTools").IsVisible = !singlePaneDetail;
        C<DockPanel>("PluginBulkActions").IsVisible = !singlePaneDetail && _bulkMode && ActiveList.Matches.Any(row => row.Marked);
    }

    private bool CanUseLists() => !_ended && !_busy && !_sourceOperationBusy && !IsDiscardConfirmationOpen;

    private void UpdateListInteraction()
    {
        bool ready = CanUseLists();
        C<Grid>("PluginListTools").IsEnabled = ready;
        C<DockPanel>("PluginBulkActions").IsEnabled = ready;
        PluginList.IsEnabled = ready;
        if (_sourceList != null) _sourceList.IsEnabled = ready;
    }

    private bool IsFocusInPluginDetail() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused
        && focused.GetSelfAndVisualAncestors().Contains(C<Border>("PluginDetailCard"));

    private string EntryKeyForRow(PluginListRow row) => CardKey(_selectedKey) == row.Id ? _selectedKey! : row.Target;

    private void LocalizeListTools()
    {
        _localizingList = true;
        try
        {
            var search = C<TextBox>("PluginListSearch");
            search.PlaceholderText = Texts.T(ActiveList == _sourceList ? "plugins.list.searchSources" : "plugins.list.search");
            AutomationProperties.SetName(search, search.PlaceholderText);
            var filter = C<ComboBox>("PluginListFilter");
            int selected = Math.Max(0, filter.SelectedIndex);
            filter.ItemsSource = Enum.GetValues<PluginListFilter>().Select(value => Texts.T("plugins.list.filter." + value)).ToArray();
            filter.SelectedIndex = selected;
            AutomationProperties.SetName(filter, Texts.T("plugins.list.status"));
            if (_sourceList != null) AutomationProperties.SetName(_sourceList, Texts.T("plugins.sources"));
            Button clear = C<Button>("PluginBulkClear");
            WorkspaceIcons.MakeSquare(clear, WorkspaceIcons.Close, Texts.T("media.selection.clear"), Texts.T("media.selection.clear"));
            C<Expander>("PluginSettingsExpander").Header = Texts.T("plugins.list.settings");
            RenderInventory();
        }
        finally { _localizingList = false; }
    }

    private void RenderList()
    {
        if (ActiveList == PluginList && _pluginRows is null)
        {
            _pluginRows = _groups.Where(group => group.Any(Included))
                .Select(group => CreatePluginRow(Representative(group))).OrderBy(row => row.Name, StringComparer.Create(Texts.Culture, ignoreCase: true))
                .ThenBy(row => row.Id, StringComparer.Ordinal).ToList();
            string? keep = _listSelection.GetValueOrDefault(Filter);
            if (keep != null && _entries.TryGetValue(keep, out var entry) && Included(entry)) _selectedKey = keep;
            else if (Selected == null || !Included(Selected)) _selectedKey = null;
        }
        ProjectActiveList();
        ApplyPaneVisibility();
        RefreshPluginActions();
    }

    private PluginListRow CreatePluginRow(PluginCatalogEntry entry)
    {
        var members = GroupMembers(entry).ToArray();
        var sites = members.Where(member => member.Description != null).SelectMany(member => member.Description!.Sources).ToArray();
        var group = PluginListRow.Classify(sites.Select(source => source.Capabilities), members.Any(member => member.Description?.Taggers?.Count > 0));
        var view = ListPresentation(entry);
        var (actionEntry, actionView, status, statusDetails, problem) = GroupActionStatus(entry);
        bool dirty = members.Any(member => _drafts.GetValueOrDefault(member.Key)?.HasDiscardableChanges == true);
        string[] warnings = view.SourceClassifications.SelectMany(classification => SourceWording.Badges(classification, true, false))
            .Where(badge => badge.Deviates && badge.Kind != SourceBadgeKind.Status)
            .OrderByDescending(badge => badge.Warning).Select(badge => badge.ChipText).Distinct().ToArray();
        string activation = Texts.T(view.Availability == PluginAvailability.Active ? "plugins.list.filter.Active" : "plugins.list.filter.Inactive");
        return new(GroupId(entry), actionEntry.Key, group, view.Name,
            string.Join(' ', members.SelectMany(member => new[] { member.Name, member.PluginId, member.Key, member.LoaderPath })
                .Concat(sites.SelectMany(source => new[] { source.Name, source.SourceId, source.BaseUri.AbsoluteUri }.Concat(source.HttpHosts.Select(host => host.Host))))),
            status ?? SourceWording.PluginRowStatusText(view.SourceClassifications),
            view.Availability == PluginAvailability.Active, problem, sites.Any(site => site.Account?.Access == BooruAccountAccess.Required),
            entry.Activation?.Enabled, !IsLiveInventoryReady ? RulesPluginsEarlyCatalog.T("plugins.early.savedWishStatus")
                : entry.Activation == null ? Texts.T("plugins.reason.noActivation") : null,
            Details: statusDetails ?? (warnings.Length > 0 ? string.Join(" · ", new[] { activation }.Concat(warnings)) : null),
            Warning: problem, Dirty: dirty, Repair: problem && actionView.NeedsRepairReview);
    }

    internal bool HasPluginInventory => _catalog != null;

    internal string? SourcePluginRowStatus(PluginCatalogEntry entry, out bool dirty, out bool repair, out string? details, out bool problem)
    {
        dirty = GroupMembers(entry).Any(member => _drafts.GetValueOrDefault(member.Key)?.HasDiscardableChanges == true);
        var (_, view, status, reason, needsAttention) = GroupActionStatus(entry);
        problem = needsAttention;
        details = reason;
        repair = problem && view.NeedsRepairReview;
        return status;
    }

    private void InvalidatePluginRows(IEnumerable<string> owners)
    {
        if (_pluginRows is null) return;
        var ids = owners.Select(owner => "plugin:" + owner).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < _pluginRows.Count; i++)
            if (ids.Contains(_pluginRows[i].Id) && _entries.TryGetValue(_pluginRows[i].Target, out var entry)) _pluginRows[i] = CreatePluginRow(entry);
    }

    private void RefreshDraftListMarkers()
    {
        if (Selected is not { } entry) return;
        if (entry.PluginId is { } owner)
        {
            var previous = _pluginRows?.FirstOrDefault(row => row.Id == GroupId(entry));
            bool dirty = GroupMembers(entry).Any(member => _drafts.GetValueOrDefault(member.Key)?.HasDiscardableChanges == true);
            if (previous != null && previous.Dirty != dirty) InvalidatePluginRows([owner]);
        }
        ProjectActiveList();
        RowStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private IReadOnlyList<PluginListRow> _sourceRows = Array.Empty<PluginListRow>();
    internal event EventHandler? SourceListProjected;
    internal void PresentSourceRows(IReadOnlyList<PluginListRow> rows)
    {
        _sourceRows = rows;
        if (ActiveList == _sourceList) ProjectActiveList();
    }

    private PluginListFilter ListFilter => (PluginListFilter)Math.Max(0, C<ComboBox>("PluginListFilter").SelectedIndex);
    private string Query => C<TextBox>("PluginListSearch").Text?.Trim() ?? string.Empty;
    private bool ListIsFiltered => Query.Length > 0 || ListFilter != Desktop.Plugins.PluginListFilter.All;
    private bool ListResetAvailable => ListIsFiltered && !C<WorkspaceEmptyState>("PluginsEmptyState").IsVisible;

    private void ProjectActiveList()
    {
        if (_localizingList) return;
        var list = ActiveList;
        var search = C<SearchBox>("PluginListSearch");
        search.PlaceholderText = Texts.T(list == _sourceList ? "plugins.list.searchSources" : "plugins.list.search");
        AutomationProperties.SetName(search, search.PlaceholderText);
        IReadOnlyList<PluginListRow> rows = list == PluginList ? _pluginRows ?? (IReadOnlyList<PluginListRow>)Array.Empty<PluginListRow>() : _sourceRows;
        string query = Query;
        PluginListFilter filter = ListFilter;
        bool filtered = ListIsFiltered;
        var matches = rows.Where(row => row.Matches(query, filter))
            .Select(row => row with { Marked = _bulkMode && _bulkMarks.Contains(row.Id), ShowMark = _bulkMode }).ToArray();
        list.Present(matches, filtered);
        string? count = rows.Count > 0 ? Texts.T("plugins.list.results", matches.Length, rows.Count) : null;
        search.ResultText = filtered && matches.Length > 0 ? count : null;
        ToolTip.SetTip(search, count);
        AutomationProperties.SetHelpText(search, count);
        FitListTools();
        bool waitingForPlugins = !IsLiveInventoryReady && _catalog == null;
        C<TextBlock>("PluginsEmpty").Text = waitingForPlugins
            ? RulesPluginsEarlyCatalog.T("plugins.early.loading")
            : Texts.T(filtered ? "diagnostics.noMatch" : _catalog?.Entries.Count == 0 ? "plugins.noPlugins" : Filter switch
            { SourcesPluginsFilter.Sources => "plugins.emptySources", SourcesPluginsFilter.ImageFilters => "plugins.emptyFilters", _ => "plugins.empty" });
        bool empty = list == PluginList && (_catalog != null || waitingForPlugins) && matches.Length == 0;
        WorkspaceEmptyState emptyState = C<WorkspaceEmptyState>("PluginsEmptyState");
        emptyState.IsVisible = empty;
        if (empty)
        {
            emptyState.Title = waitingForPlugins
                ? RulesPluginsEarlyCatalog.T("plugins.early.loading")
                : Texts.T(filtered ? "emptyState.filtered.title" : "emptyState.plugins.title");
            emptyState.RefreshAutomation();
        }
        PluginList.IsVisible = !empty;
        UpdateListEmptySpan();
        C<Button>("PluginsEmptyAdd").IsVisible = !filtered && !waitingForPlugins;
        SetLabel("PluginsEmptyReset", "plugins.list.reset", "media.filter.reset-all", filtered);
        SetLabel("PluginListReset", "plugins.list.reset", "media.filter.reset-all");
        string selectionCommand = _bulkMode ? "plugins.list.done" : "plugins.list.selection";
        SetLabel("PluginListSelect", selectionCommand, selectionCommand);
        SetLabel("PluginListMatch", "plugins.list.selectMatches", "selection.select-all");
        PluginListRow[] marked = matches.Where(row => row.Marked).ToArray();
        int canEnable = marked.Count(row => ListChangeBlockReason(list, row, true, ListActionEntry(list, row)) == null);
        int canDisable = marked.Count(row => ListChangeBlockReason(list, row, false, ListActionEntry(list, row)) == null);
        SetLabel("PluginListEnable", "plugins.list.enable", "plugins.enable", canEnable > 0, canEnable);
        SetLabel("PluginListDisable", "plugins.list.disable", "plugins.disable", canDisable > 0, canDisable);
        C<TextBlock>("PluginBulkCount").Text = Texts.Count("media.selection.count", marked.Length);
        FitHeaderActions();
        if (list == _sourceList) SourceListProjected?.Invoke(this, EventArgs.Empty);
        return;

        void SetLabel(string name, string key, string command, bool? visible = null, params object?[] args)
        {
            Button button = C<Button>(name);
            string label = Texts.T(key, args);
            button.Content = label;
            string icon = CommandCatalog.Get(command).Icon;
            if (IconButtons.KeyOf(button) != icon) CommandBindings.ShowIconBeforeText(button, icon);
            AutomationProperties.SetName(button, label);
            if (visible is { } show) button.IsVisible = show;
        }
    }

    private void UpdateListEmptySpan()
    {
        Grid list = C<Grid>("PluginListPane");
        bool empty = C<WorkspaceEmptyState>("PluginsEmptyState").IsVisible;
        bool detailVisible = C<Border>("PluginDetailCard").IsVisible;
        bool spanAll = list.IsVisible && empty && !_narrow && !detailVisible;
        Grid.SetColumnSpan(list, spanAll ? 2 : 1);
        bool showOverview = list.IsVisible && !empty && !_narrow && !detailVisible && _catalog != null;
        C<Border>("PluginOverviewPanel").IsVisible = showOverview;
        if (showOverview) RenderPluginOverviewWorkers();
        ApplyPluginSplitLayout();
    }

    private void OnListSearchChanged(object? sender, TextChangedEventArgs e)
    {
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
        ProjectActiveList();
    }

    private void OnListFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
        ProjectActiveList();
    }
    private void OnListReset(object? sender, RoutedEventArgs e)
    {
        ResetListFilters();
        C<TextBox>("PluginListSearch").Focus();
    }
    internal void ResetListFilters()
    {
        C<TextBox>("PluginListSearch").Text = string.Empty;
        C<ComboBox>("PluginListFilter").SelectedIndex = 0;
        ProjectActiveList();
    }
    private void OnListSelectMode(object? sender, RoutedEventArgs e)
    {
        _bulkMode = !_bulkMode;
        if (!_bulkMode) _bulkMarks.Clear();
        ProjectActiveList();
    }
    private void OnListClearSelection(object? sender, RoutedEventArgs e)
    {
        if (!CanUseLists()) return;
        _bulkMarks.Clear();
        ProjectActiveList();
        if (!C<Button>("PluginListMatch").Focus()) FocusListOrFilter();
    }

    private void OnListSelectMatches(object? sender, RoutedEventArgs e)
    {
        _bulkMarks.UnionWith(ActiveList.Matches.Select(row => row.Id));
        ProjectActiveList();
    }
}
