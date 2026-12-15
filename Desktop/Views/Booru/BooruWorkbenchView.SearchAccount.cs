using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Secrets;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    internal const string ManageSearchAccountName = "BooruManageSearchAccount";
    private readonly Button _manageSearchAccount = new()
    {
        Name = ManageSearchAccountName, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false
    };
    private (int? Tab, BooruSearchView View, BooruAccountScope Scope)? _renderedSearchAccount;

    internal Func<BooruSearchView, BooruAccountScope?>? ResolveSearchAccount { get; set; }
    internal Action<BooruAccountScope, Func<bool>>? OpenSearchAccount { get; set; }

    private void WireSearchAccount(Panel status)
    {
        AutomationProperties.SetAutomationId(_manageSearchAccount, ManageSearchAccountName);
        CommandBindings.EnsureIconBeforeText(_manageSearchAccount, CommandCatalog.Get("navigation.settings").Icon);
        _manageSearchAccount.Click += (_, _) => RequestSearchAccount();
        status.Children.Add(_manageSearchAccount);
    }

    private void RenderSearchAccount(BooruSearchView view)
    {
        _renderedSearchAccount = view.RequiresAccount && OpenSearchAccount is not null && ResolveSearchAccount?.Invoke(view) is { } scope
            ? (SearchTabs.ActiveId, view, scope) : null;
        _manageSearchAccount.IsVisible = _renderedSearchAccount is not null;
        if (_renderedSearchAccount is null) return;
        _manageSearchAccount.Content = Texts.T("plugins.list.accountManage");
        AutomationProperties.SetName(_manageSearchAccount, Texts.T("plugins.list.accountFor", view.ProviderName));
    }

    private void RequestSearchAccount()
    {
        if (_closed || !_manageSearchAccount.IsVisible || _renderedSearchAccount is not { } target
            || OpenSearchAccount is not { } open || !CommandRouter.IsRoutingContextActive(_manageSearchAccount, _manageSearchAccount)) return;

        // Check the rendered target again on click and after navigating, where the search page is no longer visible.
        bool StillRequested() => !_closed && SearchTabs.ActiveId == target.Tab && IsSearchItem(_tabs.SelectedItem)
            && ReferenceEquals(_model.Search.View, target.View) && ResolveSearchAccount?.Invoke(target.View) == target.Scope;
        if (StillRequested()) open(target.Scope, StillRequested);
    }
}
