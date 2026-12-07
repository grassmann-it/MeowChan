using System;
using Avalonia.Controls;

namespace MeowChan.Desktop;

internal sealed class MediaLibraryGrid : ListBox
{
    internal MediaLibraryGrid() => ThumbnailViewport.TrackWindow(this, visible =>
    {
        if (ItemsPanelRoot is MediaTilePanel panel) panel.SetMediaPoolVisible(visible);
    });

    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override void ClearContainerForItemOverride(Control container)
    {
        if (ItemsPanelRoot is MediaTilePanel && container is ListBoxItem { Content: MediaLibraryTileView view })
        {
            // The panel has already removed the old index. Clear the selection without
            // affecting the model and let ContainerClearing unbind the retained content.
            // Clearing Content here would detach the whole tile from its presenter.
            container.ClearValue(ListBoxItem.IsSelectedProperty);
            view.ResetThumbnailViewport();
            return;
        }
        base.ClearContainerForItemOverride(container);
    }

    internal void RemoveTileContainer(Control container) => LogicalChildren.Remove(container);
}
