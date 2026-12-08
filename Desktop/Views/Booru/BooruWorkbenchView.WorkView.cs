using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    private readonly Button _more = new() { Name = "BooruMore", IsVisible = false };
    private readonly Button _contentRules = new() { Name = "BooruContentSettings", IsVisible = false };
    private readonly List<Button> _resultWorkViewButtons = new();
    private readonly List<ResultActions> _resultActions = new();
    private readonly List<Button> _watcherWorkViewActions = new();
    private WorkView _workView = WorkView.Advanced;
    private bool _workViewRegistered;
    private ContextMenuHost _pageMenu = null!;
    private bool _catalogUsageRevealed;
    private bool _catalogUsageOnHeader;

    internal WorkView CurrentWorkView => _workView;

    /// <summary>Applies a window work view; changing it closes the affected menus and the local catalog disclosure.</summary>
    internal void ApplyWorkView(WorkView view, bool viewChanged)
    {
        if (_closed) return;
        bool changed = viewChanged || view != _workView;
        _workView = view;
        if (changed)
        {
            _catalogUsageRevealed = false;
            DismissActionMenus();
        }
        RefreshWorkViewPresentation();
    }

    private void RegisterWorkViewIds()
    {
        WorkViewElement.SetId(_input, "booru.search.input");
        WorkViewElement.SetId(_mode, "booru.search.mode");
        WorkViewElement.SetId(_submit, "booru.search.submit");
        WorkViewElement.SetId(_cancel, "booru.search.cancel");
        WorkViewElement.SetId(_statusHost, "booru.search.status");
        WorkViewElement.SetId(_results, "booru.results");
        WorkViewElement.SetId(_watchers, "booru.watchers.list");
        WorkViewElement.SetId(_noticeHost, "booru.notice");
        AutomationProperties.SetAutomationId(_storageHost, CatalogStorageName);
        WorkViewElement.SetId(_storageHost, "booru.catalog.usage");
        PopupToggle.Prepare(_more);
        _more.Focusable = true;
        _pageMenu = new ContextMenuHost(_more, () => _catalogUsageOnHeader ? null : BuildPageMenu(),
            toggle: true, placement: PlacementMode.BottomEdgeAlignedRight);
        _more.Click += (_, _) =>
        {
            if (_catalogUsageOnHeader) ToggleCatalogUsage();
            else _pageMenu.Activate();
        };
        AutomationProperties.SetAutomationId(_contentRules, _contentRules.Name);
        _contentRules.Click += (_, _) =>
        {
            if (_contentRules.IsEffectivelyVisible && _contentRules.IsEffectivelyEnabled) OpenContentRules();
        };
        _workViewRegistered = true;
    }

    private ContextMenuBuilder? BuildPageMenu()
    {
        if (_closed) return null;
        object? tab = _tabs.SelectedItem;
        BooruWorkspaceContent? content = _model.Services.Content;
        BooruContentProfileSnapshot? snapshot = content?.Snapshot;
        bool Current() => !_closed && IsEffectivelyVisible && Header.IsEffectivelyEnabled
            && ReferenceEquals(tab, _tabs.SelectedItem) && ReferenceEquals(snapshot, _model.Services.Content?.Snapshot);
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(AutomationProperties.GetName(_more) ?? TitleText);
        if (IsSearchItem(tab) && _renderedSearchAccount is { } account)
        {
            bool AccountCurrent() => Current() && ReferenceEquals(account.View, _model.Search.View)
                && ResolveSearchAccount?.Invoke(account.View) == account.Scope;
            // The account handler's routing guard expects the popup to have closed.
            menu.Command("navigation.settings", () => Dispatcher.UIThread.Post(() =>
            {
                if (AccountCurrent()) RequestSearchAccount();
            }, DispatcherPriority.Input), label: Texts.T("plugins.list.accountFor", account.View.ProviderName),
                showShortcut: false, availableWhen: AccountCurrent);
        }
        AddContentProfilesToMenu(menu, Current);
        if (CanToggleCatalogUsage())
            menu.Check("booru.catalog.usage", Texts.T("budgets.booruCatalog"), _catalogUsageRevealed,
                () => { if (Current() && CanToggleCatalogUsage()) ToggleCatalogUsage(); }, icon: "info");
        return menu;
    }

    private void OpenContentRules()
    {
        if (!_closed && _model.Services.Content is not null) EditContent?.Invoke();
    }

    private bool CanToggleCatalogUsage() => IsWatchersTabSelected && WorkViewElement.GetStateVisible(_storageHost)
        && WorkViewPolicy.Resolve("booru.catalog.usage", _workView) == Presence.Overflow;

    private void RefreshWorkViewPresentation()
    {
        if (!_workViewRegistered || _closed) return;

        WorkViewGate.Apply(_input, _workView);
        bool searching = _model.Search.View.IsBusy;
        bool returnFocus = searching ? _submit.IsFocused : _cancel.IsFocused;
        WorkViewGate.Apply(_submit, _workView, stateVisible: !searching);
        WorkViewGate.Apply(_cancel, _workView, stateVisible: searching);
        if (returnFocus && IsSearchItem(_tabs.SelectedItem) && !(searching ? _cancel : _submit).Focus())
            FocusSearchInput();
        WorkViewGate.Apply(_statusHost, _workView, WorkViewElement.GetStateVisible(_statusHost));
        WorkViewGate.Apply(_results, _workView);
        WorkViewGate.Apply(_watchers, _workView);
        WorkViewGate.Apply(_noticeHost, _workView, WorkViewElement.GetStateVisible(_noticeHost));
        WorkViewGate.Apply(_storageHost, _workView, WorkViewElement.GetStateVisible(_storageHost), _catalogUsageRevealed);

        foreach (Button button in _resultWorkViewButtons.Concat(_watcherWorkViewActions))
            WorkViewGate.Apply(button, _workView, WorkViewElement.GetStateVisible(button));

        _refreshSidebarActions?.Invoke();
        _contentRules.IsVisible = _model.Services.Content is not null && EditContent is not null;
        IconButtons.Apply(_contentRules, "shield", Texts.T("booru.content.title"));
        ContextMenuEntry[] actions = BuildPageMenu()?.ToModel().Entries
            .Where(entry => entry.Invoke != null || entry.Children is { Count: > 0 }).ToArray() ?? [];
        _more.IsVisible = actions.Length > 0;
        bool wasDirect = _catalogUsageOnHeader;
        _catalogUsageOnHeader = actions is [{ Id: "booru.catalog.usage" }];
        if (_catalogUsageOnHeader)
        {
            _pageMenu.Close();
            WorkViewMoreSurface.ApplyActionIcon(_more, "info", actions[0].Label);
            AutomationProperties.SetItemStatus(_more, Texts.T(_catalogUsageRevealed ? "shortcuts.group.expanded" : "shortcuts.group.collapsed"));
        }
        else
        {
            WorkViewMoreSurface.Apply(_more, ActionToolBar.OverflowAccessibleName(actions.Length));
            if (wasDirect) PopupToggle.Present(_more, false);
            if (actions.Length == 0) _pageMenu.Close();
        }
    }

    private void DismissActionMenus()
    {
        _searchOptionsTarget = null;
        _searchOverflow.Flyout?.Hide();
        _galleryMenuTarget = null;
        _galleryMenu?.Close();
        _selectionMenuTarget = null;
        _selectionMenu?.Close();
        _sidebarPostMenu?.Close();
        _pageMenu?.Close();
        CloseObjectMenus();
    }

    private void CloseObjectMenus()
    {
        foreach (Control card in ResultCards.Concat(_watchers.Children))
        {
            card.ContextMenu?.Close();
            foreach (Button button in card.GetVisualDescendants().OfType<Button>())
                button.ContextMenu?.Close();
        }
        _sidebarPictureMenu?.Close();
        _sidebarViewMenu?.Close();
    }

    private void ToggleCatalogUsage()
    {
        if (_closed || !WorkViewElement.GetStateVisible(_storageHost) || WorkViewPolicy.Resolve("booru.catalog.usage", _workView) != Presence.Overflow) return;
        _catalogUsageRevealed = !_catalogUsageRevealed;
        RefreshWorkViewPresentation();
        if (_catalogUsageRevealed) _storageHost.BringIntoView();
    }

    private void RegisterWorkViewAction(Button button, string id, ICollection<Button> owner)
    {
        WorkViewElement.SetId(button, id);
        owner.Add(button);
        WorkViewGate.Apply(button, _workView, WorkViewElement.GetStateVisible(button));
    }
}
