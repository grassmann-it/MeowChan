using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using Serilog;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private readonly Button _searchHistory = new() { Name = "BooruSearchHistory", IsVisible = false, Classes = { "icon-square" } };
    private readonly Button _pinnedSearchTags = new() { Name = "BooruPinnedSearchTags", IsVisible = false, Classes = { "icon-square" } };
    private readonly MenuItem _searchHistoryItem = new() { Name = "BooruSearchHistoryOverflow" };
    private readonly MenuItem _pinnedSearchTagsItem = new() { Name = "BooruPinnedSearchTagsOverflow" };
    private BooruSearchMemoryStore? _searchMemory;
    private BooruSearchMemoryDialog? _searchMemoryDialog;

    internal void AttachSearchMemory(BooruSearchMemoryStore store)
    {
        _searchMemory = store;
        InvalidateNewTabSearchMemory(refreshPinnedSources: true);
        _model.Search.RememberSearch = async (scope, query) =>
        {
            try
            {
                await store.RememberAsync(scope, query).ConfigureAwait(false);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_closed) return;
                    InvalidateNewTabSearchMemory();
                    if (_newTabState.IsVisible) RefreshNewTabChips(_model.Search.View);
                });
            }
            catch (Exception error) when (BooruSearchMemoryStore.IsStoreError(error))
            {
                Log.Warning("Could not remember a local Booru search");
            }
        };
        OnModelChanged();
    }

    private bool SearchMemoryIsPrivate => _model.Search.SearchMemoryIsPrivate?.Invoke() == true;

    private void BuildSearchMemoryActions()
    {
        Setup(_searchHistory, _searchHistoryItem, "rotate-ccw", pins: false);
        Setup(_pinnedSearchTags, _pinnedSearchTagsItem, "tag", pins: true);

        void Setup(Button button, MenuItem item, string icon, bool pins)
        {
            AutomationProperties.SetAutomationId(button, button.Name);
            IconButtons.Record(button, icon);
            button.Content = CommandBindings.ButtonIcon(icon, 16, byKey: true);
            item.Icon = CommandBindings.IconFromKey(icon, deferMask: true);
            SearchAction.ConnectItem(button, item);
            button.Click += (_, _) => OpenActions.Start(() => OpenSearchMemoryAsync(pins, button),
                pins ? "booru.search.pinned-tags" : "booru.search.history");
        }
    }

    private void RenderSearchMemoryActions(BooruSearchView view)
    {
        bool visible = _searchMemory is not null && !SearchMemoryIsPrivate && _model.Sources.Any(source =>
            source.Search.ProviderId == view.ProviderId && source.Search.InstanceId == view.InstanceId);
        if (!visible)
        {
            _searchHistoryItem.IsVisible = _pinnedSearchTagsItem.IsVisible = false;
            _searchMemoryDialog?.Close();
        }
        Render(_searchHistory, _searchHistoryItem, "booru.searchMemory.history", visible);
        Render(_pinnedSearchTags, _pinnedSearchTagsItem, "booru.searchMemory.pins", visible);

        static void Render(Button button, MenuItem item, string key, bool visible)
        {
            string label = Texts.T(key);
            button.IsVisible = visible;
            item.Header = label;
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetName(item, label);
            ToolTip.SetTip(button, label);
        }
    }

    private async Task OpenSearchMemoryAsync(bool pins, Button origin)
    {
        if (_closed || SearchMemoryIsPrivate || _searchMemory is not { } store || _searchMemoryDialog is not null
            || !IsSearchItem(_tabs.SelectedItem) || TopLevel.GetTopLevel(this) is not Window owner) return;
        BooruSearchView view = _model.Search.View;
        BooruSearchMemoryScope scope = new(view.ProviderId, view.InstanceId);
        if (!_model.Sources.Any(source => source.Search.ProviderId == scope.Source && source.Search.InstanceId == scope.Instance)) return;
        int? tab = SearchTabs.ActiveId;
        bool Current() => !_closed && !SearchMemoryIsPrivate && IsSearchItem(_tabs.SelectedItem) && SearchTabs.ActiveId == tab
            && _model.Search.View is { } current && current.ProviderId == scope.Source && current.InstanceId == scope.Instance;
        var profile = _model.Search.ProfileFor(view);
        bool Valid(string entry) => pins ? BooruSourceTagSearch.Plan([entry], scope.Source, profile).IsValid
            : BooruInput.Parse(BooruInputMode.Tags, entry, scope.Source, profile) is { Kind: BooruInputKind.Tags, Canonical: { } canonical }
                && canonical == entry;
        string? text = pins && view.Parsed is { Kind: BooruInputKind.Tags, Canonical: { } query } && Valid(query) ? query : null;
        var dialog = new BooruSearchMemoryDialog(store, scope, view.ProviderName, pins, Valid,
            () => Current() && (!pins || _model.Search.View is { Mode: BooruInputMode.Tags, Parsed.Kind: not BooruInputKind.Post }), text);
        _searchMemoryDialog = dialog;
        try
        {
            string? use = await dialog.ShowDialog<string?>(owner);
            if (!Current()) return;
            if (use is not null && Valid(use))
            {
                if (pins) AddTagToSearch(use);
                else ShowQuery(use);
                FocusSearchInput();
            }
            else if (!origin.IsEffectivelyVisible || !origin.Focus())
            {
                if (!_searchOverflow.IsEffectivelyVisible || !_searchOverflow.Focus()) FocusSearchInput();
            }
        }
        finally
        {
            _searchMemoryDialog = null;
            InvalidateNewTabSearchMemory(refreshPinnedSources: true);
            if (!_closed && _newTabState.IsVisible) Render(force: false);
        }
    }

    private bool CanPinSearchMemoryTag(string tag, BooruSearchMemoryScope scope)
    {
        if (_searchMemory is null || SearchMemoryIsPrivate || string.IsNullOrWhiteSpace(tag)) return false;
        if (_model.Sources.FirstOrDefault(source =>
            source.Search.ProviderId == scope.Source && source.Search.InstanceId == scope.Instance) is not { } source)
            return false;
        string trimmed = tag.Trim();
        return trimmed.Length > 0 && trimmed[0] != '-' && !trimmed.Contains(':') && !trimmed.Contains(' ')
            && BooruSearchMemoryStore.IsHistoryQuery(scope.Source, trimmed)
            && BooruSourceTagSearch.Plan([trimmed], scope.Source, source.Source?.BooruProfile).IsValid;
    }

    private async Task PinTagFromMenuAsync(string tag, BooruSearchMemoryScope scope, ResultLinkScope? linkScope)
    {
        if (_closed || SearchMemoryIsPrivate || _searchMemory is not { } store || string.IsNullOrWhiteSpace(tag)) return;
        string trimmed = tag.Trim();
        if (!CanPinSearchMemoryTag(trimmed, scope) || !TryBeginLinkAction(out long revision)) return;
        try
        {
            await store.PinAsync(scope, trimmed);
            if (_closed || SearchMemoryIsPrivate) return;
            InvalidateNewTabSearchMemory(refreshPinnedSources: true);
            SetLinkNote(("booru.searchMemory.pinned", trimmed, false), revision, linkScope);
        }
        catch (BooruPinnedTagLimitException limit)
        {
            if (_closed || SearchMemoryIsPrivate) return;
            SetLinkNote((limit.Scopes ? "booru.searchMemory.pinScopeLimit" : "booru.searchMemory.pinLimit",
                limit.Limit.ToString(Texts.Culture), true), revision, linkScope);
        }
        catch (Exception error) when (BooruSearchMemoryStore.IsStoreError(error) || error is ArgumentException)
        {
            if (_closed || SearchMemoryIsPrivate) return;
            SetLinkNote(("booru.searchMemory.failed", string.Empty, true), revision, linkScope);
        }
    }

    // ---- the new tab: "{Source} durchsuchen", an example, the source grid and up to eight search chips (N1) --------------------

    private const int NewTabChipLimit = 8;
    private WorkspaceEmptyState _newTabState = null!;
    private readonly WrapPanel _newTabChips = new()
    {
        Name = "BooruNewTabChips", ItemSpacing = WorkspaceMetrics.Space4, LineSpacing = WorkspaceMetrics.Space4,
        HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 520
    };
    private (BooruSearchMemoryScope Scope, bool Private, BooruSearchMemoryStore Store, string Language)? _newTabChipScope;
    private long _newTabChipRevision;

    private Control BuildNewTabState()
    {
        _newTabState = WorkspaceEmptyState.Create("BooruNewTabState", string.Empty, BuildNewTabContent());
        _newTabState.MaxWidth = 860;
        _newTabState.ScrollsWhenTall = true;
        _newTabState.IsVisible = false;
        AutomationProperties.SetAutomationId(_newTabChips, _newTabChips.Name);
        return _newTabState;
    }

    /// <summary>Shows the new tab's state for an idle tag search that has not run yet; false when another state applies.</summary>
    private bool RenderNewTabState(BooruSearchView view, bool otherState)
    {
        bool show = !otherState && !IsWatchersTabSelected && view.Status == BooruSearchStatus.Idle && view.Mode == BooruInputMode.Tags
            && view.ExecutedQuery is null && view.ExecutedPostId is null && !BooruText.SearchShowsRepair(view, _repair);
        _newTabState.IsVisible = show;
        if (!show) return false;
        string example = view.ProviderId == DerpibooruRules.SourceId ? "safe, pony" : "cat blue_eyes";
        _newTabState.Show(Texts.T("booru.empty.newTab.example", example), _newTabContent, Texts.T("booru.empty.newTab.title", view.ProviderName));
        RenderNewTabSources(view);
        RefreshNewTabChips(view);
        return true;
    }

    /// <summary>
    /// Pinned searches first, then the history, up to eight; with search memory private only the pinned ones. Read once per scope off the
    /// dispatcher (the store's own queue) and kept until the scope, language or privacy changes.
    /// </summary>
    private void RefreshNewTabChips(BooruSearchView view)
    {
        if (_searchMemory is not { } store)
        {
            _newTabChips.Children.Clear();
            UpdateNewTabMemoryVisibility();
            return;
        }
        BooruSearchMemoryScope scope = new(view.ProviderId, view.InstanceId);
        var key = (scope, SearchMemoryIsPrivate, store, Texts.Language);
        if (_newTabChipScope == key) return;
        _newTabChipScope = key;
        long revision = ++_newTabChipRevision;
        bool historyAllowed = !key.Item2;
        OpenActions.Start(async () =>
        {
            string[] pins = [], history = [];
            try
            {
                pins = await store.ReadAsync(scope, pins: true);
                if (historyAllowed) history = await store.ReadAsync(scope, pins: false);
            }
            catch (Exception error) when (BooruSearchMemoryStore.IsStoreError(error)) { Log.Warning("Could not read the local Booru search chips"); }
            Dispatcher.UIThread.Post(() =>
            {
                if (_closed || revision != _newTabChipRevision) return;
                ShowNewTabChips(pins, history);
            });
        }, "booru.newTab.chips");
    }

    private void ShowNewTabChips(string[] pins, string[] history)
    {
        _newTabChips.Children.Clear();
        HashSet<string> seen = new(StringComparer.Ordinal);
        int index = 0;
        foreach ((string entry, bool pin) in pins.Select(entry => (entry, true)).Concat(history.Select(entry => (entry, false))))
        {
            if (index >= NewTabChipLimit) break;
            if (string.IsNullOrWhiteSpace(entry) || !seen.Add(entry)) continue;
            Button chip = new() { Name = "BooruNewTabChip:" + index++, Content = new TextBlock { Text = entry }, Classes = { "subtle" } };
            AutomationProperties.SetAutomationId(chip, chip.Name);
            ToolTip.SetTip(chip, Texts.T(pin ? "booru.searchMemory.pins" : "booru.searchMemory.history"));
            // A pinned tag joins the draft; a remembered search becomes the draft. Nothing is requested until Search.
            chip.Click += (_, _) =>
            {
                if (_closed || !IsCurrentSearchSurface()) return;
                if (pin) AddTagToSearch(entry);
                else ShowQuery(entry);
                FocusSearchInput();
            };
            chip.KeyDown += (_, e) => OnSourceGridKeyDown(_newTabChips, chip, e);
            _newTabChips.Children.Add(chip);
        }
        UpdateNewTabMemoryVisibility();
    }

    internal IReadOnlyList<string> NewTabChipsForTests => _newTabChips.Children.OfType<Button>()
        .Select(chip => (chip.Content as TextBlock)?.Text ?? "").ToArray();

    private void CloseSearchMemory()
    {
        _model.Search.RememberSearch = null;
        _model.Search.SearchMemoryIsPrivate = null;
        _newTabPinnedStore = null;
        _newTabPinnedLoaded = false;
        _newTabPinnedScopes.Clear();
        _searchMemoryDialog?.Close();
    }
}
