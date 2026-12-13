using Avalonia.Controls;
using Avalonia.Threading;

namespace MeowChan;

public partial class MainWindow
{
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
        InspectorInfoSourceCard.IsVisible = InspectorSourceDetails.IsVisible;
        InspectorInfoTimesCard.IsVisible = InspectorInfoCreated.Parent is Control { IsVisible: true }
            || InspectorInfoLastPost.Parent is Control { IsVisible: true };
        InspectorInfoFacts.IsVisible = InspectorInfoWatchCard.IsVisible || InspectorInfoSourceCard.IsVisible || InspectorInfoTimesCard.IsVisible;
        InspectorInfoLead.IsVisible = InspectorThreadInfo.IsVisible || InspectorInfoFiltered.IsVisible
            || InspectorInfoActions.IsVisible || InspectorInfoBoardStatus.IsVisible;
        bool narrow = InspectorLayout.Bounds.Width < InspectorInfoNarrowWidth;
        InspectorInfoBody.Classes.Set("inspector-info-narrow", narrow);
        DownloadsWatcherInspector.Classes.Set("inspector-info-narrow", narrow);
        InspectorInfoExcerpt.MaxLines = InspectorLayout.Bounds.Height < 260 ? 2 : 4;
        ArrangeInspectorInfoSections(InspectorInfoSections, InspectorInfoLead, InspectorInfoFacts, InspectorInfoUsesColumns);
        ArrangeInspectorInfoSections(DownloadsWatcherInfoSections, DownloadsWatcherInfoLead, DownloadsWatcherInfoFacts, InspectorInfoUsesColumns);
    }

    private static void ArrangeInspectorInfoSections(Grid grid, Control lead, Control facts, bool wide)
    {
        bool both = lead.IsVisible && facts.IsVisible;
        bool columns = both && wide;
        Grid.SetColumn(facts, columns ? 1 : 0);
        Grid.SetRow(facts, both && !columns ? 1 : 0);
        SetInspectorInfoGridSize(grid, columns ? 2 : 1, both && !columns ? 2 : 1);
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
