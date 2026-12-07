using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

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
        Grid.SetColumnSpan(InspectorTitle, singleLine ? 1 : 4);
        Grid.SetRow(InspectorSource, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorSource, singleLine ? 1 : 0);
        Grid.SetRow(InspectorStatusChip, singleLine ? 0 : 1);
        Grid.SetColumn(InspectorStatusChip, singleLine ? 2 : 1);
        Grid.SetRow(InspectorActionRow, singleLine ? 0 : 2);
        Grid.SetColumn(InspectorActionRow, singleLine ? 3 : 0);
        Grid.SetColumnSpan(InspectorActionRow, singleLine ? 1 : 4);
        InspectorSelectionHeader.RowSpacing = singleLine ? 0 : WorkspaceMetrics.Space4;
        InspectorSource.IsVisible = InspectorSource.Text?.Length > 0 && (!singleLine || width >= 920) && !_downloadsDetailsBar;
        InspectorSource.MaxWidth = singleLine ? 146 : double.PositiveInfinity;
        InspectorTitle.MinWidth = singleLine ? 120 : 0;

        double chrome = _downloadsDetailsAtBottom ? (_downloadsDetailsFullHeight ? 170 : 96) : 32;
        double source = singleLine && InspectorSource.IsVisible ? 152 : 0;
        double actionBudget = Math.Max(170, width - chrome - source - 20 - 120 - 160 - 18);
        if (_downloadsDetailsAtBottom && width < 850) actionBudget = Math.Min(actionBudget, 310);
        InspectorActionRow.MaxWidth = singleLine ? actionBudget : double.PositiveInfinity;
        InspectorActionRow.PreferOptionalLabels = singleLine;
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
        Panel statisticsHost = tabsHaveStatistics ? InspectorTabStatistics : InspectorLegacyStatistics;
        if (!ReferenceEquals(InspectorStatistics.Parent, statisticsHost))
        {
            (InspectorStatistics.Parent as Panel)?.Children.Remove(InspectorStatistics);
            statisticsHost.Children.Add(InspectorStatistics);
        }
        InspectorProgress.TextWrapping = tabsHaveStatistics ? TextWrapping.NoWrap : TextWrapping.Wrap;
        InspectorProgress.TextAlignment = tabsHaveStatistics ? TextAlignment.Right : TextAlignment.Left;
        InspectorProgress.MaxLines = tabsHaveStatistics ? 1 : 2;
        InspectorLegacyStatistics.IsVisible = !tabsHaveStatistics && !_downloadsDetailsBar;
        InspectorPreviewTabs.MaxWidth = Math.Max(80, width - 58);
    }
}
