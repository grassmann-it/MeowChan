using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan;

// The context menu of the source table: right-click on a row, the Menu key or Shift+F10 on the selected row of the table (wide
// layout) or on an entry of the compact list (narrow layout). The row is the one under the pointer, else the selected or focused one.
public partial class StatisticsPage
{
    private ContextMenuHost? _gridMenu, _compactMenu;

    private void InitializeRowMenus()
    {
        ContextMenuTarget gridTarget = new(StatisticsGrid);
        _gridMenu = new ContextMenuHost(StatisticsGrid, () => ComposeRowMenu(StatisticsGrid, gridTarget.IsPointer
            ? gridTarget.Find<DataGridRow>()?.DataContext as StatisticsRow : StatisticsGrid.SelectedItem as StatisticsRow), () => StatisticsGrid.Focus());
        ContextMenuTarget compactTarget = new(StatisticsCompactList);
        _compactMenu = new ContextMenuHost(StatisticsCompactList, () => ComposeRowMenu(StatisticsCompactList,
            compactTarget.Find<Expander>()?.DataContext as StatisticsRow), () => { if (!TryFocusCompactRow()) FocusReset(); });
        // Interaction audit 1.1.0: Ctrl/Cmd+C on the selected or focused row is the menu's "Copy row" (tunnel: before the table copies its cell texts).
        StatisticsGrid.AddHandler(KeyDownEvent, OnStatisticsGridCopyKey, RoutingStrategies.Tunnel);
        StatisticsCompactList.AddHandler(KeyDownEvent, OnStatisticsCompactCopyKey, RoutingStrategies.Tunnel);
    }

    private void OnStatisticsGridCopyKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _ended || ShortcutService.IsCapturing
            || !MainWindow.IsListCommandSource(e.Source, StatisticsGrid)) return;
        if (StatisticsGrid.SelectedItem is StatisticsRow row)
        {
            TryHandleStatisticsCopyKey(StatisticsGrid, row, e);
            return;
        }
        if (_rows.Count > 0 && CommandBindings.Matches(e, StatisticsRowMenu.CopyTable))
        {
            e.Handled = true;
            int retention = _last?.RetentionDays ?? Config.StatsRetentionDaysDefault;
            OpenActions.Start(() => CopyMenuTextAsync(StatisticsGrid, StatisticsRowMenu.TableText(_rows, retention)), StatisticsRowMenu.CopyTable);
        }
    }

    private void OnStatisticsCompactCopyKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _ended || ShortcutService.IsCapturing
            || FindCompactCommandRow(e.Source, e.Key) is not StatisticsRow row) return;
        TryHandleStatisticsCopyKey(StatisticsCompactList, row, e);
    }

    private void TryHandleStatisticsCopyKey(Control owner, StatisticsRow row, KeyEventArgs e)
    {
        if (CommandBindings.Matches(e, StatisticsRowMenu.CopyRow))
        {
            e.Handled = true;
            int retention = _last?.RetentionDays ?? Config.StatsRetentionDaysDefault;
            _ = CopyMenuTextAsync(owner, StatisticsRowMenu.RowText(row, retention));
            return;
        }
        if (!row.IsTotal && CommandBindings.Matches(e, StatisticsRowMenu.CopySource))
        {
            e.Handled = true;
            OpenActions.Start(() => CopyMenuTextAsync(owner, row.Name), "statistics.copy-source");
            return;
        }
        if (CommandBindings.Matches(e, StatisticsRowMenu.CopyTable))
        {
            e.Handled = true;
            int retention = _last?.RetentionDays ?? Config.StatsRetentionDaysDefault;
            OpenActions.Start(() => CopyMenuTextAsync(owner, StatisticsRowMenu.TableText(_rows, retention)), StatisticsRowMenu.CopyTable);
        }
    }

    private StatisticsRow? FindCompactCommandRow(object? source, Key key)
    {
        if (source is not Visual visual || CommandRouter.IsNativeInput(source, key)) return null;
        Expander? expander = null;
        bool insideList = false;
        foreach (Visual node in visual.GetSelfAndVisualAncestors())
        {
            if (ReferenceEquals(node, StatisticsCompactList)) { insideList = true; break; }
            if (node is Expander candidate && expander == null) expander = candidate;
        }
        if (!insideList || expander == null) return null;
        foreach (Visual node in visual.GetSelfAndVisualAncestors())
        {
            if (ReferenceEquals(node, expander)) break;
            if (PointerFocusReclaim.IsTextInput(node) || node is SelectableTextBlock or MenuItem or Slider or TabItem) return null;
            if (node is Button button && !ReferenceEquals(button.TemplatedParent, expander)) return null;
        }
        return expander.DataContext as StatisticsRow;
    }

    /// <summary>The menu hosts of the table and of the compact list; read by the smokes.</summary>
    internal ContextMenuHost? TableMenuHost => _gridMenu;
    internal ContextMenuHost? CompactMenuHost => _compactMenu;

    /// <summary>The menu of a row as the page would open it now (null when there is no row or the page ended); also the test seam.</summary>
    internal ContextMenuBuilder? ComposeRowMenu(Control owner, StatisticsRow? row)
    {
        if (_ended || row == null) return null;
        if (ReferenceEquals(owner, StatisticsGrid) && !ReferenceEquals(StatisticsGrid.SelectedItem, row)) StatisticsGrid.SelectedItem = row;
        int retention = _last?.RetentionDays ?? Config.StatsRetentionDaysDefault;
        return StatisticsRowMenu.Compose(row.Name, row.IsTotal, _hub != null && !_resetting,
            copyRow: () => _ = CopyMenuTextAsync(owner, StatisticsRowMenu.RowText(row, retention)),
            copySource: () => _ = CopyMenuTextAsync(owner, row.Name),
            copyTable: () => OpenActions.Start(() => CopyMenuTextAsync(owner, StatisticsRowMenu.TableText(_rows, retention)), StatisticsRowMenu.CopyTable),
            reset: OpenConfirmation);
    }

    private async System.Threading.Tasks.Task CopyMenuTextAsync(Control owner, string text)
    {
        if (await MenuClipboard.CopyAsync(owner, text)) return;
        if (_ended) return;
        // The reset result's line is the page's one transient message.
        StatisticsStatus.Text = Texts.T("ctxmenu.copyFailed");
        ResetStatusPanel.IsVisible = true;
        _statusHide?.Dispose();
        _statusHide = Avalonia.Threading.DispatcherTimer.RunOnce(() => ResetStatusPanel.IsVisible = false, TimeSpan.FromSeconds(5));
    }

}
