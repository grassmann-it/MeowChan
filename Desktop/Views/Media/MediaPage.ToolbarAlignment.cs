using Avalonia;
using Avalonia.Controls;

namespace MeowChan;

public sealed partial class MediaPage
{
    private StackPanel? _toolbarQuery, _toolbarOrder, _toolbarView;

    private void InstallToolbarAlignment(StackPanel query, StackPanel order, StackPanel view)
    {
        _toolbarQuery = query;
        _toolbarOrder = order;
        _toolbarView = view;
        _pageHeader.PropertyChanged += (_, e) =>
        {
            if (e.Property == MarginProperty) AlignToolbarToGrid();
        };
        ApplyToolbarAlignment();
    }

    // The title and toolbar share the center column with the raster. The raster uses a smaller inset beside a panel handle.
    private void AlignToolbarToGrid()
    {
        if (_toolbar is { } toolbar && _bodySurface is { } surface)
            toolbar.Margin = new Thickness(0, 0, surface.Margin.Right - _pageHeader.Margin.Right, 0);
    }

    private void ApplyToolbarAlignment()
    {
        if (_toolbarOrder is not { } order) return;
        order.Margin = new Thickness(ToolbarGap, 0, 0, 0);
        _mediaTitleBar.Margin = new Thickness(_mediaTitleQuery.IsVisible ? _mediaTitleBar.Spacing : 0, 0, 0, 0);
        _sidebarToggles.Margin = new Thickness(ToolbarGap, 0, 0, 0);
    }
}
