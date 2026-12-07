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
        ApplyToolbarAlignment(stacked: false);
    }

    // The title and toolbar share the center column with the raster. The raster uses a smaller inset beside a panel handle.
    private void AlignToolbarToGrid()
    {
        if (_toolbar is { } toolbar && _bodySurface is { } surface)
            toolbar.Margin = new Thickness(0, 0, surface.Margin.Right - _pageHeader.Margin.Right, 0);
    }

    // One line, or the search on the first line and order, page actions and panel switches on the second.
    private void ApplyToolbarAlignment(bool stacked)
    {
        if (_toolbar is not { } toolbar || _toolbarOrder is not { } order) return;
        double top = stacked ? ToolbarGap : 0;
        if (stacked) _mediaTitleQuery.Width = double.NaN;
        order.Margin = new Thickness(stacked ? 0 : ToolbarGap, top, 0, 0);
        _mediaTitleBar.Margin = new Thickness(_mediaTitleQuery.IsVisible ? _mediaTitleBar.Spacing : 0, top, 0, 0);
        _sidebarToggles.Margin = new Thickness(ToolbarGap, top, 0, 0);
        if (_toolbarStacked == stacked) return;
        _toolbarStacked = stacked;
        toolbar.InvalidateMeasure();
    }
}
