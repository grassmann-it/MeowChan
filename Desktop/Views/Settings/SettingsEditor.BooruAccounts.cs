using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.PluginHost.Secrets;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private Func<IReadOnlyList<BooruAccountManagement>>? _booruAccountSource;
    private BooruAccountBinding? _localBooruAccounts;
    private BooruAccountsPanel? _booruAccountsPanel;
    private TextBlock? _booruAccountsLoadingStatus;

    public string BooruAccountsLabel => Texts.T("booru.accounts.title");

    internal void SetBooruAccountsSource(Func<IReadOnlyList<BooruAccountManagement>> source, BooruAccountBinding? accounts)
    {
        bool hadSource = _booruAccountSource != null;
        _booruAccountSource = source;
        _localBooruAccounts = accounts;
        if (hadSource != (_booruAccountSource != null))
            RefreshSectionNavigation();
        if (_selectedCategoryId == "settings.booru-accounts") RefreshBooruAccounts();
    }

    internal void RefreshVisibleBooruAccounts()
    {
        if (_selectedCategoryId == "settings.booru-accounts") RefreshBooruAccounts();
    }

    private TextBlock EnsureBooruAccountsLoadingStatus()
    {
        if (_booruAccountsLoadingStatus is null)
        {
            _booruAccountsLoadingStatus = new TextBlock
            {
                Name = "BooruAccountsLoadingStatus",
                Classes = { "muted" },
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetAutomationId(_booruAccountsLoadingStatus, "BooruAccountsLoadingStatus");
            AutomationProperties.SetLiveSetting(_booruAccountsLoadingStatus, AutomationLiveSetting.Polite);
        }
        _booruAccountsLoadingStatus.Text = SettingsStatusEarlyCatalog.T("settings.early.booruAccountsLoading");
        return _booruAccountsLoadingStatus;
    }

    private void RefreshBooruAccountsLoadingText()
    {
        if (_booruAccountsLoadingStatus != null)
            _booruAccountsLoadingStatus.Text = SettingsStatusEarlyCatalog.T("settings.early.booruAccountsLoading");
    }

    private void RefreshBooruAccounts()
    {
        if (_booruAccountSource is null || _isClosed) return;
        if (!_pluginsReady)
        {
            BooruAccountsHost.Content = EnsureBooruAccountsLoadingStatus();
            return;
        }
        if (_booruAccountsPanel is null)
        {
            _booruAccountsPanel = new BooruAccountsPanel(_localBooruAccounts);
        }
        if (!ReferenceEquals(BooruAccountsHost.Content, _booruAccountsPanel))
            BooruAccountsHost.Content = _booruAccountsPanel;
        _booruAccountsPanel.ShowSources(_booruAccountSource());
        ShowDanbooruUserAgentSettings();
    }

    internal void RevealBooruAccount(BooruAccountScope scope)
    {
        if (_isClosed || !_pluginsReady || _booruAccountSource?.Invoke().Any(entry => entry.Scope == scope) != true) return;
        SelectCategory("settings.booru-accounts");
        _booruAccountsPanel?.FocusSource(scope);
    }

    private void EndBooruAccounts()
    {
        _booruAccountsPanel?.Dispose();
        _danbooruUserAgentPanel?.Dispose();
    }
}
