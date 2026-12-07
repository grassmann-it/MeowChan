using System;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

internal static class MenuFlyoutContent
{
    internal static void PopulateOnOpening(MenuFlyout menu, Action populate)
    {
        // Avalonia creates and caches the presenter before Opening. It takes the
        // backing list, so allocate it before the presenter can take the empty sentinel.
        menu.Items.Clear();
        menu.Opening += (_, args) =>
        {
            populate();
            if (args is CancelEventArgs opening && !menu.Items.OfType<MenuItem>().Any(item => item.IsVisible))
                opening.Cancel = true;
        };
    }
}
