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
        ApplyToolbarAlignment(stacked: false, splitQuery: false);
    }

    // The title and toolbar share the center column with the raster. The raster uses a smaller inset beside a panel handle.
    private void AlignToolbarToGrid()
    {
        if (_toolbar is { } toolbar && _bodySurface is { } surface)
            toolbar.Margin = new Thickness(0, 0, surface.Margin.Right - _pageHeader.Margin.Right, 0);
    }

    private void ApplyToolbarAlignment(bool stacked, bool splitQuery)
    {
        if (_toolbar is not { } toolbar || _toolbarView is not { } view || _toolbarOrder is not { } order) return;
        toolbar.ColumnDefinitions[4].MinWidth = stacked ? 0 : MediaToolbarLayout.GroupGap;
        Avalonia.Controls.Grid.SetColumn(order, splitQuery ? 0 : 3);
        Avalonia.Controls.Grid.SetColumnSpan(order, splitQuery ? 4 : 1);
        Avalonia.Controls.Grid.SetRow(order, splitQuery ? 1 : 0);
        order.Margin = splitQuery ? new Thickness(0, ToolbarGap, 0, 0) : new Thickness(ToolbarGap, 0, 0, 0);
        Avalonia.Controls.Grid.SetColumn(view, stacked ? 0 : 5);
        Avalonia.Controls.Grid.SetColumnSpan(view, stacked ? 6 : 1);
        Avalonia.Controls.Grid.SetRow(view, splitQuery ? 2 : stacked ? 1 : 0);
        view.Margin = stacked ? new Thickness(0, ToolbarGap, 0, 0) : default;
    }
}
