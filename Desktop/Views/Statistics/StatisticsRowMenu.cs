using System;
using System.Collections.Generic;
using System.Text;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Stats;

/// <summary>
/// The context menu of a row of the statistics source table: copy the row, only the source's name, or the whole table (TSV),
/// and reset the statistics (destructive, last; it asks first like the page's own Reset button). Pure composition; the page supplies what the entries do.
/// </summary>
internal static class StatisticsRowMenu
{
    internal const string CopyRow = "statistics.copy-row";
    internal const string CopySource = "statistics.copy-source";
    internal const string CopyTable = "statistics.copy-table";
    internal const string Reset = "statistics.reset";

    /// <summary>The row as text: the name, then one line per column "label: value", in the table's column order.</summary>
    internal static string RowText(StatisticsRow row, int retentionDays) => string.Join("\n",
        row.Name,
        Texts.T("stats.col.rate") + ": " + row.Now,
        Texts.T("stats.col.session") + ": " + row.Session,
        Texts.T("stats.col.today") + ": " + row.Today,
        Texts.Count("stats.col.retained", retentionDays) + ": " + row.Retained,
        Texts.T("stats.col.diskWritten") + ": " + row.DiskWritten,
        Texts.T("stats.col.diskRead") + ": " + row.DiskRead,
        Texts.T("stats.col.requests") + ": " + row.Requests,
        Texts.T("stats.col.errors") + ": " + row.Errors);

    /// <summary>The whole table as tab-separated values: the localized 9-column header followed by every displayed row (sources and total).</summary>
    internal static string TableText(IEnumerable<StatisticsRow> rows, int retentionDays)
    {
        ArgumentNullException.ThrowIfNull(rows);
        List<string> lines =
        [
            string.Join("\t",
                SanitizeCell(Texts.T("stats.col.source")),
                SanitizeCell(Texts.T("stats.col.rate")),
                SanitizeCell(Texts.T("stats.col.session")),
                SanitizeCell(Texts.T("stats.col.today")),
                SanitizeCell(Texts.Count("stats.col.retained", retentionDays)),
                SanitizeCell(Texts.T("stats.col.diskWritten")),
                SanitizeCell(Texts.T("stats.col.diskRead")),
                SanitizeCell(Texts.T("stats.col.requests")),
                SanitizeCell(Texts.T("stats.col.errors")))
        ];
        foreach (StatisticsRow row in rows)
        {
            ArgumentNullException.ThrowIfNull(row);
            lines.Add(string.Join("\t",
                SanitizeCell(row.Name),
                SanitizeCell(row.Now),
                SanitizeCell(row.Session),
                SanitizeCell(row.Today),
                SanitizeCell(row.Retained),
                SanitizeCell(row.DiskWritten),
                SanitizeCell(row.DiskRead),
                SanitizeCell(row.Requests),
                SanitizeCell(row.Errors)));
        }
        return string.Join("\n", lines);
    }

    private static readonly char[] CellBreakChars = ['\t', '\r', '\n'];

    private static string SanitizeCell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.IndexOfAny(CellBreakChars) < 0) return value;
        StringBuilder sanitized = new(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\r')
            {
                sanitized.Append(' ');
                if (i + 1 < value.Length && value[i + 1] == '\n') i++;
            }
            else if (c is '\t' or '\n')
                sanitized.Append(' ');
            else
                sanitized.Append(c);
        }
        return sanitized.ToString();
    }

    /// <param name="name">The row's displayed name (the menu's accessible name).</param>
    /// <param name="isTotal">The total row has no single source, so "Copy source name" is not offered.</param>
    /// <param name="canReset">False while a reset runs or no hub is attached.</param>
    internal static ContextMenuBuilder Compose(string name, bool isTotal, bool canReset, Action copyRow, Action copySource, Action copyTable, Action reset)
    {
        ArgumentNullException.ThrowIfNull(copyRow);
        ArgumentNullException.ThrowIfNull(copySource);
        ArgumentNullException.ThrowIfNull(copyTable);
        ArgumentNullException.ThrowIfNull(reset);
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(Texts.T("nav.statistics") + ": " + name).Command(CopyRow, copyRow);
        if (!isTotal) menu.Command(CopySource, copySource);
        menu.Command(CopyTable, copyTable);
        return menu.Section().Command(Reset, reset, canReset, canReset ? null : Texts.T("menu.unavailable.target"));
    }
}
