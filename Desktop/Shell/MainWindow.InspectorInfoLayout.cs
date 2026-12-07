using System.Linq;
using Avalonia.Controls;

namespace MeowChan;

public partial class MainWindow
{
    private const double InspectorInfoMediumWidth = 560;
    private const double InspectorInfoWideWidth = 880;

    private void OnInspectorInfoSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.PreviousSize.Width == e.NewSize.Width) return;
        UpdateInspectorInfoMetricsLayout();
        UpdateInspectorInfoSectionsLayout();
    }

    private void UpdateInspectorInfoMetricsLayout()
    {
        double width = InspectorLayout.Bounds.Width;
        bool wide = width >= InspectorInfoWideWidth || _downloadsDetailsAtBottom && InspectorCompactContent;
        // Below the wide tier the counts share one row and the two check times the next, at every width.
        bool medium = !wide;
        InspectorInfoBody.Classes.Set("inspector-info-wide", width >= InspectorInfoMediumWidth);

        Control[] tiles = InspectorThreadInfo.Children.Where(child => child.IsVisible).ToArray();
        int checks = tiles.Count(tile => tile.Classes.Contains("inspector-info-check"));
        int measures = tiles.Length - checks;
        // The two rows share columns so both can fill the width with equal tiles.
        int columns = tiles.Length, rows = 1;
        if (medium)
        {
            columns = checks == 2 && measures % 2 == 1 ? measures * checks : System.Math.Max(measures, checks);
            rows = (measures > 0 ? 1 : 0) + (checks > 0 ? 1 : 0);
        }
        SetInspectorInfoGridSize(InspectorThreadInfo, columns, rows);
        for (int column = 0; column < columns; column++)
        {
            double weight = wide && column >= measures ? 1.65 : 1;
            InspectorThreadInfo.ColumnDefinitions[column].Width = new GridLength(weight, GridUnitType.Star);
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
        while (grid.ColumnDefinitions.Count > columns) grid.ColumnDefinitions.RemoveAt(grid.ColumnDefinitions.Count - 1);
        while (grid.ColumnDefinitions.Count < columns) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        while (grid.RowDefinitions.Count > rows) grid.RowDefinitions.RemoveAt(grid.RowDefinitions.Count - 1);
        while (grid.RowDefinitions.Count < rows) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
    }
}
