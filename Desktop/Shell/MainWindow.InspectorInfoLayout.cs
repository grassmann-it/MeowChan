using System;
using System.Linq;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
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
        InspectorInfoTimesCard.IsVisible = InspectorInfoChecks.IsVisible
            || InspectorInfoCreated.Parent is Control { IsVisible: true }
            || InspectorInfoLastPost.Parent is Control { IsVisible: true };
        InspectorInfoLead.IsVisible = InspectorThreadInfo.IsVisible || InspectorInfoFiltered.IsVisible
            || InspectorInfoActions.IsVisible || InspectorInfoBoardStatus.IsVisible;
        QueueInspectorInfoLayout();
    }

    private void ArrangeInspectorInfoLayout()
    {
        bool narrow = InspectorLayout.Bounds.Width < InspectorInfoNarrowWidth;

        DownloadsWatcherInspector.Classes.Set("inspector-info-narrow", narrow);
        InspectorInfoExcerpt.MaxLines = InspectorLayout.Bounds.Height < 260 ? 2 : 4;
        ArrangeInspectorInfoCards();
        ArrangeInspectorInfoSections(DownloadsWatcherInfoSections, DownloadsWatcherInfoLead, DownloadsWatcherInfoFacts, InspectorInfoUsesColumns);
    }

    internal static int InspectorInfoCardColumns(double width, int count) => count switch
    {
        >= 4 when width >= 1304 => 4,
        3 when width >= 976 => 3,
        >= 2 when width >= 648 => 2,
        _ => 1
    };

    private bool _inspectorInfoTall;

    private void ArrangeInspectorInfoCards()
    {
        double width = InspectorInfoSections.Bounds.Width;
        if (width <= 0) return;
        Border[] cards = [InspectorInfoLead, InspectorInfoWatchCard, InspectorInfoSourceCard, InspectorInfoTimesCard];
        Border[] visible = cards.Where(card => card.IsVisible).ToArray();
        int columns = InspectorInfoCardColumns(width, visible.Length);
        int rows = Math.Max(1, (visible.Length + columns - 1) / columns);
        SetInspectorInfoGridSize(InspectorInfoSections, columns, rows);
        for (int i = 0; i < visible.Length; i++)
        {
            Grid.SetColumn(visible[i], i % columns);
            Grid.SetRow(visible[i], i / columns);
            Grid.SetColumnSpan(visible[i], columns == 2 && visible.Length == 3 && i == 2 ? 2 : 1);
        }

        double columnWidth = (width - (columns - 1) * WorkspaceMetrics.Space8) / columns;
        double budget = InspectorInfoBody.Viewport.Height
            - (InspectorInfoNotice.IsVisible ? InspectorInfoNotice.Bounds.Height + WorkspaceMetrics.Space8 : 0)
            - WorkspaceMetrics.Space12;
        _inspectorInfoTall = columns == 4 && InspectorInfoCapture.Parent is Control { IsVisible: true }
            && budget >= (_inspectorInfoTall ? 238 : 242);
        InspectorInfoBody.Classes.Set("inspector-info-narrow", columnWidth - 24 < 260 || _inspectorInfoTall);
        InspectorInfoBody.Classes.Set("inspector-info-tall", _inspectorInfoTall);
        InspectorInfoNotice.Classes.Set("inspector-info-pause",
            InspectorInfoNotice.IsVisible && !InspectorInfoNoticeActions.IsVisible
            && InspectorInfoNoticeText.Text == Texts.T("detail.infoSessionPaused"));
        InspectorThreadInfo.Width = _inspectorInfoTall ? 140 : double.NaN;
        InspectorThreadInfo.HorizontalAlignment = _inspectorInfoTall ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        FitInspectorCardActions(InspectorInfoActions, columnWidth - 24,
            [Texts.T("detail.infoOpenGallery"), Texts.T("downloads.completed.showInArchive"), Texts.T("detail.infoExportHtml")],
            [Texts.T("workview.overview.page.gallery"), Texts.T("nav.archive"), "HTML…"]);
        FitInspectorCardActions(InspectorInfoWatchActions, columnWidth - 24,
            [Texts.T("detail.infoMediaRulesAction"), Texts.T("detail.infoGlobalCheckSettings")],
            [Texts.T("detail.infoMediaRulesAction"), Texts.T("detail.watchSettings")]);
    }

    private static void FitInspectorCardActions(EqualWidthWrapPanel panel, double width, string[] full, string[] compact)
    {
        Button[] buttons = panel.Children.OfType<Button>().ToArray();
        int count = buttons.Count(button => button.IsVisible);
        if (count == 0) return;
        foreach (var (index, button) in buttons.Index())
            if (button.Content is IconLabel label && label.Label is TextBlock text) text.Text = full[index];
        bool Fits() => count * buttons.Where(button => button.IsVisible)
            .Select(button => button.Content is IconLabel label ? Math.Max(32, label.WidthForLabel(true) + 10) : 32)
            .Max() + (count - 1) * WorkspaceMetrics.Space8 <= width;
        bool show = Fits();
        if (!show)
        {
            foreach (var (index, button) in buttons.Index())
                if (button.Content is IconLabel label && label.Label is TextBlock text) text.Text = compact[index];
            show = Fits();
        }
        foreach (Button button in buttons)
            if (button.Content is IconLabel label) label.ShowLabel = show;
        panel.MinColumns = count;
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
