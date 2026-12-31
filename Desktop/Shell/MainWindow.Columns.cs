using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private const string DownloadsDetailsViewId = "downloads.view.details";
    private const string DownloadsViewCommand = "downloads.view";
    private readonly TextBlock _downloadsViewLabel = new();
    private ViewFlyout _downloadsView = null!;
    private string DownloadsViewGrid => IsDownloadsWatcherTab ? WatcherGridName : DownloadsTabs.SelectedIndex == 1 ? "BoardsDataGrid" : "ThreadsDataGrid";

    internal ViewFlyout DownloadsView => _downloadsView;

    private void InitializeDownloadsView()
    {
        _downloadsView = new("DownloadsViewFlyout", ReadDownloadsView, ApplyDownloadsView, "view.allSettings",
            () => ShowSettingsAt(nameof(Config.LocalMediaPreviewPrivacyDownloads)));
        PopupToggle.Prepare(DownloadsColumnsButton);
        ViewFlyout.SetTrigger(DownloadsColumnsButton, _downloadsViewLabel, WorkspaceMetrics.IconTextGap);
        _downloadsView.Flyout.Opened += (_, _) => PopupToggle.Present(DownloadsColumnsButton, true);
        _downloadsView.Flyout.Closed += (_, _) => PopupToggle.Present(DownloadsColumnsButton, false);
        _downloadsView.Surface.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!MatchesDownloadsView(e) && !DownloadsMatches(e, "table.choose-columns")) return;
            e.Handled = true;
            _downloadsView.Hide();
        }, RoutingStrategies.Tunnel);
    }

    private void LocalizeDownloadsColumnsButton()
    {
        if (!_workspaceInitialized) return;
        ViewFlyout.LocalizeTrigger(DownloadsColumnsButton, _downloadsViewLabel, DownloadsViewCommand, "downloads");
    }

    private bool CanOpenDownloadsView => DownloadsColumnsButton.IsVisible &&
        (DownloadsColumnsButton.IsEffectivelyVisible || WorkspaceListActions.IsInOverflow(DownloadsColumnsButton)
            && WorkspaceListActions.More is { IsEffectivelyVisible: true });

    private static bool IsDownloadsViewChord(KeyEventArgs e) => e.Key == Key.V &&
        (ShortcutService.Current.Platform == ShortcutPlatform.MacOS
            ? e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Meta)
            : e.KeyModifiers == KeyModifiers.Alt);

    private static bool MatchesDownloadsView(KeyEventArgs e) => !ShortcutService.IsCapturing
        && (IsDownloadsViewChord(e) && !TextComposition.IsComposing(e.Source)
            ? ShortcutService.Current.Matches(e, DownloadsViewCommand, "downloads")
            : DownloadsMatches(e, DownloadsViewCommand));

    private void ToggleDownloadColumnsFromShortcut()
    {
        if (_isClosing || _selectedPage != WorkspacePage.Downloads || !CanOpenDownloadsView) return;
        if (_downloadsView.IsOpen)
        {
            _downloadsView.Hide();
            return;
        }
        Control anchor = DownloadsColumnsButton;
        if (WorkspaceListActions.OverflowHost?.Children.Contains(DownloadsColumnsButton) == true &&
            WorkspaceListActions.More is { } more)
        {
            more.IsChecked = false;
            anchor = more;
        }
        _downloadsView.Show(anchor);
    }

    private void InitializeDownloadHeaderMenus()
    {
        WorkspaceListActions.OverflowKeyDown += (_, e) =>
        {
            if (ShortcutService.IsCapturing || !CanOpenDownloadsView
                || !CanExecuteShellPowerCommand(e.Source, e.Key)
                || !MatchesDownloadsView(e) && !DownloadsMatches(e, "table.choose-columns")) return;
            e.Handled = true;
            ToggleDownloadColumnsFromShortcut();
        };
        foreach (string gridName in new[] { "ThreadsDataGrid", "BoardsDataGrid" })
        {
            DataGrid grid = WorkspaceControl<DataGrid>(gridName);
            grid.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (!ContextClick.IsPress(e, grid) || _isClosing || !_restoreCompleted || !DownloadsColumnsButton.IsVisible) return;
                if ((e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<DataGridColumnHeader>().Any() != true) return;
                e.Handled = true;
                ToggleDownloadColumnsFromShortcut();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }

    private ReaderMediaSidebar? InspectorInfoTarget => ActiveInspectorTab switch
    {
        InspectorDetailTab.Media => InspectorMediaStage,
        InspectorDetailTab.Posts => InspectorSplitMedia,
        _ => null
    };

    private ViewFlyoutModel ReadDownloadsView()
    {
        LayoutMenuModel dock = DownloadsDockLayoutRows();
        string details = Texts.T("detail.title");
        List<ViewGroup> groups =
        [
            new("view.show",
            [
                ViewRow.Switch(new(LayoutMenuRowKind.Toggle, MediaInfoSections.InfoKey, Texts.T(MediaInfoSections.InfoKey))
                {
                    Checked = InspectorInfoTarget?.InfoVisible == true,
                    DisabledReason = InspectorInfoTarget == null || IsDownloadsWatcherTab ? Texts.T("view.detailsUnavailable") : null
                }),
                ViewRow.Switch(new(LayoutMenuRowKind.Toggle, DownloadsDetailsViewId, details)
                {
                    Checked = DownloadsDetailsVisible,
                    DisabledReason = DetailsToggleButton.IsVisible ? null : Texts.T("view.detailsUnavailable")
                })
            ]),
            new("view.arrange", [ViewFlyout.Placement(details, dock), ViewRow.Switch(dock.Find(MediaLayoutMenu.LockId)!)])
        ];
        if (InspectorInfoTarget is { CanConfigureAutomaticSections: true } target)
            groups[0] = groups[0] with { Rows = [.. groups[0].Rows, ViewRow.Switch(MediaInfoSections.AutomaticRow(target.AutomaticSections))] };
        groups.Add(new("view.rows",
            [
                new(Texts.T("view.columns"), ViewRowKind.Chips, IsDownloadsWatcherTab ? WatcherColumnChoices() : ReadDownloadColumns(DownloadsViewGrid), Stacked: true)
            ]));
        // All three tabs have resettable columns, even while the dock itself is locked.
        return new(groups, MediaLayoutMenu.ResetRow(locked: false));
    }

    // A dock can temporarily take the room needed for either counter. Recompute from the
    // profile on each resize so that closing the dock restores the user's column choices.
    private void FitThreadCounters(double width)
    {
        if (width <= 0) return;
        double room = width - 20; // vertical scrollbar
        var columns = ThreadsDataGrid.Columns;
        static bool Counter(DataGridColumn column) =>
            column.SortMemberPath is nameof(ThreadRow.Queued) or nameof(ThreadRow.Active);
        DataGridColumn? autoStatus = null;
        foreach (var column in columns.Where(c => c.IsVisible && !Counter(c)))
        {
            if (column.SortMemberPath == nameof(ThreadRow.Status) && column.Width.IsAuto && _statusMinimum > 0)
            {
                autoStatus = column;
                continue;
            }
            double required = column.Width.IsStar ? column.MinWidth :
                column.Width.IsAbsolute ? column.Width.Value :
                column.SortMemberPath == nameof(ThreadRow.Status) ? column.MaxWidth : column.ActualWidth;
            room -= Math.Max(column.MinWidth, required);
        }
        if (autoStatus != null)
        {
            // In a narrow split shorten the status, never a transfer count.
            double maximum = Math.Clamp(room, _statusMinimum, _statusMaximum);
            if (maximum > autoStatus.MaxWidth) autoStatus.MaxWidth = maximum;
            autoStatus.MinWidth = Math.Min(_statusContentWidth, maximum);
            autoStatus.MaxWidth = maximum;
            room -= autoStatus.MinWidth;
        }
        foreach (var column in columns.Where(Counter).OrderBy(c => c.DisplayIndex))
        {
            string key = "ThreadsDataGrid." + column.SortMemberPath;
            bool requested = WorkViewPolicy.ColumnVisible(WorkViewPolicy.DownloadColumnId("ThreadsDataGrid", column.SortMemberPath),
                ConfiguredWorkView, _config.ColumnVisibility.TryGetValue(key, out bool visible) ? visible : null);
            double required = Math.Max(column.MinWidth, column.Width.Value);
            column.IsVisible = requested && room >= required;
            if (column.IsVisible) room -= required;
        }
    }

    private LayoutMenuRow[] ReadDownloadColumns(string gridName)
    {
        DataGrid grid = WorkspaceControl<DataGrid>(gridName);
        string[] visible = grid.Columns.Where(column => column.IsVisible).Select(column => column.SortMemberPath).ToArray();
        return grid.Columns.Where(column => WorkViewPolicy.ColumnOffered(
                WorkViewPolicy.DownloadColumnId(gridName, column.SortMemberPath), ConfiguredWorkView))
            .Select(column =>
            {
                string key = gridName + "." + column.SortMemberPath;
                return new LayoutMenuRow(LayoutMenuRowKind.Toggle, key, column.Header?.ToString() ?? key)
                {
                    Checked = column.IsVisible,
                    DisabledReason = !column.IsVisible || CanHideDownloadColumn(gridName, column.SortMemberPath, visible)
                        ? null : Texts.T("archive.columns.required"),
                    Hint = IsAdvancedWorkColumn(column)
                        ? Texts.T(column.SortMemberPath == nameof(ThreadRow.MissingMedia) ? "column.missingMediaHint" : "column.earliestRetryHint")
                        : null
                };
            }).ToArray();
    }

    private void ApplyDownloadsView(LayoutMenuRow row)
    {
        if (!_workspaceInitialized || _isClosing || _selectedPage != WorkspacePage.Downloads || !row.Enabled) return;
        if (row.Id == MediaInfoSections.InfoKey) { InspectorInfoTarget?.ToggleInfoPanel(); return; }
        if (row.Id == MediaInfoSections.AutomaticKey) { InspectorInfoTarget?.SetAutomaticSections(!row.Checked); return; }
        if (row.Id == DownloadsDetailsViewId)
            ToggleDownloadsDetails(focusContent: false);
        else if (row.Id == MediaLayoutMenu.ResetId)
        {
            if (!_config.DownloadsLayoutLocked) ResetDownloadsDockLayout();
            if (IsDownloadsWatcherTab) _watcherSortColumn = null;
            OpenActions.Start(() => ResetDownloadColumnsAsync(DownloadsViewGrid, _config.WorkspaceMode), "downloads.columns.reset");
        }
        else if (row.Id.StartsWith(DownloadsViewGrid + ".", StringComparison.Ordinal))
            OpenActions.Start(() => SetDownloadColumnVisibleAsync(DownloadsViewGrid, row.Id, !row.Checked, _config.WorkspaceMode),
                "downloads.columns.visible");
        else
            ApplyDownloadsDockLayoutRow(row);
    }

    private async Task SetDownloadColumnVisibleAsync(string gridName, string key, bool visible, string mode)
    {
        if (!visible && gridName == WatcherGridName && key == WatcherGridName + ".Query") return;
        if (!visible && gridName != WatcherGridName && _config.WorkspaceMode == mode &&
            !CanHideDownloadColumn(gridName, key[(gridName.Length + 1)..],
                WorkspaceControl<DataGrid>(gridName).Columns.Where(column => column.IsVisible).Select(column => column.SortMemberPath).ToArray())) return;
        Dictionary<string, bool> visibility = _config.GetLayoutProfile(mode).ColumnVisibility;
        bool hadValue = visibility.TryGetValue(key, out bool previous);
        visibility[key] = visible;
        if (_config.WorkspaceMode == mode) ApplyWorkspacePreferences();
        try
        {
            await _session.SaveViewPreferencesAsync(current => current.GetLayoutProfile(mode).ColumnVisibility[key] = visible);
        }
        catch (Exception error)
        {
            if (visibility.TryGetValue(key, out bool pending) && pending == visible)
            {
                if (hadValue) visibility[key] = previous;
                else visibility.Remove(key);
                if (_config.WorkspaceMode == mode) ApplyWorkspacePreferences();
                _downloadsView.Refresh();
            }
            Log.Warning(error, "Could not save download column visibility.");
        }
    }

    internal static bool CanHideDownloadColumn(string gridName, string columnKey, IReadOnlyCollection<string> visibleKeys)
    {
        if (visibleKeys.Count <= 1) return false;
        // A source alone identifies neither a thread nor a board within that source.
        string[] identityKeys = gridName == "BoardsDataGrid"
            ? [nameof(BoardRow.NiceName)]
            : [nameof(ThreadRow.ThreadNumber), nameof(ThreadRow.Title)];
        return !identityKeys.Contains(columnKey) || identityKeys.Count(visibleKeys.Contains) > 1;
    }

    internal static string? RequiredDownloadIdentityToRestore(string gridName, IReadOnlyCollection<string> visibleKeys)
    {
        if (gridName == "BoardsDataGrid")
            return visibleKeys.Contains(nameof(BoardRow.NiceName)) ? null : nameof(BoardRow.NiceName);
        return visibleKeys.Contains(nameof(ThreadRow.Title)) || visibleKeys.Contains(nameof(ThreadRow.ThreadNumber))
            ? null : nameof(ThreadRow.Title);
    }

    private async Task ResetDownloadColumnsAsync(string gridName, string mode)
    {
        await FlushWindowPreferencesAsync();
        PresentationProfile profile = _config.GetLayoutProfile(mode);
        Dictionary<string, bool> previous = new(_config.GetLayoutProfile(mode).ColumnVisibility, StringComparer.Ordinal);
        Dictionary<string, double> oldWidths = new(profile.ColumnWidths, StringComparer.Ordinal);
        Dictionary<string, int> oldOrder = new(profile.ColumnOrder, StringComparer.Ordinal);
        void RemoveGridPreferences(PresentationProfile target)
        {
            foreach (string key in target.ColumnVisibility.Keys.Where(key => key.StartsWith(gridName + ".", StringComparison.Ordinal)).ToArray())
                target.ColumnVisibility.Remove(key);
            foreach (string key in target.ColumnWidths.Keys.Where(key => key.StartsWith(gridName + ".", StringComparison.Ordinal)).ToArray())
                target.ColumnWidths.Remove(key);
            foreach (string key in target.ColumnOrder.Keys.Where(key => key.StartsWith(gridName + ".", StringComparison.Ordinal)).ToArray())
                target.ColumnOrder.Remove(key);
        }
        RemoveGridPreferences(profile);
        if (_config.WorkspaceMode == mode)
        {
            ApplyWorkspacePreferences();
            RestoreDownloadColumnGeometry(gridName);
        }
        try
        {
            await _session.SaveViewPreferencesAsync(current => RemoveGridPreferences(current.GetLayoutProfile(mode)));
        }
        catch (Exception error)
        {
            profile.ColumnVisibility = previous;
            profile.ColumnWidths = oldWidths;
            profile.ColumnOrder = oldOrder;
            if (_config.WorkspaceMode == mode)
            {
                ApplyWorkspacePreferences();
                RestoreDownloadColumnGeometry(gridName);
            }
            Log.Warning(error, "Could not reset download columns.");
        }
    }

    private void RestoreDownloadColumnGeometry(string gridName)
    {
        if (gridName == WatcherGridName) return;
        _applyingColumnProfile = true;
        try
        {
            DataGrid grid = WorkspaceControl<DataGrid>(gridName);
            foreach (DataGridColumn column in grid.Columns)
            {
                string key = gridName + "." + column.SortMemberPath;
                if (_config.ColumnWidths.TryGetValue(key, out double width))
                    column.Width = new DataGridLength(Math.Max(column.MinWidth, width));
                else if (gridName == "ThreadsDataGrid" && column.SortMemberPath == nameof(ThreadRow.Completion))
                    column.Width = new DataGridLength(WorkViewDensity.DownloadCompletionWidth(ConfiguredWorkView));
                else if (_defaultColumnWidths.TryGetValue(key, out DataGridLength defaultWidth))
                    column.Width = defaultWidth;
            }
            DataGridColumn[] order = grid.Columns.OrderBy(column =>
                _config.ColumnOrder.TryGetValue(gridName + "." + column.SortMemberPath, out int index)
                    ? index : grid.Columns.IndexOf(column)).ToArray();
            for (int index = 0; index < order.Length; index++) order[index].DisplayIndex = index;
        }
        finally { _applyingColumnProfile = false; }
    }
}
