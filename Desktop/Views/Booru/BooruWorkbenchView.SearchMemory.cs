using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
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
        _model.Search.RememberSearch = async (scope, query) =>
        {
            try { await store.RememberAsync(scope, query).ConfigureAwait(false); }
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
        finally { _searchMemoryDialog = null; }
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

    private void CloseSearchMemory()
    {
        _model.Search.RememberSearch = null;
        _model.Search.SearchMemoryIsPrivate = null;
        _searchMemoryDialog?.Close();
    }
}
