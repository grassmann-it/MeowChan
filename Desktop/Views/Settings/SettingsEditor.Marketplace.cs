using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Distribution;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    internal Func<MarketplaceSession?>? GetMarketplace { get; set; }
    public string MarketplaceTitleLabel => Texts.T("marketplace.title");
    public string MarketplaceSettingsLabel => Texts.T("marketplace.settings");

    private void OnMarketplaceSettingsClick(object? sender, RoutedEventArgs e) => OpenActions.Start(async () =>
    {
        if (!_isClosed && DesktopFeatureFlags.MarketplaceEnabled && GetMarketplace?.Invoke() is { } session && TopLevel.GetTopLevel(this) is Window owner)
            await MarketplaceSettingsWindow.ShowAsync(owner, session, () => !_isClosed && owner.IsVisible);
    }, "settings.marketplace");
}
