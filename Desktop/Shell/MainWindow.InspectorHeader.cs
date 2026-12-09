using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _inspectorSingleLineHead;
    private DeferredLayoutUpdate? _inspectorHeaderLayoutUpdate;

    private void OnInspectorSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) QueueInspectorHeaderLayout();
    }

    private void QueueInspectorHeaderLayout() => (_inspectorHeaderLayoutUpdate ??= new(() =>
    {
        if (_workspaceInitialized && !_isClosing) ArrangeInspectorHeader();
    })).Request();

    private void ArrangeInspectorHeader()
    {
        if (InspectorMoreActions.Flyout?.IsOpen == true) return;
        double width = InspectorLayout.Bounds.Width;
        bool singleLine = _downloadsDetailsBar || (_downloadsDetailsAtBottom && width >= DetailsDockRules.SingleLineHeadWidth);
        bool formChanged = _inspectorSingleLineHead != singleLine;
        _inspectorSingleLineHead = singleLine;
        InspectorHeader.Height = singleLine ? DetailsDockRules.Head - 2 : double.NaN;
        // The second row can also use the space beneath the close button.
        Size buttons = InspectorHeaderButtons.Bounds.Size;
        double buttonsWidth = buttons.Width > 0 ? buttons.Width : WorkspaceMetrics.InputHeight;
        Grid.SetColumnSpan(InspectorSelection, singleLine ? 1 : 2);
        InspectorSelection.Margin = singleLine ? default : new Thickness(0, 0, InspectorHeadEndInset, WorkspaceMetrics.Space4);
        InspectorTitleRow.Margin = singleLine ? new Thickness(0, 0, WorkspaceMetrics.Space4, 0)
            : new Thickness(0, 0, Math.Max(0, buttonsWidth - InspectorHeadEndInset) + WorkspaceMetrics.Space4, 0);
        // The title and status share one chrome row. Their changing text must not move the
        // actions and tabs below it. The buttons still determine the height at each UI scale.
        InspectorSelectionHeader.RowDefinitions[0].Height = singleLine ? GridLength.Auto
            : new GridLength(Math.Max(buttons.Height, WorkspaceMetrics.InputHeight));
        Grid.SetColumnSpan(InspectorTitleRow, singleLine ? 1 : 3);
        Grid.SetRow(InspectorActionRow, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorActionRow, singleLine ? 2 : 0);
        Grid.SetColumnSpan(InspectorActionRow, singleLine ? 1 : 2);
        InspectorSelectionHeader.RowSpacing = singleLine ? 0 : WorkspaceMetrics.Space4;
        Grid.SetRow(InspectorBarStatistics, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorBarStatistics, singleLine ? 1 : 2);
        double chrome = _downloadsDetailsAtBottom ? (_downloadsDetailsFullHeight ? 170 : 96) : 32;
        double source = singleLine && !_downloadsDetailsBar && !string.IsNullOrEmpty(InspectorSource.Text)
            ? InspectorSource.MaxWidth + InspectorSource.Margin.Left : 0;
        double barSummary = _downloadsDetailsBar && InspectorSelection.IsVisible ? 106 : 0;
        double favoriteWidth = InspectorFavoriteWidth();
        double actionBudget = Math.Max(170, width - chrome - source - barSummary - 20 - InspectorTitleMinimumWidth
            - InspectorStatusBudget - favoriteWidth - 24);
        if (_downloadsDetailsAtBottom && width < 850) actionBudget = Math.Min(actionBudget, 310);
        bool coreActionsOptional = !singleLine || _downloadsDetailsBar;
        InspectorActionRow.PreferOptionalLabels = !coreActionsOptional;
        if (ActionLabelRow.GetOptional(InspectorReadPosts) != coreActionsOptional)
        {
            foreach (Button action in new[] { InspectorReadPosts, InspectorPauseButton, InspectorCheckButton })
            {
                ActionLabelRow.SetOptional(action, coreActionsOptional);
                action.IsVisible = ActionLabelRow.GetOffered(action);
            }
        }
        if (formChanged) PresentInspectorPause();

        // The expanded one-line head leaves the numbers to the tab row.
        MoveInspectorControl(InspectorCondensedStatistics, singleLine && !_downloadsDetailsBar ? InspectorTabStatistics : InspectorBarStatistics);
        ArrangeInspectorSource();
        ArrangeInspectorTabs();
        RefreshInspectorCondensedStatistics();
        if (_downloadsDetailsBar && InspectorCondensedStatistics.IsVisible)
        {
            double progressWidth = MeasureInspectorHeaderText(InspectorCondensedStatistics.Text!, InspectorCondensedStatistics);
            double statusWidth = InspectorStatusChip.IsVisible ? InspectorStatusWidth() : 0;
            double room = width - InspectorHeader.Margin.Left - InspectorHeader.Margin.Right - buttonsWidth
                - progressWidth - InspectorBarStatistics.Margin.Left - statusWidth - InspectorTitleRow.Margin.Right - favoriteWidth;
            actionBudget = Math.Clamp(room, WorkspaceMetrics.InputHeight, actionBudget);
        }
        InspectorActionRow.MaxWidth = singleLine ? actionBudget : double.PositiveInfinity;
    }

    private const double InspectorHeadEndInset = 4, InspectorTabSegmentWidth = 112, InspectorTitleMinimumWidth = 120;
    private const double InspectorStatusBudget = 180;

    private double InspectorFavoriteWidth() => InspectorThreadFavorite.IsVisible
        ? InspectorThreadFavorite.Width + InspectorThreadFavorite.Margin.Right : 0;

    private void ArrangeInspectorSource()
    {
        TextBlock source = InspectorSource;
        double favoriteWidth = InspectorFavoriteWidth();
        double width = InspectorTitleRow.Bounds.Width;
        double titleMinimum = Math.Min(InspectorTitleMinimumWidth - favoriteWidth, Math.Max(0, width - favoriteWidth) / 2);
        InspectorStatusChip.MaxWidth = favoriteWidth > 0 && width > 0
            ? Math.Max(0, width - favoriteWidth - titleMinimum - InspectorStatusChip.Margin.Left)
            : double.PositiveInfinity;
        if (_downloadsDetailsBar || string.IsNullOrEmpty(source.Text))
        {
            source.IsVisible = false;
            return;
        }

        double statusWidth = InspectorStatusChip.IsVisible ? InspectorStatusWidth() : 0;
        double sourceWidth = Math.Min(source.MaxWidth, MeasureInspectorHeaderText(source.Text, source)) + source.Margin.Left;
        double titleWidth = Math.Min(InspectorTitleMinimumWidth, MeasureInspectorHeaderText(InspectorTitle.Text ?? string.Empty, InspectorTitle));
        source.IsVisible = width >= statusWidth + sourceWidth + titleWidth + favoriteWidth;
    }

    private double InspectorStatusWidth()
    {
        Border pill = InspectorStatusChip;
        double text = Math.Max(InspectorStatus.MinWidth, MeasureInspectorHeaderText(InspectorStatus.Text ?? string.Empty, InspectorStatus));
        return text + pill.Padding.Left + pill.Padding.Right + pill.BorderThickness.Left + pill.BorderThickness.Right + pill.Margin.Left;
    }

    /// <summary>
    /// Gives every visible detail tab the same width: the whole row beside the settings button under the stacked head, a fixed
    /// segment width beside the statistics under the one-line head.
    /// </summary>
    private void ArrangeInspectorTabs()
    {
        double width = InspectorLayout.Bounds.Width;
        bool statistics = _inspectorSingleLineHead && !_downloadsDetailsBar;
        int tabs = Math.Max(1, VisibleInspectorTabs().Length);
        GridLength segments = GridLength.Star;
        if (statistics)
        {
            double statsWidth = InspectorCondensedStatistics.IsVisible ? InspectorCondensedStatistics.MinWidth
                + InspectorTabStatistics.Margin.Left + InspectorTabStatistics.Margin.Right : 0;
            double retryWidth = InspectorTabProblemActions.IsVisible ? InspectorTabProblemActions.Bounds.Width : 0;
            double settingsWidth = InspectorMediaSettings.Bounds.Width + InspectorMediaSettings.Margin.Left + InspectorMediaSettings.Margin.Right;
            double layoutWidth = InspectorMediaLayoutToggle.IsVisible
                ? InspectorMediaLayoutToggle.Bounds.Width + InspectorMediaLayoutToggle.Margin.Left + InspectorMediaLayoutToggle.Margin.Right : 0;
            double room = width - InspectorPreviewHeader.Margin.Left - InspectorPreviewHeader.Margin.Right
                - statsWidth - retryWidth - settingsWidth - layoutWidth;
            segments = new GridLength(Math.Min(Math.Min(tabs * InspectorTabSegmentWidth, Math.Max(80, width / 2)), Math.Max(0, room)));
        }
        if (InspectorTabsLayout.ColumnDefinitions[0].Width != segments) InspectorTabsLayout.ColumnDefinitions[0].Width = segments;
        GridLength rest = statistics ? GridLength.Star : new GridLength(0);
        if (InspectorTabsLayout.ColumnDefinitions[1].Width != rest) InspectorTabsLayout.ColumnDefinitions[1].Width = rest;
    }

    private static void MoveInspectorControl(Control control, Panel host)
    {
        if (ReferenceEquals(control.Parent, host)) return;
        (control.Parent as Panel)?.Children.Remove(control);
        host.Children.Add(control);
    }

    private string[] _inspectorStatsParts = [];
    private string? _inspectorStatsShort;
    private string? _inspectorStatsDetails;

    private static string FormatInspectorCount(long count) => count.ToString("N0", Texts.Culture);

    private static double MeasureInspectorHeaderText(string text, TextBlock block)
    {
        if (text.Length == 0) return 0;
        var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
        using TextLayout layout = new(text, typeface, block.FontSize, foreground: null, textWrapping: TextWrapping.NoWrap,
            flowDirection: block.FlowDirection, letterSpacing: block.LetterSpacing, fontFeatures: block.FontFeatures);
        return Math.Ceiling(layout.Width);
    }

    private void RefreshInspectorCondensedStatistics()
    {
        TextBlock block = InspectorCondensedStatistics;
        bool watcher = IsDownloadsWatcherTab;
        bool hasStatistics = watcher ? SelectedDownloadsWatcher is not null : GetWorkspaceSelection() is ThreadRow;
        bool wasVisible = block.IsVisible;
        block.IsVisible = hasStatistics && _inspectorStatsParts.Length > 0;
        bool inTabRow = _inspectorSingleLineHead && !_downloadsDetailsBar;
        InspectorBarStatistics.IsVisible = block.IsVisible && !inTabRow;
        if (!block.IsVisible || _inspectorStatsShort is not { } brief)
        {
            if (inTabRow && wasVisible) ArrangeInspectorTabs();
            return;
        }

        List<string> parts = new(_inspectorStatsParts);
        if (GetWorkspaceSelection() is ThreadRow row && SelectedThreads().Length == 1)
        {
            if (_inspectorThreadInfoKey?.Thread.Watch == row.WatchId && _inspectorThreadInfoKey?.Thread.Thread == row.Snapshot.Id)
            {
                if (_inspectorThreadFacts?.PostCount is int count)
                    parts.Add(Texts.T("detail.dock.posts", FormatInspectorCount(count)));
                if (!string.IsNullOrWhiteSpace(InspectorInfoStorage.Text) && InspectorInfoStorage.Text != "—")
                    parts.Add(InspectorInfoStorage.Text);
            }
            if (row.NextCheckText.Length > 0 && TimestampText.Detail(row.Snapshot.NextCheckAtUtc) is { } nextCheck)
                parts.Add(Texts.T("detail.infoNextCheck") + " " + nextCheck);
        }

        SetInspectorTip(block, watcher ? _inspectorStatsDetails : string.Join(" · ", parts) + Environment.NewLine + _inspectorStatsDetails);
        double minimum = MeasureInspectorHeaderText(brief, block);
        double budget = Math.Min(InspectorLayout.Bounds.Width - 420, _downloadsDetailsBar ? 100 : 320);
        if (inTabRow) budget = Math.Min(budget, InspectorTabStatistics.Bounds.Width);
        double available = Math.Max(minimum, budget);
        bool minimumChanged = block.MinWidth != minimum;
        block.MinWidth = minimum;
        block.MaxWidth = available;
        if (inTabRow && (minimumChanged || !wasVisible)) ArrangeInspectorTabs();

        string visible = brief;
        for (int count = 1; count <= parts.Count; count++)
        {
            string candidate = string.Join(" · ", parts.Take(count));
            if (MeasureInspectorHeaderText(candidate, block) > available) break;
            visible = candidate;
        }
        SetInspectorText(block, visible);
    }
}
