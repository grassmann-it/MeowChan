using System;
using System.Linq;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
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

        QueueInspectorHeaderLayout();
        DownloadsWatcherInspector.Classes.Set("inspector-info-narrow", narrow);
        _inspectorOpeningWide = InspectorInfoAbove(InspectorLayout.Bounds.Width, _config.DownloadsInfoLayout.ThreeColumnsWidth, _inspectorOpeningWide);
        ArrangeInspectorInfoCards();
        ArrangeInspectorOpening();
        ArrangeInspectorInfoSections(DownloadsWatcherInfoSections, DownloadsWatcherInfoLead, DownloadsWatcherInfoFacts, InspectorInfoUsesColumns);
    }

    private bool _arrangingInspectorFolds;
    private bool? _inspectorWatchFoldChoice, _inspectorSourceFoldChoice;
    private bool _inspectorWatchAutoOpen, _inspectorSourceAutoOpen, _inspectorInfoAcross;

    private static bool InspectorInfoAbove(double value, double threshold, bool previous) =>
        value >= threshold + (previous ? -16 : 0);

    private void OnInspectorInfoFoldChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_arrangingInspectorFolds || e.Source is not Expander fold) return;
        if (ReferenceEquals(fold, InspectorInfoWatchFold)) _inspectorWatchFoldChoice = fold.IsExpanded;
        if (ReferenceEquals(fold, InspectorInfoSourceFold)) _inspectorSourceFoldChoice = fold.IsExpanded;
    }

    private void ArrangeInspectorInfoCards()
    {
        double width = InspectorInfoSections.Bounds.Width;
        if (width <= 0) return;
        DownloadsInfoLayoutSettings limits = _config.DownloadsInfoLayout;
        _inspectorInfoAcross = InspectorInfoAbove(InspectorLayout.Bounds.Width, limits.TwoColumnsWidth, _inspectorInfoAcross);
        bool columns = _inspectorInfoAcross && InspectorInfoWatchCard.IsVisible && InspectorInfoSourceCard.IsVisible;
        SetInspectorInfoGridSize(InspectorInfoSections, columns ? 2 : 1, columns ? 2 : 3);
        Grid.SetColumnSpan(InspectorInfoLead, columns ? 2 : 1);
        Grid.SetRow(InspectorInfoWatchCard, 1);
        Grid.SetColumn(InspectorInfoSourceCard, columns ? 1 : 0);
        Grid.SetRow(InspectorInfoSourceCard, columns || !InspectorInfoWatchCard.IsVisible ? 1 : 2);
        double height = InspectorInfoPane.Bounds.Height;
        _inspectorWatchAutoOpen = InspectorInfoAbove(height, limits.WatchHeight, _inspectorWatchAutoOpen);
        _inspectorSourceAutoOpen = InspectorInfoAbove(height, limits.SourceHeight, _inspectorSourceAutoOpen);
        _arrangingInspectorFolds = true;
        try
        {
            InspectorInfoWatchFold.IsExpanded = _inspectorWatchFoldChoice ?? _inspectorWatchAutoOpen;
            InspectorInfoSourceFold.IsExpanded = _inspectorSourceFoldChoice ?? _inspectorSourceAutoOpen;
        }
        finally { _arrangingInspectorFolds = false; }

        InspectorInfoLeadLayout.ColumnDefinitions[1].Width = _inspectorOpeningWide ? GridLength.Auto : new GridLength(0);
        Grid.SetRow(InspectorInfoActions, _inspectorOpeningWide ? 0 : 1);
        Grid.SetColumn(InspectorInfoActions, _inspectorOpeningWide ? 1 : 0);
        FitInspectorCardActions(InspectorInfoActions, _inspectorOpeningWide ? width * .40
            : width - InspectorInfoLead.Padding.Left - InspectorInfoLead.Padding.Right);
        double detailWidth = columns ? (width - WorkspaceMetrics.Space8) / 2 : width;
        FitInspectorCardActions(InspectorInfoWatchActions, detailWidth - InspectorInfoWatchCard.Padding.Left - InspectorInfoWatchCard.Padding.Right);
        foreach (Border card in new[] { InspectorInfoLead, InspectorInfoWatchCard, InspectorInfoSourceCard })
        {
            if (!card.IsVisible) continue;
            double innerWidth = (ReferenceEquals(card, InspectorInfoLead) ? width : detailWidth) - card.Padding.Left - card.Padding.Right;
            foreach (Grid fact in card.GetVisualDescendants().OfType<Grid>()
                         .Where(fact => fact.Classes.Contains("inspector-info-fact") && fact.IsVisible))
            {
                if (fact.Children.Count < 2) continue;
                Control label = fact.Children[0];
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double valueWidth = fact.Children[1] is TextBlock value
                    ? MeasureInspectorHeaderText(value.Text ?? string.Empty, value) : 80;
                fact.Classes.Set("inspector-fact-stacked", label.DesiredSize.Width + 16 + valueWidth > innerWidth);
            }
        }

        InspectorInfoNotice.Classes.Set("inspector-info-pause",
            InspectorInfoNotice.IsVisible && !InspectorInfoNoticeActions.IsVisible
            && InspectorInfoNoticeText.Text == Texts.T("detail.infoSessionPaused"));
    }

    private static void FitInspectorCardActions(StackPanel panel, double width)
    {
        // The archive action keeps its localized string as Content. Its template
        // supplies the same IconLabel as the other actions.
        var actions = panel.Children.OfType<Button>().Where(button => button.IsVisible)
            .Select(button => (Button: button, Label: button.Content as IconLabel
                ?? button.GetVisualDescendants().OfType<IconLabel>().FirstOrDefault())).ToArray();
        double needed = Math.Max(0, actions.Length - 1) * panel.Spacing
            + actions.Sum(action => action.Label is { } label ? Math.Max(28, label.WidthForLabel(true) + 10) : 28);
        bool labels = needed <= width;
        foreach (var (button, label) in actions)
        {
            if (label != null) label.ShowLabel = labels;
            button.Width = labels ? double.NaN : 28;
        }
    }

    private bool _inspectorOpeningWide;

    private void ArrangeInspectorOpening()
    {
        if (!InspectorInfoPane.IsEffectivelyVisible || !InspectorInfoOpening.IsVisible) return;
        double width = InspectorInfoContent.Bounds.Width;
        double height = InspectorInfoPane.Bounds.Height;
        if (width <= 0 || height <= 0) return;
        bool expanded = _config.DownloadsOpeningPostChoice ?? (_config.DownloadsOpeningPostExpanded || height >= 220);
        if (InspectorInfoOpening.IsExpanded != expanded)
        {
            _arrangingInspectorOpening = true;
            try { InspectorInfoOpening.IsExpanded = expanded; }
            finally { _arrangingInspectorOpening = false; }
        }
        if (!expanded) return;

        DownloadsInfoLayoutSettings limits = _config.DownloadsInfoLayout;
        bool hasMedium = InspectorInfoOpeningMedium.IsVisible;
        bool portrait = _openingPreviewAspect < 1.15;
        bool sidePicture = hasMedium && !_openingPreviewUnavailable && (_inspectorInfoAcross || width >= 436 && portrait);
        double bodyWidth = Math.Max(1, width - InspectorInfoExcerptSection.Padding.Left - InspectorInfoExcerptSection.Padding.Right);
        double pictureWidth = sidePicture ? Math.Min(bodyWidth * (_inspectorOpeningWide ? .30 : .40), _inspectorOpeningWide ? 540 : 380) : bodyWidth;
        if (!hasMedium) pictureWidth = 0;
        double pictureHeight = pictureWidth > 0 ? Math.Clamp(pictureWidth / _openingPreviewAspect, 96, Math.Clamp(height * .64, 188, 360)) : 0;
        if (sidePicture && portrait) pictureWidth = Math.Min(pictureWidth, pictureHeight * _openingPreviewAspect);
        InspectorInfoOpeningBody.ColumnDefinitions[0].Width = new GridLength(sidePicture ? pictureWidth : 0);
        InspectorInfoOpeningBody.ColumnSpacing = sidePicture || _inspectorOpeningWide ? 12 : 0;
        Grid.SetColumn(InspectorInfoOpeningMedium, sidePicture ? 0 : 1);
        Grid.SetRow(InspectorInfoOpeningText, hasMedium && !sidePicture ? 1 : 0);
        InspectorInfoOpeningExcerptScroll.MaxHeight = Math.Clamp(height * .60, 110, 340);
        if (InspectorInfoOpeningMedia.IsVisible && !_openingPreviewUnavailable && _openingPreviewMedia != null && pictureWidth > 0)
        {
            InspectorInfoOpeningMedia.Height = pictureHeight;
            _openingPreviewMedia.ResizeFixedFrame(new Size(pictureWidth, pictureHeight));
            _openingPreviewMedia.Picture.Stretch = Stretch.Uniform;
        }
        int replies = Math.Min(limits.ReplyLimit, _inspectorOpeningWide ? 8 : width >= 436 ? 3 : 2);
        ArrangeInspectorOpeningReplies(replies);
        bool repliesBeside = _inspectorOpeningWide && InspectorInfoOpeningReplyHost.IsVisible;
        InspectorInfoOpeningBody.ColumnDefinitions[2].Width = repliesBeside ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        MoveInspectorControl(InspectorInfoOpeningReplyHost, repliesBeside ? InspectorInfoOpeningBody : InspectorInfoOpeningText);
        Grid.SetColumn(InspectorInfoOpeningReplyHost, repliesBeside ? 2 : 0);
        Grid.SetRow(InspectorInfoOpeningReplyHost, repliesBeside ? 0 : 3);
        const double replyDivider = 1;
        InspectorInfoOpeningReplyHost.BorderThickness = repliesBeside
            ? new Thickness(replyDivider, 0, 0, 0) : new Thickness(0, replyDivider, 0, 0);
        InspectorInfoOpeningReplyHost.Padding = repliesBeside ? new Thickness(12, 0, 0, 0) : new Thickness(0, 8, 0, 0);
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
