using Avalonia;
using Avalonia.Controls;

namespace MeowChan;

public sealed partial class MediaPage
{
    private StackPanel? _toolbarQuery, _toolbarView;

    private void InstallToolbarAlignment(StackPanel query, StackPanel view)
    {
        _toolbarQuery = query;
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
        if (_toolbar is not { } toolbar || _toolbarView is not { } view) return;
        toolbar.ColumnDefinitions[2].MinWidth = stacked ? 0 : MediaToolbarLayout.GroupGap;
        Avalonia.Controls.Grid.SetColumn(view, stacked ? 0 : 3);
        Avalonia.Controls.Grid.SetColumnSpan(view, stacked ? 4 : 1);
        Avalonia.Controls.Grid.SetRow(view, stacked ? 1 : 0);
        view.Margin = stacked ? new Thickness(0, ToolbarGap, 0, 0) : default;
    }
}
