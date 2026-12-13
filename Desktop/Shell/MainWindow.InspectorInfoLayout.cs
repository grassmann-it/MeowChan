using System;
using Avalonia;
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
        if (e.WidthChanged || e.HeightChanged) QueueInspectorInfoLayout();
    }

    private void QueueInspectorInfoLayout()
    {
        if (_isClosing || _inspectorInfoLayoutQueued) return;
        _inspectorInfoLayoutQueued = true;
        // A post-filter refresh can run during measure. Move the cells and replace their definitions after that pass.
        Dispatcher.UIThread.Post(() =>
        {
            _inspectorInfoLayoutQueued = false;
            if (!_isClosing) ArrangeInspectorInfoLayout();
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
        QueueInspectorInfoLayout();
    }

    private void ArrangeInspectorInfoLayout()
    {
        bool narrow = InspectorLayout.Bounds.Width < InspectorInfoNarrowWidth;
        InspectorInfoBody.Classes.Set("inspector-info-narrow", narrow);
        DownloadsWatcherInspector.Classes.Set("inspector-info-narrow", narrow);
        InspectorInfoExcerpt.MaxLines = InspectorLayout.Bounds.Height < 260 ? 2 : 4;
        ArrangeInspectorInfoSections(InspectorInfoSections, InspectorInfoLead, InspectorInfoFacts, InspectorInfoUsesColumns);
        ArrangeInspectorInfoCards();
        ArrangeInspectorInfoSections(DownloadsWatcherInfoSections, DownloadsWatcherInfoLead, DownloadsWatcherInfoFacts, InspectorInfoUsesColumns);
    }

    private void ArrangeInspectorInfoCards()
    {
        bool sideBySide = InspectorLayout.Bounds.Width >= 1280 && InspectorInfoUsesColumns;
        Border[] cards = [InspectorInfoWatchCard, InspectorInfoSourceCard, InspectorInfoTimesCard];
        int count = 0;
        foreach (Border card in cards)
        {
            if (!card.IsVisible) continue;
            Grid.SetColumn(card, sideBySide ? count : 0);
            Grid.SetRow(card, sideBySide ? 0 : count);
            count++;
        }
        SetInspectorInfoGridSize(InspectorInfoFacts, sideBySide ? Math.Max(1, count) : 1,
            sideBySide ? 1 : Math.Max(1, count));
        if (InspectorInfoSections.ColumnDefinitions.Count == 2)
            InspectorInfoSections.ColumnDefinitions[1].Width = new GridLength(sideBySide ? Math.Max(1, count) : 1, GridUnitType.Star);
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
