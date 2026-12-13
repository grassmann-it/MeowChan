using System;
using System.Linq;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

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
        InspectorInfoLead.IsVisible = InspectorThreadInfo.IsVisible || InspectorInfoFiltered.IsVisible
            || InspectorInfoActions.IsVisible || InspectorInfoBoardStatus.IsVisible;
        QueueInspectorInfoLayout();
    }

    private void ArrangeInspectorInfoLayout()
    {
        bool narrow = InspectorLayout.Bounds.Width < InspectorInfoNarrowWidth;

        DownloadsWatcherInspector.Classes.Set("inspector-info-narrow", narrow);
        ArrangeInspectorInfoCards();
        ArrangeInspectorOpening();
        ArrangeInspectorInfoSections(DownloadsWatcherInfoSections, DownloadsWatcherInfoLead, DownloadsWatcherInfoFacts, InspectorInfoUsesColumns);
    }

    internal static int InspectorInfoCardColumns(double width, int count) =>
        Math.Min(Math.Max(1, count), width >= 1180 ? 3 : width >= 760 ? 2 : 1);

    private void ArrangeInspectorInfoCards()
    {
        double width = InspectorInfoSections.Bounds.Width;
        if (width <= 0) return;
        Border[] cards = [InspectorInfoLead, InspectorInfoWatchCard, InspectorInfoSourceCard];
        Border[] visible = cards.Where(card => card.IsVisible).ToArray();
        int columns = InspectorInfoCardColumns(width, visible.Length);
        int rows = Math.Max(1, (visible.Length + columns - 1) / columns);
        bool changeColumns = InspectorInfoSections.ColumnDefinitions.Count != columns;
        SetInspectorInfoGridSize(InspectorInfoSections, columns, rows);
        double[] weights = columns == 3 ? [1, 1.1, 1.35] : columns == 2 ? [1, 1.1] : [1];
        if (changeColumns)
            for (int i = 0; i < columns; i++)
                InspectorInfoSections.ColumnDefinitions[i].Width = new GridLength(weights[i], GridUnitType.Star);

        for (int i = 0; i < visible.Length; i++)
        {
            Border card = visible[i];
            int column = i % columns;
            bool span = columns == 2 && i == 2;
            Grid.SetColumn(card, column);
            Grid.SetRow(card, i / columns);
            Grid.SetColumnSpan(card, span ? 2 : 1);
            double cardWidth = span ? width : (width - (columns - 1) * WorkspaceMetrics.Space8) * weights[column] / weights.Sum();
            double innerWidth = cardWidth - card.Padding.Left - card.Padding.Right;
            foreach (Grid fact in card.GetVisualDescendants().OfType<Grid>()
                         .Where(fact => fact.Classes.Contains("inspector-info-fact") && fact.IsVisible))
            {
                if (fact.Children.Count < 2) continue;
                Control label = fact.Children[0];
                Control value = fact.Children[1];
                var natural = new Size(double.PositiveInfinity, double.PositiveInfinity);
                label.Measure(natural);
                // URLs and paths have their own bounded, middle-trimmed value column.
                double valueWidth = 80;
                if (value is TextBlock valueText)
                    valueWidth = MeasureInspectorHeaderText(valueText.Text ?? string.Empty, valueText);
                fact.Classes.Set("inspector-fact-stacked", label.DesiredSize.Width + 16 + valueWidth > innerWidth);
            }

            if (ReferenceEquals(card, InspectorInfoLead)) FitInspectorCardActions(InspectorInfoActions, innerWidth);
            if (ReferenceEquals(card, InspectorInfoWatchCard)) FitInspectorCardActions(InspectorInfoWatchActions, innerWidth);
        }

        InspectorInfoNotice.Classes.Set("inspector-info-pause",
            InspectorInfoNotice.IsVisible && !InspectorInfoNoticeActions.IsVisible
            && InspectorInfoNoticeText.Text == Texts.T("detail.infoSessionPaused"));
    }

    private static void FitInspectorCardActions(StackPanel panel, double width)
    {
        Button[] buttons = panel.Children.OfType<Button>().Where(button => button.IsVisible).ToArray();
        double needed = Math.Max(0, buttons.Length - 1) * panel.Spacing
            + buttons.Sum(button => button.Content is IconLabel label ? Math.Max(28, label.WidthForLabel(true) + 10) : 28);
        bool labels = needed <= width;
        foreach (Button button in buttons)
        {
            if (button.Content is IconLabel label) label.ShowLabel = labels;
            button.Width = labels ? double.NaN : 28;
        }
    }

    private const double InspectorOpeningHeaderHeight = 40;
    private const double InspectorOpeningStackedBelow = 680;
    private const double InspectorOpeningAutomaticRoom = 220;

    private void ArrangeInspectorOpening()
    {
        if (!InspectorInfoPane.IsEffectivelyVisible || !InspectorInfoOpening.IsVisible) return;
        bool stacked = InspectorLayout.Bounds.Width < InspectorOpeningStackedBelow;
        if (stacked) MoveInspectorControl(InspectorOpeningHost, InspectorInfoContent);
        else if (!ReferenceEquals(InspectorOpeningHost.Parent, InspectorInfoPane))
        {
            InspectorInfoContent.Children.Remove(InspectorOpeningHost);
            InspectorInfoPane.Children.Insert(0, InspectorOpeningHost);
        }
        InspectorOpeningHost.Margin = stacked ? default : new Thickness(12, 0);
        int rows = stacked ? 2 : 1;
        if (InspectorInfoOpeningBody.RowDefinitions.Count != rows)
            InspectorInfoOpeningBody.RowDefinitions = stacked ? new("Auto,*") : new("*");
        InspectorInfoOpeningBody.ColumnDefinitions[0].Width = stacked ? new GridLength(0) : GridLength.Auto;
        Grid.SetColumn(InspectorInfoOpeningMedia, stacked ? 1 : 0);
        Grid.SetRow(InspectorInfoOpeningText, stacked ? 1 : 0);
        InspectorInfoOpeningMedia.Height = stacked ? 192 : double.NaN;
        InspectorInfoOpeningText.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        double cardsHeight = InspectorInfoSections.Bounds.Height;
        double bannerHeight = InspectorInfoNotice.IsVisible ? InspectorInfoNotice.Bounds.Height + InspectorInfoContent.Spacing : 0;
        double room = InspectorInfoPane.Bounds.Height - cardsHeight - bannerHeight
            - InspectorInfoContent.Margin.Top - InspectorInfoContent.Margin.Bottom - InspectorInfoContent.Spacing;
        bool expanded = _config.DownloadsOpeningPostChoice
            ?? (_config.DownloadsOpeningPostExpanded || room >= InspectorOpeningAutomaticRoom);
        if (InspectorInfoOpening.IsExpanded != expanded)
        {
            _arrangingInspectorOpening = true;
            try { InspectorInfoOpening.IsExpanded = expanded; }
            finally { _arrangingInspectorOpening = false; }
        }
        InspectorInfoOpening.Height = expanded ? Math.Max(InspectorOpeningAutomaticRoom, room) : InspectorOpeningHeaderHeight;
        if (!expanded) return;
        InspectorInfoExcerptSection.Height = Math.Max(0, InspectorInfoOpening.Height - InspectorOpeningHeaderHeight - WorkspaceMetrics.Space4);
        UpdateInspectorOpeningMediaSize();
        ArrangeInspectorOpeningReplies();
        double textWidth = InspectorInfoOpeningBody.Bounds.Width - InspectorInfoOpeningBody.ColumnDefinitions[0].ActualWidth
            - InspectorInfoOpeningBody.ColumnDefinitions[2].ActualWidth - 2 * InspectorInfoOpeningBody.ColumnSpacing;
        if (textWidth > 0) InspectorInfoOpeningText.Width = Math.Min(760, textWidth);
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
