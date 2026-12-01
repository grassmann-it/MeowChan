using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.PluginHost.Secrets;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private Func<IReadOnlyList<BooruAccountManagement>>? _booruAccountSource;
    private BooruAccountBinding? _localBooruAccounts;
    private BooruAccountsPanel? _booruAccountsPanel;

    public string BooruAccountsLabel => Texts.T("booru.accounts.title");

    internal void SetBooruAccountsSource(Func<IReadOnlyList<BooruAccountManagement>> source, BooruAccountBinding? accounts)
    {
        _booruAccountSource = source;
        _localBooruAccounts = accounts;
        RefreshSectionNavigation();
    }

    internal void RefreshVisibleBooruAccounts()
    {
        if (_selectedCategoryId == "settings.booru-accounts") RefreshBooruAccounts();
    }

    private void RefreshBooruAccounts()
    {
        if (_booruAccountSource is null || _isClosed) return;
        if (_booruAccountsPanel is null)
        {
            _booruAccountsPanel = new BooruAccountsPanel(_localBooruAccounts);
            BooruAccountsHost.Content = _booruAccountsPanel;
        }
        _booruAccountsPanel.ShowSources(_booruAccountSource());
        ShowDanbooruUserAgentSettings();
    }

    internal void RevealBooruAccount(BooruAccountScope scope)
    {
        if (_isClosed || _booruAccountSource?.Invoke().Any(entry => entry.Scope == scope) != true) return;
        SelectCategory("settings.booru-accounts");
        _booruAccountsPanel?.FocusSource(scope);
    }

    private void EndBooruAccounts()
    {
        _booruAccountsPanel?.Dispose();
        _danbooruUserAgentPanel?.Dispose();
    }
}
