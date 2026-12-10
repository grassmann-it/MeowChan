using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MeowChan;

public partial class MainWindow
{
    private const double InspectorInfoMediumWidth = 560;
    private const double InspectorInfoWideWidth = 880;
    private const double InspectorInfoNarrowWidth = 360;
    private bool _inspectorInfoLayoutQueued;

    private void OnInspectorInfoSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged && !e.HeightChanged || _inspectorInfoLayoutQueued) return;
        _inspectorInfoLayoutQueued = true;
        // Apply the current dimensions after layout, including an intervening change of dock placement.
        Dispatcher.UIThread.Post(() =>
        {
            _inspectorInfoLayoutQueued = false;
            if (!_isClosing) UpdateInspectorInfoSectionsLayout();
        }, DispatcherPriority.Background);
    }

    private bool InspectorInfoUsesColumns => InspectorLayout.Bounds.Width
        >= (_downloadsDetailsAtBottom ? DetailsDockRules.InfoColumnsWidth : InspectorInfoWideWidth);

    private void UpdateInspectorInfoSectionsLayout()
    {
        InspectorInfoSourceCard.IsVisible = InspectorInfoCreated.Parent is Control { IsVisible: true }
            || InspectorInfoLastPost.Parent is Control { IsVisible: true }
            || InspectorSourceDetails.IsVisible || InspectorCopyUrlStatus.IsVisible || InspectorCopyDirectoryStatus.IsVisible;
        InspectorInfoFacts.IsVisible = InspectorInfoWatchCard.IsVisible || InspectorInfoSourceCard.IsVisible;
        InspectorInfoLead.IsVisible = InspectorThreadInfo.IsVisible || InspectorInfoFiltered.IsVisible || InspectorInfoExcerptSection.IsVisible;
        InspectorInfoBody.Classes.Set("inspector-info-narrow", InspectorLayout.Bounds.Width < InspectorInfoNarrowWidth);
        InspectorInfoExcerpt.MaxLines = InspectorInfoBody.Bounds.Height < 120 ? 1 : 4;
        ArrangeInspectorInfoSections(InspectorInfoSections, InspectorInfoLead, InspectorInfoFacts, InspectorInfoUsesColumns);
    }

    private static void ArrangeInspectorInfoSections(Grid grid, Control lead, Control facts, bool wide)
    {
        bool both = lead.IsVisible && facts.IsVisible;
        bool columns = both && wide;
        Grid.SetColumn(facts, columns ? 1 : 0);
        Grid.SetRow(facts, both && !columns ? 1 : 0);
        SetInspectorInfoGridSize(grid, columns ? 2 : 1, both && !columns ? 2 : 1);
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

    private static void SetInspectorInfoGridSize(Grid grid, int columns, int rows)
    {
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
