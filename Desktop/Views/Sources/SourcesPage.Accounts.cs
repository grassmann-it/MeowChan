using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan;

public partial class SourcesPage
{
    internal Func<string, string, BooruAccountScope?>? ResolveBooruAccountScope { get; set; }
    internal Action<BooruAccountScope>? OpenBooruAccount { get; set; }

    private void RenderSourceAccount(SourceListRow row)
    {
        var hint = this.FindControl<TextBlock>("SourceAccountHint")!;
        var manage = this.FindControl<Button>("SourceAccountButton")!;
        hint.IsVisible = row.AccountAccess is BooruAccountAccess.Required or BooruAccountAccess.Optional;
        var scope = row.Plugin?.PluginId is { } owner ? ResolveBooruAccountScope?.Invoke(owner, row.Id) : null;
        if (hint.IsVisible)
        {
            hint.Text = Texts.T(row.AccountAccess == BooruAccountAccess.Required ? "booru.accounts.required" : "booru.accounts.optional", row.Name);
            if (scope == null) hint.Text += "\n" + Texts.T("plugins.list.accountActivate");
        }
        manage.IsVisible = hint.IsVisible && scope != null && OpenBooruAccount != null;
        bool manageEnabled = !IsBusy && _available;
        manage.IsEnabled = manageEnabled;
        manage.Content = Texts.T("plugins.list.accountManage");
        CommandBindings.EnsureIconBeforeText(manage, CommandCatalog.Get("navigation.settings").Icon);
        string manageName = Texts.T("plugins.list.accountFor", row.Name);
        string manageTip = manageEnabled
            ? manageName
            : manageName + "\n" + Texts.T(IsBusy ? "menu.unavailable.busy" : "menu.unavailable.target");
        ToolTip.SetShowOnDisabled(manage, true);
        ToolTip.SetTip(manage, manageTip);
        AutomationProperties.SetName(manage, manageName);
        AutomationProperties.SetHelpText(manage, manageTip);
    }

    private void OnSourceAccountClick(object? sender, RoutedEventArgs e)
    {
        if (!IsBusy && _available && Selected is { Plugin.PluginId: { } owner } row
            && ResolveBooruAccountScope?.Invoke(owner, row.Id) is { } scope) OpenBooruAccount?.Invoke(scope);
    }
}
