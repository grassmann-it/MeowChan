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

    private void ApplyToolbarAlignment(bool stacked)
    {
        if (_toolbar is not { } toolbar || _toolbarView is not { } view || _toolbarOrder is not { } order) return;
        toolbar.ColumnDefinitions[1].MinWidth = stacked ? 0 : MediaToolbarLayout.GroupGap;
        Avalonia.Controls.Grid.SetColumnSpan(order, stacked ? 4 : 1);
        Avalonia.Controls.Grid.SetRow(view, stacked ? 1 : 0);
        Avalonia.Controls.Grid.SetRow(_sidebarToggles, stacked ? 1 : 0);
        view.Margin = stacked ? new Thickness(0, ToolbarGap, 0, 0) : default;
        _sidebarToggles.Margin = new Thickness(ToolbarGap, stacked ? ToolbarGap : 0, 0, 0);
    }
}
