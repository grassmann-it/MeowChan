using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Distribution;

namespace MeowChan;

public partial class PluginsPage
{
    private bool _marketplaceOpen;

    private async void OnMarketplaceClick(object? sender, RoutedEventArgs e) =>
        await OpenActions.RunAsync(async () =>
        {
            if (_ended || _marketplaceOpen || _services?.Marketplace is not { } session ||
                TopLevel.GetTopLevel(this) is not Window owner) return;
            if (!IsLiveInventoryReady) { ErrorLocalized("plugins.early.waitLiveInventory"); return; }
            _marketplaceOpen = true;
            try
            {
                await new MarketplaceWindow(session, _lifetime.Token).ShowDialog(owner);
                if (!_ended) await RefreshAsync();
            }
            finally { _marketplaceOpen = false; }
        }, "marketplace.open");
}
