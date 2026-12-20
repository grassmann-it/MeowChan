using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private const string WatcherGridName = "DownloadsWatcherList";
    private enum WatcherColumn { Query, Source, Status, Next }
    private static readonly (WatcherColumn Column, string Label, string Width)[] WatcherColumns =
    [
        (WatcherColumn.Query, "downloads.watcher.details.query", "3*"),
        (WatcherColumn.Source, "downloads.watcher.details.source", "2*"),
        (WatcherColumn.Status, "column.status", "2*"),
        (WatcherColumn.Next, "detail.infoNextCheck", "3*")
    ];
    private WatcherColumn? _watcherSortColumn;
    private bool _watcherSortDescending;

    private bool WatcherColumnVisible(WatcherColumn column) => column == WatcherColumn.Query
        || _config.ColumnVisibility.GetValueOrDefault(WatcherGridName + "." + column, true);

    private string WatcherColumnWidths() => string.Join(",", WatcherColumns.Select(c => WatcherColumnVisible(c.Column) ? c.Width : "0"));

    private LayoutMenuRow[] WatcherColumnChoices() => WatcherColumns.Select(c =>
        new LayoutMenuRow(LayoutMenuRowKind.Toggle, WatcherGridName + "." + c.Column, Texts.T(c.Label))
        {
            Checked = WatcherColumnVisible(c.Column),
            DisabledReason = c.Column == WatcherColumn.Query ? Texts.T("archive.columns.required") : null
        }).ToArray();

    private void InitializeWatcherTable()
    {
        foreach (var (column, _, _) in WatcherColumns)
        {
            var button = new Button
            {
                Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = default,
                Content = new TrimTipTextBlock { Classes = { "workspace-meta" }, AlwaysTip = true }
            };
            Grid.SetColumn(button, (int)column);
            DownloadsWatcherColumns.Children.Add(button);
            button.Click += (_, _) =>
            {
                _watcherSortDescending = _watcherSortColumn == column && !_watcherSortDescending;
                _watcherSortColumn = column;
                RenderDownloadsWatchers();
                if (SelectedDownloadsWatcher is { } selected) DownloadsWatcherList.ScrollIntoView(selected);
            };
        }

        // Retain the virtualized containers used by keyboard activation, context menus and clock patches.
        DownloadsWatcherList.ItemTemplate = new FuncDataTemplate<WatcherRow>((row, _) =>
        {
            if (row is null) return new Grid();
            var cells = new Grid { ColumnDefinitions = new(row.Columns), ClipToBounds = true };
            cells.SizeChanged += (_, e) =>
            {
                // Use the actual viewport, including the space reserved by a visible scrollbar.
                if (e.NewSize.Width > 0) DownloadsWatcherColumns.Width = e.NewSize.Width;
            };
            Add(WatcherColumn.Query, row.Query);
            Add(WatcherColumn.Source, row.Source);
            Add(WatcherColumn.Status, row.Status);
            Add(WatcherColumn.Next, row.Next ?? string.Empty).Tag = DownloadsWatcherNextTextTag;
            return cells;

            TextBlock Add(WatcherColumn column, string text)
            {
                var cell = WatcherRowText(text, column == WatcherColumn.Query ? "card-title" : "workspace-meta");
                cell.IsVisible = WatcherColumnVisible(column);
                Grid.SetColumn(cell, (int)column);
                cells.Children.Add(cell);
                return cell;
            }
        });
    }

    private void ApplyWatcherTable(string widths, List<WatcherRow> rows)
    {
        DownloadsWatcherColumns.IsVisible = rows.Count != 0;
        if (DownloadsWatcherColumns.Tag as string != widths)
        {
            DownloadsWatcherColumns.ColumnDefinitions = new(widths);
            DownloadsWatcherColumns.Tag = widths;
        }
        if (_watcherSortColumn is { } sorted && !WatcherColumnVisible(sorted)) _watcherSortColumn = null;
        foreach (var (column, key, _) in WatcherColumns)
        {
            var button = (Button)DownloadsWatcherColumns.Children[(int)column];
            button.IsVisible = WatcherColumnVisible(column);
            string label = Texts.T(key);
            if (column == _watcherSortColumn) label += _watcherSortDescending ? " ↓" : " ↑";
            ((TextBlock)button.Content!).Text = label;
            AutomationProperties.SetName(button, label);
        }
        if (_watcherSortColumn is not { } sort) return;
        // Order by the actual deadline, never the translated (possibly relative) time.
        IEnumerable<WatcherRow> ordered = sort == WatcherColumn.Next
            ? Order(row => row.NextAt, Comparer<DateTimeOffset?>.Default)
            : Order(row => sort switch
            {
                WatcherColumn.Source => row.Source,
                WatcherColumn.Status => row.Status,
                _ => row.Query
            }, StringComparer.CurrentCultureIgnoreCase);
        var sortedRows = ordered.ToArray();
        rows.Clear();
        rows.AddRange(sortedRows);

        IEnumerable<WatcherRow> Order<T>(Func<WatcherRow, T> key, IComparer<T> comparer) =>
            _watcherSortDescending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);
    }
}
