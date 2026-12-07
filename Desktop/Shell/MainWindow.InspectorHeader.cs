using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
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
        bool singleLine = width >= DetailsDockRules.SingleLineHeadWidth || _downloadsDetailsBar;
        bool formChanged = _inspectorSingleLineHead != singleLine;
        _inspectorSingleLineHead = singleLine;
        InspectorHeader.Height = singleLine ? DetailsDockRules.Head - 2 : double.NaN;
        InspectorTitle.TextWrapping = singleLine ? TextWrapping.NoWrap : TextWrapping.Wrap;
        InspectorTitle.MaxLines = singleLine ? 1 : 2;
        InspectorTitle.Margin = singleLine ? default : new Thickness(0, 4, 0, 0);
        Grid.SetColumnSpan(InspectorTitle, singleLine ? 1 : 5);
        if (formChanged)
        {
            if (singleLine) InspectorTitle.Height = double.NaN;
            else InspectorTitle[!HeightProperty] = new DynamicResourceExtension("Workspace.LineHeight.BodyTwoLines");
        }
        Grid.SetRow(InspectorSource, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorSource, singleLine ? 1 : 0);
        Grid.SetRow(InspectorStatusChip, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorStatusChip, singleLine ? 2 : 1);
        Grid.SetRow(InspectorActionRow, singleLine ? 0 : 2);
        Grid.SetColumn(InspectorActionRow, singleLine ? 4 : 0);
        Grid.SetColumnSpan(InspectorActionRow, singleLine ? 1 : 5);
        InspectorSelectionHeader.RowSpacing = singleLine ? 0 : WorkspaceMetrics.Space4;
        InspectorSource.IsVisible = InspectorSource.Text?.Length > 0 && (!singleLine || width >= 920) && !_downloadsDetailsBar;
        InspectorSource.MaxWidth = singleLine ? 146 : double.PositiveInfinity;
        InspectorTitle.MinWidth = singleLine ? 120 : 0;

        double chrome = _downloadsDetailsAtBottom ? (_downloadsDetailsFullHeight ? 170 : 96) : 32;
        double source = singleLine && InspectorSource.IsVisible ? 152 : 0;
        double barSummary = _downloadsDetailsBar && InspectorSelection.IsVisible ? 106 : 0;
        double actionBudget = Math.Max(170, width - chrome - source - barSummary - 20 - 120 - 160 - 24);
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

        bool tabsHaveStatistics = width >= 480;
        MoveInspectorControl(InspectorStatistics, tabsHaveStatistics ? InspectorTabStatistics : InspectorLegacyStatistics);
        MoveInspectorControl(InspectorCondensedStatistics, _downloadsDetailsBar ? InspectorBarStatistics : InspectorStatistics);
        InspectorProgress.IsVisible = !tabsHaveStatistics && _inspectorStatsParts.Length > 0;
        InspectorBarStatistics.IsVisible = _downloadsDetailsBar && _inspectorStatsParts.Length > 0;
        InspectorLegacyStatistics.IsVisible = !tabsHaveStatistics && !_downloadsDetailsBar;
        InspectorTabsLayout.ColumnDefinitions[0].Width = tabsHaveStatistics ? GridLength.Auto : GridLength.Star;
        InspectorTabsLayout.ColumnDefinitions[1].Width = tabsHaveStatistics ? GridLength.Star : new GridLength(0);
        InspectorPreviewTabs.MaxWidth = Math.Max(80, width - 58);
        RefreshInspectorCondensedStatistics();
    }

    private static void MoveInspectorControl(Control control, Panel host)
    {
        if (ReferenceEquals(control.Parent, host)) return;
        (control.Parent as Panel)?.Children.Remove(control);
        if (host is ShrinkRowPanel) host.Children.Insert(1, control);
        else host.Children.Add(control);
    }

    private string[] _inspectorStatsParts = [];

    private void RefreshInspectorCondensedStatistics()
    {
        TextBlock block = InspectorCondensedStatistics;
        bool thread = !IsDownloadsWatcherTab && GetWorkspaceSelection() is ThreadRow;
        block.IsVisible = thread && _inspectorStatsParts.Length > 0
            && (_downloadsDetailsBar || InspectorLayout.Bounds.Width >= 480);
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
        double available = _downloadsDetailsBar ? InspectorBarStatistics.MaxWidth : InspectorTabStatistics.Bounds.Width
            - (InspectorProblemsChip.IsVisible ? InspectorProblemsChip.Bounds.Width + WorkspaceMetrics.Space4 : 0);
        string visible = parts[0];
        if (available > 0)
        {
            var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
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
