using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Distribution;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _pluginsReady = true;

    internal Func<MarketplaceSession?>? GetMarketplace { get; set; }
    public string MarketplaceTitleLabel => Texts.T("marketplace.title");
    public string MarketplaceSettingsLabel => Texts.T("marketplace.settings");

    private void UpdateMarketplaceAvailability()
    {
        if (_isClosed) return;
        bool blocked = !CanCommit || !_pluginsReady;
        string? tooltip = null;
        if (blocked && CanEditDraft)
        {
            tooltip = !_pluginsReady
                ? SettingsStatusEarlyCatalog.T("settings.early.marketplaceLoading")
                : SettingsStatusEarlyCatalog.T("settings.early.actionPending");
        }
        SetControlCommitGate(MarketplaceSettingsButton, blocked, tooltip);
    }

    private void OnPluginsReadinessChanged()
    {
        if (_isClosed) return;
        UpdateMarketplaceAvailability();
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(BooruTabSourcePrefixHint)));
        RefreshVisibleBooruAccounts();
    }

    private void OnMarketplaceSettingsClick(object? sender, RoutedEventArgs e) => OpenActions.Start(async () =>
    {
        if (!_isClosed && CanCommit && _pluginsReady && DesktopFeatureFlags.MarketplaceEnabled && GetMarketplace?.Invoke() is { } session && TopLevel.GetTopLevel(this) is Window owner)
            await MarketplaceSettingsWindow.ShowAsync(owner, session, () => !_isClosed && owner.IsVisible);
    }, "settings.marketplace");
}
