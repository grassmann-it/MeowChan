using System;
using System.Collections.Generic;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private Func<IReadOnlyList<BooruAccountManagement>>? _booruAccountSource;
    private BooruAccountsPanel? _booruAccountsPanel;

    public string BooruAccountsLabel => Texts.T("booru.accounts.title");

    internal void SetBooruAccountsSource(Func<IReadOnlyList<BooruAccountManagement>> source)
    {
        _booruAccountSource = source;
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
            _booruAccountsPanel = new BooruAccountsPanel();
            BooruAccountsHost.Content = _booruAccountsPanel;
        }
        _booruAccountsPanel.ShowSources(_booruAccountSource());
    }

    private void EndBooruAccounts() => _booruAccountsPanel?.Dispose();
}
