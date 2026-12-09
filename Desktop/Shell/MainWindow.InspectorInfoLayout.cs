using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MeowChan;

public partial class MainWindow
{
    private const double InspectorInfoMediumWidth = 560;
    private const double InspectorInfoWideWidth = 880;
    private bool _inspectorInfoLayoutQueued;

    private void OnInspectorInfoSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        UpdateInspectorInfoMetricsLayout();
    }

    private void UpdateInspectorInfoMetricsLayout()
    {
        if (_inspectorInfoLayoutQueued) return;
        _inspectorInfoLayoutQueued = true;
        // SizeChanged can arrive during layout. Use the current values after that pass, including
        // any intervening selection change, before changing the definition collections.
        Dispatcher.UIThread.Post(() =>
        {
            _inspectorInfoLayoutQueued = false;
            if (_isClosing) return;
            ArrangeInspectorInfoMetrics();
            UpdateInspectorInfoSectionsLayout();
        }, DispatcherPriority.Background);
    }

    private void ArrangeInspectorInfoMetrics()
    {
        double width = InspectorLayout.Bounds.Width;
        // A displayed excerpt can retain the scroll content's former width after the dock moves.
        var margins = InspectorInfoContent.Margin;
        InspectorInfoContent.MaxWidth = System.Math.Max(0, width - margins.Left - margins.Right);
        InspectorInfoExcerptSection.MaxWidth = InspectorInfoContent.MaxWidth;
        bool wide = width >= InspectorInfoWideWidth || _downloadsDetailsAtBottom && InspectorCompactContent;
        InspectorInfoBody.Classes.Set("inspector-info-wide", width >= InspectorInfoMediumWidth);
        ArrangeInspectorInfoMetrics(InspectorThreadInfo, wide);
    }

    private static void ArrangeInspectorInfoMetrics(Grid grid, bool wide)
    {
        bool medium = !wide;
        Control[] tiles = grid.Children.Where(child => child.IsVisible).ToArray();
        int checks = tiles.Count(tile => tile.Classes.Contains("inspector-info-check"));
        int measures = tiles.Length - checks;
        // The two rows share columns so both can fill the width with equal tiles.
        int columns = tiles.Length, rows = 1;
        if (medium)
        {
            columns = checks == 2 && measures % 2 == 1 ? measures * checks : System.Math.Max(measures, checks);
            rows = (measures > 0 ? 1 : 0) + (checks > 0 ? 1 : 0);
        }
        // Avalonia retains cells for hidden children. Reset their placement before removing definitions.
        foreach (Control hidden in grid.Children.Where(child => !child.IsVisible))
        {
            Grid.SetRow(hidden, 0);
            Grid.SetColumn(hidden, 0);
            Grid.SetColumnSpan(hidden, 1);
        }
        SetInspectorInfoGridSize(grid, columns, rows);
        for (int column = 0; column < columns; column++)
        {
            double weight = wide && column >= measures ? 1.65 : 1;
            grid.ColumnDefinitions[column].Width = new GridLength(weight, GridUnitType.Star);
        }

        for (int i = 0; i < tiles.Length; i++)
        {
            bool date = i >= measures;
            int span = medium ? columns / (date ? checks : measures) : 1;
            int row = medium ? date && measures > 0 ? 1 : 0 : i / columns;
            Grid.SetRow(tiles[i], row);
            Grid.SetColumn(tiles[i], medium ? (date ? i - measures : i) * span : i % columns);
            Grid.SetColumnSpan(tiles[i], span);
        }
    }

    private void UpdateInspectorInfoSectionsLayout()
    {
        bool source = InspectorInfoCreated.Parent is Control { IsVisible: true }
            || InspectorInfoLastPost.Parent is Control { IsVisible: true }
            || InspectorContext.IsVisible || InspectorSourceDetails.IsVisible
            || InspectorCopyUrlStatus.IsVisible || InspectorCopyDirectoryStatus.IsVisible;
        bool watch = InspectorInfoWatchCard.IsVisible;
        InspectorInfoSourceCard.IsVisible = source;
        InspectorInfoSections.IsVisible = watch || source;
        bool pair = watch && source;
        double columnsWidth = _downloadsDetailsAtBottom ? DetailsDockRules.InfoColumnsWidth : InspectorInfoWideWidth;
        bool sideBySide = pair && InspectorLayout.Bounds.Width >= columnsWidth;
        SetInspectorInfoGridSize(InspectorInfoSections, sideBySide ? 2 : 1, pair && !sideBySide ? 2 : 1);
        Grid.SetColumn(InspectorInfoSourceCard, sideBySide ? 1 : 0);
        Grid.SetRow(InspectorInfoSourceCard, pair && !sideBySide ? 1 : 0);
    }

    private static void SetInspectorInfoGridSize(Grid grid, int columns, int rows)
    {
        // Keep explicit definitions even when every fact is hidden.
        columns = System.Math.Max(1, columns);
        rows = System.Math.Max(1, rows);
        if (grid.ColumnDefinitions.Count != columns)
        {
            ColumnDefinitions definitions = new();
            for (int i = 0; i < columns; i++) definitions.Add(new ColumnDefinition(GridLength.Star));
            grid.ColumnDefinitions = definitions;
        }
        if (grid.RowDefinitions.Count != rows)
        {
            RowDefinitions definitions = new();
            for (int i = 0; i < rows; i++) definitions.Add(new RowDefinition(GridLength.Auto));
            grid.RowDefinitions = definitions;
        }
    }
}
