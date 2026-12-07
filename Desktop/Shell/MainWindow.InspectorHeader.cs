using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _inspectorSingleLineHead;

    private void OnInspectorSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ArrangeInspectorHeader();
    }

    private void ArrangeInspectorHeader()
    {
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
        InspectorSelectionHeader.RowDefinitions[0].MinHeight = singleLine ? 0 : Math.Max(buttons.Height, WorkspaceMetrics.InputHeight);
        Grid.SetColumnSpan(InspectorTitleRow, singleLine ? 1 : 3);
        Grid.SetRow(InspectorActionRow, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorActionRow, singleLine ? 2 : 0);
        Grid.SetColumnSpan(InspectorActionRow, singleLine ? 1 : 2);
        InspectorSelectionHeader.RowSpacing = singleLine ? 0 : WorkspaceMetrics.Space4;
        Grid.SetRow(InspectorBarStatistics, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorBarStatistics, singleLine ? 1 : 2);
        // Leave space for the actions, even when the progress summary or Problems label is long.
        double progressWidth = Math.Clamp(width - 420, InspectorProblemsChip.IsVisible ? 144 : 72, 320);
        InspectorBarStatistics.MaxWidth = singleLine ? 100 : progressWidth;
        InspectorBarStatistics.Width = singleLine ? double.NaN : progressWidth;
        InspectorSource.IsVisible = InspectorSource.Text?.Length > 0 && !_downloadsDetailsBar;

        double chrome = _downloadsDetailsAtBottom ? (_downloadsDetailsFullHeight ? 170 : 96) : 32;
        double source = singleLine && InspectorSource.IsVisible ? InspectorSource.MaxWidth + 6 : 0;
        double barSummary = _downloadsDetailsBar && InspectorSelection.IsVisible ? 106 : 0;
        double actionBudget = Math.Max(170, width - chrome - source - barSummary - 20 - 120 - InspectorStatusChip.MaxWidth - 24);
        if (_downloadsDetailsAtBottom && width < 850) actionBudget = Math.Min(actionBudget, 310);
        InspectorActionRow.MaxWidth = singleLine ? actionBudget : double.PositiveInfinity;
        InspectorActionRow.PreferOptionalLabels = singleLine;
        bool watcherActionsInHead = _downloadsDetailsAtBottom && singleLine;
        MoveInspectorControl(DownloadsWatcherPrimaryActions, watcherActionsInHead
            ? DownloadsWatcherHeaderActions : DownloadsWatcherBodyActions);
        DownloadsWatcherPrimaryActions.MaxWidth = watcherActionsInHead ? 320 : double.PositiveInfinity;
        if (IsDownloadsWatcherTab && DownloadsWatcherHeading.IsVisible)
            DownloadsWatcherActions.IsVisible = !watcherActionsInHead && !_downloadsDetailsBar;
        if (formChanged)
        {
            foreach (Button action in new[] { InspectorReadPosts, InspectorPauseButton, InspectorCheckButton })
            {
                ActionLabelRow.SetOptional(action, !singleLine);
                action.IsVisible = ActionLabelRow.GetOffered(action);
            }
            PresentInspectorPause();
        }

        // The compact progress stands beside the actions in the stacked head and in the collapsed bar; the one-line head
        // leaves it to the tab row. The collapsed bar shows the text alone, the other two also the problems chip.
        if (_downloadsDetailsBar)
        {
            MoveInspectorControl(InspectorStatistics, InspectorTabStatistics);
            MoveInspectorControl(InspectorCondensedStatistics, InspectorBarStatistics);
        }
        else
        {
            MoveInspectorControl(InspectorCondensedStatistics, InspectorStatistics);
            MoveInspectorControl(InspectorStatistics, singleLine ? InspectorTabStatistics : InspectorBarStatistics);
        }
        InspectorBarStatistics.IsVisible = _downloadsDetailsBar ? _inspectorStatsParts.Length > 0
            : !singleLine && (_inspectorStatsParts.Length > 0 || InspectorProblemsChip.IsVisible);
        ArrangeInspectorTabs();
        RefreshInspectorCondensedStatistics();
    }

    private const double InspectorHeadEndInset = 4, InspectorTabSegmentWidth = 112;

    /// <summary>
    /// Gives every visible detail tab the same width: the whole row beside the settings button under the stacked head, a fixed
    /// segment width beside the statistics under the one-line head.
    /// </summary>
    private void ArrangeInspectorTabs()
    {
        double width = InspectorLayout.Bounds.Width;
        bool statistics = _inspectorSingleLineHead && !_downloadsDetailsBar;
        int tabs = Math.Max(1, VisibleInspectorTabs().Length);
        GridLength segments = statistics
            ? new GridLength(Math.Min(tabs * InspectorTabSegmentWidth, Math.Max(80, width / 2)))
            : GridLength.Star;
        if (InspectorTabsLayout.ColumnDefinitions[0].Width != segments) InspectorTabsLayout.ColumnDefinitions[0].Width = segments;
        GridLength rest = statistics ? GridLength.Star : new GridLength(0);
        if (InspectorTabsLayout.ColumnDefinitions[1].Width != rest) InspectorTabsLayout.ColumnDefinitions[1].Width = rest;
    }

    private static void MoveInspectorControl(Control control, Panel host)
    {
        if (ReferenceEquals(control.Parent, host)) return;
        (control.Parent as Panel)?.Children.Remove(control);
        if (host is ShrinkRowPanel) host.Children.Insert(1, control);
        else host.Children.Add(control);
    }

    private string[] _inspectorStatsParts = [];
    private string? _inspectorStatsShort;

    private void RefreshInspectorCondensedStatistics()
    {
        TextBlock block = InspectorCondensedStatistics;
        bool thread = !IsDownloadsWatcherTab && GetWorkspaceSelection() is ThreadRow;
        block.IsVisible = thread && _inspectorStatsParts.Length > 0;
        if (!block.IsVisible) return;

        List<string> parts = new(_inspectorStatsParts);
        if (GetWorkspaceSelection() is ThreadRow row && SelectedThreads().Length == 1)
        {
            if (_inspectorThreadInfoKey?.Thread.Watch == row.WatchId && _inspectorThreadInfoKey?.Thread.Thread == row.Snapshot.Id)
            {
                if (_inspectorThreadFacts?.PostCount is int count)
                    parts.Add(Texts.T("detail.dock.posts", count));
                if (!string.IsNullOrWhiteSpace(InspectorInfoStorage.Text) && InspectorInfoStorage.Text != "—")
                    parts.Add(InspectorInfoStorage.Text);
            }
            if (row.NextCheckText.Length > 0 && TimestampText.Detail(row.Snapshot.NextCheckAtUtc) is { } nextCheck)
                parts.Add(Texts.T("detail.infoNextCheck") + " " + nextCheck);
        }

        SetInspectorTip(block, string.Join(" · ", parts));
        double chip = InspectorProblemsChip.IsVisible ? InspectorProblemsChip.Bounds.Width + WorkspaceMetrics.Space4 : 0;
        double available = _downloadsDetailsBar ? InspectorBarStatistics.MaxWidth
            : _inspectorSingleLineHead ? InspectorTabStatistics.Bounds.Width - chip : InspectorBarStatistics.MaxWidth - chip;
        string visible = parts[0];
        if (available > 0)
        {
            var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
            // The stacked head at its narrowest has room for the numbers only ("96/96"); the tooltip keeps the words.
            if (!_inspectorSingleLineHead && _inspectorStatsShort is { } brief && new FormattedText(visible, Texts.Culture,
                    block.FlowDirection, typeface, block.FontSize, Brushes.Transparent).Width > available)
                visible = brief;
            for (int count = 2; count <= parts.Count; count++)
            {
                string candidate = string.Join(" · ", parts.Take(count));
                var text = new FormattedText(candidate, Texts.Culture, block.FlowDirection, typeface, block.FontSize, Brushes.Transparent);
                if (text.Width > available) break;
                visible = candidate;
            }
        }
        SetInspectorText(block, visible);
    }
}
