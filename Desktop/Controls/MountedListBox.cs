using System;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>A ListBox whose virtualizer can reuse a generated container without clearing its mounted content.</summary>
public class MountedListBox : ListBox
{
    public MountedListBox() => ThumbnailViewport.TrackWindow(this, shown =>
    {
        PoolVisible = shown;
        if (shown) return;
        if (ItemsPanelRoot is MediaTilePanel grid) grid.TrimMountedReserve();
        if (ItemsPanelRoot is MountedStackPanel stack) stack.TrimMountedReserve();
        if (ItemsPanelRoot is MediaTagColumnsPanel tags) tags.TrimMountedReserve();
    });

    internal bool PoolVisible { get; private set; }
    internal Control? RebindingContainer { get; private set; }

    internal void ClearGeneratedContainer(Control container, bool rebind)
    {
        Control? previous = RebindingContainer;
        RebindingContainer = rebind ? container : null;
        try { ItemContainerGenerator.ClearItemContainer(container); }
        finally { RebindingContainer = previous; }
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override void ClearContainerForItemOverride(Control container)
    {
        if (ItemsPanelRoot is MediaTilePanel or MountedStackPanel or MediaTagColumnsPanel && container is ListBoxItem { Content: Control content } item
            && RecycledListContent.IsRetained(item, content))
        {
            // The virtualizer removed the old index. A scrolling slot can
            // rebind directly to its next row during the same measure pass.
            item.ClearValue(ListBoxItem.IsSelectedProperty);
            if (content is MediaLibraryTileView tile) tile.ResetThumbnailViewport();
            return;
        }
        base.ClearContainerForItemOverride(container);
    }

    internal void RemoveMountedLogicalChild(Control container) => LogicalChildren.Remove(container);
}
