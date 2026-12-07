using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class ArchivePage
{
    // Append new columns so saved numeric widths and orders keep their meaning.
    // The favorite column is pinned first by display, excluded from saved order and never resized.
    private static readonly string[] ThreadColumnKeys = ["identity", "title", "posts", "media", "source", "work", "lastCapture", "tags", "favorite", "foundIn", "readingPlace"];
    internal const string PinnedColumnKey = "favorite";
    private static readonly string[] MediaColumnKeys = ["name", "size", "version", "rating"];
    // Fallback widths; the fit columns (posts, media, source, work, lastCapture) take ArchivePage.ColumnFit instead (A1).
    private static readonly double[] ThreadDefaultWidths = [150, 0, 70, 120, 90, 110, 145, 170, 48, 140, 140];
    private static readonly double[] MediaDefaultWidths = [0, 96, 192, 130];
    private Dictionary<string, double> _archiveColumnWidths = new(StringComparer.Ordinal);
    private Dictionary<string, bool> _archiveColumnVisibility = new(StringComparer.Ordinal);
    private Dictionary<string, int> _archiveColumnOrder = new(StringComparer.Ordinal);
    private string _archiveColumnMode = WorkViewSetting.SimpleName;
    internal Func<IReadOnlyDictionary<string, double>, Task>? SaveArchiveColumnWidthsAsync { get; set; }
    internal Func<IReadOnlyDictionary<string, bool>, Task>? SaveArchiveColumnVisibilityAsync { get; set; }
    internal Func<IReadOnlyDictionary<string, int>, Task>? SaveArchiveColumnOrderAsync { get; set; }

    internal IReadOnlyDictionary<string, int> ArchiveColumnOrderPreference
    {
        get => _archiveColumnOrder;
        set
        {
            _archiveColumnOrder = value == null ? new(StringComparer.Ordinal)
                : value.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            ApplyArchiveColumns();
        }
    }

    internal string ArchiveColumnModePreference
    {
        get => _archiveColumnMode;
        set
        {
            _archiveColumnMode = WorkViewSetting.Parse(value, WorkView.Simple, exact: true).ToSetting();
            bool viewChanged = NoteArchiveWorkView();
            ApplyArchiveColumns();
            ApplyArchiveWorkView(viewChanged);
            UpdateLayoutMode();
            RefreshExportOptionsForView();
            ApplyReaderWorkView();
        }
    }

    /// <summary>The page's work view; an unknown setting is Simple, as it always was here.</summary>
    private WorkView ArchiveWorkView => WorkViewSetting.Parse(_archiveColumnMode, WorkView.Simple, exact: true);

    internal IReadOnlyDictionary<string, bool> ArchiveColumnVisibilityPreference
    {
        get => _archiveColumnVisibility;
        set
        {
            _archiveColumnVisibility = value == null ? new(StringComparer.Ordinal)
                : value.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            ApplyArchiveColumns();
        }
    }

    internal IReadOnlyDictionary<string, double> ArchiveColumnWidthsPreference
    {
        get => _archiveColumnWidths;
        set
        {
            _archiveColumnWidths = value == null ? new(StringComparer.Ordinal)
                : value.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            ApplyArchiveColumns();
        }
    }

    private static string[] ColumnKeys(DataGrid grid) => grid.Name == "ArchiveMediaGrid" ? MediaColumnKeys : ThreadColumnKeys;
    private static string ColumnPreferenceKey(DataGrid grid, string column) => grid.Name + "." + column;
    // Tags is appended as the last key: saved numeric widths and column orders of older versions stay valid.
    // The defaults per view are WorkViewPolicy.Archive; an unknown mode text shows every column, as it always did.
    internal static bool DefaultColumnVisible(string gridName, string mode, string key) =>
        WorkViewPolicy.DefaultColumnVisible(WorkViewPolicy.ArchiveColumnId(gridName, key), WorkViewSetting.Parse(mode, WorkView.Advanced, exact: true));

    private bool ColumnVisible(DataGrid grid, string key) => (key != "readingPlace" || _readingPlaceEnabled)
        && ResolveColumnVisible(grid.Name!, _archiveColumnMode, _archiveColumnVisibility, key);

    // A saved choice wins; a column the saved preferences never heard of follows the mode default.
    internal static bool ResolveColumnVisible(string gridName, string mode, IReadOnlyDictionary<string, bool> saved, string key)
    {
        if (key == "name") return true;
        bool visible = saved.TryGetValue(gridName + "." + key, out bool chosen) ? chosen : DefaultColumnVisible(gridName, mode, key);
        if (key == "identity" && !visible &&
            saved.TryGetValue(gridName + ".title", out bool title) && !title)
            return true;
        return visible;
    }

    // Saved positions win; a column without one (older preferences) keeps its natural place after them.
    // The pinned column (the favourite star) is always first and takes no part in the saved order: saved positions
    // count the other columns only, which is also what older versions wrote.
    internal static int[] ResolveColumnOrder(string gridName, string[] keys, IReadOnlyDictionary<string, int> saved)
    {
        int[] pinned = Enumerable.Range(0, keys.Length).Where(index => keys[index] == PinnedColumnKey).ToArray();
        int[] rest = Enumerable.Range(0, keys.Length).Where(index => keys[index] != PinnedColumnKey).ToArray();
        if (!rest.Any(index => saved.ContainsKey(gridName + "." + keys[index]))) return pinned.Concat(rest).ToArray();
        return pinned.Concat(rest
            .OrderBy(index => saved.TryGetValue(gridName + "." + keys[index], out int position)
                && position >= 0 && position < keys.Length ? position : index)
            .ThenBy(index => index)).ToArray();
    }

    private void ApplyArchiveColumns()
    {
        foreach (DataGrid grid in new[] { ArchiveThreadTable, ArchiveMediaGrid })
        {
            string[] keys = ColumnKeys(grid);
            IReadOnlyDictionary<string, double> fit = FitDefaultWidths(grid);
            for (int index = 0; index < keys.Length; index++)
            {
                var column = grid.Columns[index];
                column.IsVisible = ColumnVisible(grid, keys[index]);
                string semantic = ColumnPreferenceKey(grid, keys[index]);
                // Read pre-0.9 numeric widths; all new writes use stable semantic names. The pinned column has one fixed width.
                if (keys[index] != PinnedColumnKey &&
                    (_archiveColumnWidths.TryGetValue(semantic, out double width) ||
                     _archiveColumnWidths.TryGetValue(grid.Name + "." + index, out width))
                    && double.IsFinite(width) && width is >= 55 and <= 2000)
                    column.Width = new DataGridLength(Math.Max(column.MinWidth, width));
                else
                {
                    double defaultWidth = DefaultColumnWidth(grid, index, fit);
                    column.Width = defaultWidth == 0
                        ? new DataGridLength(1, DataGridLengthUnitType.Star)
                        : new DataGridLength(defaultWidth);
                }
            }
            int[] order = ResolveColumnOrder(grid.Name!, keys, _archiveColumnOrder);
            for (int position = 0; position < order.Length; position++)
                grid.Columns[order[position]].DisplayIndex = position;
        }
        UpdateFoundInColumn();
    }

    /// <summary>The width a column has without a saved one: its fit width when it has one, else the fixed fallback (0 = star).</summary>
    private static double DefaultColumnWidth(DataGrid grid, int index, IReadOnlyDictionary<string, double> fit) =>
        fit.TryGetValue(ColumnKeys(grid)[index], out double fitWidth) ? fitWidth
            : (grid.Name == "ArchiveMediaGrid" ? MediaDefaultWidths : ThreadDefaultWidths)[index];

    private void LocalizeArchiveColumns()
    {
        CommandBindings.ApplyLocallyRoutedButton(ArchiveThreadColumnsButton, "table.choose-columns", opensMenu: true);
        CommandBindings.ApplyLocallyRoutedButton(ArchiveMediaColumnsButton, "table.choose-columns", opensMenu: true);
        DataGrid threads = ArchiveThreadTable;
        for (int i = 0; i < ThreadColumnKeys.Length; i++)
            SetThreadColumnHeader(threads.Columns[i], ThreadColumnKeys[i]);
        DataGrid media = ArchiveMediaGrid;
        for (int i = 0; i < MediaColumnKeys.Length; i++)
            media.Columns[i].Header = MediaColumnKeys[i] == "rating" ? MeowChan.Desktop.MediaRatingText.Label : Texts.T("archive.columns." + MediaColumnKeys[i]);
        // A new language changes the header texts and the date pattern, so the fit widths of columns without a saved width follow.
        ApplyArchiveColumns();
    }

    private void OnArchiveColumnsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_ended || sender is not Button button || PopupToggle.ConsumeActivation(button)) return;
        bool media = ReferenceEquals(button, ArchiveMediaColumnsButton);
        DataGrid grid = media ? ArchiveMediaGrid : ArchiveThreadTable;
        ActionToolBar toolbar = media ? ReaderMediaTools : ArchiveResultActions;
        Control anchor = ToolbarPopupAnchor(button, toolbar, grid);
        if (anchor is Avalonia.Controls.Primitives.ToggleButton more) more.IsChecked = false;
        // The button has no column under it, so only the commands for all columns are offered here; the header's own menu adds "Fit column".
        ContextMenu menu = BuildArchiveColumnsMenu(grid, null);
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        if (anchor is Button opener) PopupToggle.Track(opener, menu);
        button.ContextMenu = menu;
        // Its checks and fit entries describe the table now: not kept for a later right-click.
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(button.ContextMenu, menu)) button.ContextMenu = null;
            ReturnFocusFromToolbarPopup(anchor, toolbar, grid, () => grid.Focus());
        };
        menu.AddHandler(InputElement.KeyDownEvent, (_, key) =>
        {
            if (!PopupToggle.CanToggleMenuFromKey(menu, key)) return;
            using var context = EffectiveShortcutBindings.EnterKeyContext("archive");
            if (!ShortcutService.Current.Matches(key, "table.choose-columns")) return;
            key.Handled = true;
            menu.Close();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ShowColumnMenu(menu, anchor);
    }

    /// <summary>
    /// The one column menu of the "Columns…" button and of a header's right-click: fit commands (A3), the visibility list, reset.
    /// <paramref name="target"/> is the column of the clicked header (null from the button).
    /// </summary>
    private ContextMenu BuildArchiveColumnsMenu(DataGrid grid, string? target) =>
        new() { ItemsSource = BuildArchiveColumnItems(grid, target) };

    private IReadOnlyList<Control> BuildArchiveColumnItems(DataGrid grid, string? target)
    {
        ContextMenuBuilder builder = new ContextMenuBuilder();
        string[] keys = ColumnKeys(grid);
        if (target != null)
            builder.Item("archive.columnsFit", Texts.T("archive.columnsFit"),
                () => _ = FitArchiveColumnsAsync(grid, target), available: CanFitArchiveColumn(grid, target), icon: "maximize-2");
        builder.Item("archive.columnsFitAll", Texts.T("archive.columnsFitAll"),
            () => _ = FitArchiveColumnsAsync(grid, null), icon: "columns");
        builder.Section();
        foreach (string key in keys)
        {
            if (key == "readingPlace" && !_readingPlaceEnabled) continue;
            bool visible = ColumnVisible(grid, key);
            bool available = !(key == "name" || (key is "identity" or "title"
                && !ColumnVisible(grid, key == "identity" ? "title" : "identity")));
            builder.Check("archive.column." + key, Texts.T("archive.columns." + key), visible,
                () => _ = ToggleArchiveColumnAsync(grid, key, !visible),
                available: available, reason: available ? null : Texts.T("archive.columns.required"));
        }
        builder.Section().Command("table.reset-layout", () => _ = ResetArchiveColumnsAsync(grid),
            label: Texts.T("archive.columnsReset"), entryId: "archive.columnsReset", showShortcut: false);
        IReadOnlyList<Control> items = builder.ComposeItems();
        if (items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "archive.columnsReset")) is { } reset)
        {
            ToolTip.SetTip(reset, Texts.T("archive.columnsReset.hint"));
            Avalonia.Automation.AutomationProperties.SetHelpText(reset, Texts.T("archive.columnsReset.hint"));
        }
        return items;
    }

    private async Task ToggleArchiveColumnAsync(DataGrid grid, string key, bool visible)
    {
        if (!visible && (key == "name" || key is "identity" or "title" &&
            !ColumnVisible(grid, key == "identity" ? "title" : "identity"))) return;
        var next = new Dictionary<string, bool>(_archiveColumnVisibility, StringComparer.Ordinal)
        { [ColumnPreferenceKey(grid, key)] = visible };
        var saveVisibility = SaveArchiveColumnVisibilityAsync;
        _archiveColumnVisibility = next;
        ApplyArchiveColumns();
        if (saveVisibility != null)
            try { await saveVisibility(next); }
            catch (Exception exception) { if (!_ended) Message(UserFacingError.Report(exception, "Saving the archive column layout"), true); }
    }

    private async Task ResetArchiveColumnsAsync(DataGrid grid)
    {
        var visibility = new Dictionary<string, bool>(_archiveColumnVisibility, StringComparer.Ordinal);
        var widths = new Dictionary<string, double>(_archiveColumnWidths, StringComparer.Ordinal);
        var order = new Dictionary<string, int>(_archiveColumnOrder, StringComparer.Ordinal);
        var saveVisibility = SaveArchiveColumnVisibilityAsync;
        var saveWidths = SaveArchiveColumnWidthsAsync;
        var saveOrder = SaveArchiveColumnOrderAsync;
        for (int i = 0; i < ColumnKeys(grid).Length; i++)
        {
            visibility.Remove(ColumnPreferenceKey(grid, ColumnKeys(grid)[i]));
            widths.Remove(ColumnPreferenceKey(grid, ColumnKeys(grid)[i]));
            widths.Remove(grid.Name + "." + i);
            order.Remove(ColumnPreferenceKey(grid, ColumnKeys(grid)[i]));
        }
        _archiveColumnVisibility = visibility;
        _archiveColumnWidths = widths;
        _archiveColumnOrder = order;
        ApplyArchiveColumns();
        try
        {
            // Invoke each callback before yielding so each captures the originating mode.
            Task visibilitySave = saveVisibility?.Invoke(visibility) ?? Task.CompletedTask;
            Task widthSave = saveWidths?.Invoke(widths) ?? Task.CompletedTask;
            Task orderSave = saveOrder?.Invoke(order) ?? Task.CompletedTask;
            await Task.WhenAll(visibilitySave, widthSave, orderSave);
        }
        catch (Exception exception) { if (!_ended) Message(UserFacingError.Report(exception, "Saving the archive column layout"), true); }
    }

    private async void OnArchiveColumnsReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not DataGrid grid ||
            e.Source is not Avalonia.Visual visual ||
            !visual.GetSelfAndVisualAncestors().OfType<DataGridColumnHeader>().Any()) return;
        string mode = _archiveColumnMode;
        var saveWidths = SaveArchiveColumnWidthsAsync;
        var saveOrder = SaveArchiveColumnOrderAsync;
        var startingWidths = _archiveColumnWidths;
        var startingOrder = _archiveColumnOrder;
        // A pinned column that a drag moved from the first place goes back there once the new order is stored (also when nothing else changed).
        string[] keys = ColumnKeys(grid);
        int pinnedIndex = Array.IndexOf(keys, PinnedColumnKey);
        bool repin = pinnedIndex >= 0 && grid.Columns[pinnedIndex].DisplayIndex != 0;
        Dictionary<string, double> next = new(_archiveColumnWidths, StringComparer.Ordinal);
        Dictionary<string, int> nextOrder = new(_archiveColumnOrder, StringComparer.Ordinal);
        IReadOnlyDictionary<string, double> fit = FitDefaultWidths(grid);
        bool changed = false, orderChanged = false;
        for (int index = 0; index < keys.Length; index++)
        {
            if (index == pinnedIndex) continue;
            string orderKey = ColumnPreferenceKey(grid, keys[index]);
            // The saved position counts the other columns only (the pinned one is not part of the order).
            int shown = grid.Columns[index].DisplayIndex;
            int position = 0;
            for (int other = 0; other < keys.Length; other++)
                if (other != pinnedIndex && grid.Columns[other].DisplayIndex < shown) position++;
            if (!(nextOrder.TryGetValue(orderKey, out int oldPosition) && oldPosition == position)
                && (nextOrder.ContainsKey(orderKey) || position != index))
            {
                nextOrder[orderKey] = position;
                orderChanged = true;
            }
            var column = grid.Columns[index];
            if (!column.IsVisible || column.Width.UnitType == DataGridLengthUnitType.Star) continue;
            double width = Math.Round(column.ActualWidth, 1);
            if (!double.IsFinite(width) || width is < 55 or > 2000) continue;
            string key = ColumnPreferenceKey(grid, keys[index]);
            if (next.TryGetValue(key, out double prior) && Math.Abs(prior - width) < 1) continue;
            // A width nobody chose is not saved: it follows the language and font (fit) until the user drags it.
            if (!next.ContainsKey(key) && Math.Abs(DefaultColumnWidth(grid, index, fit) - width) < 1) continue;
            next[key] = width;
            changed = true;
        }
        if (!changed && !orderChanged)
        {
            if (repin) ApplyArchiveColumns();
            return;
        }
        try
        {
            Task orderSave = orderChanged && saveOrder != null ? saveOrder(nextOrder) : Task.CompletedTask;
            Task widthSave = changed && saveWidths != null ? saveWidths(next) : Task.CompletedTask;
            await Task.WhenAll(orderSave, widthSave);
            if (_archiveColumnMode == mode)
            {
                if (orderChanged && ReferenceEquals(SaveArchiveColumnOrderAsync, saveOrder)
                    && ReferenceEquals(_archiveColumnOrder, startingOrder)) _archiveColumnOrder = nextOrder;
                if (changed && ReferenceEquals(SaveArchiveColumnWidthsAsync, saveWidths)
                    && ReferenceEquals(_archiveColumnWidths, startingWidths)) _archiveColumnWidths = next;
            }
            if (repin) ApplyArchiveColumns();
        }
        catch (Exception exception) { if (!_ended) Message(UserFacingError.Report(exception, "Saving the archive column layout"), true); }
    }
}
