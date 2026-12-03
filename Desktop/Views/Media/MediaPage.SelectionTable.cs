using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly Button _selCopyTable = new() { Name = "MediaSelectionCopyTable" };
    private Window? _selectionTableDialog;

    internal async Task CopySelectionTableAsync()
    {
        if (!MatchProjectionReady || _selectionBusy || _lifetime.IsCancellationRequested || _selectionTableDialog != null
            || (_owner ?? TopLevel.GetTopLevel(this) as Window) is not { } owner) return;

        MediaLibraryTileRow[] rows = _grid.Selection.SelectedItems.OfType<MediaLibraryTileRow>().OrderBy(row => row.Index).ToArray();
        if (rows.Length == 0) return;
        string[] columns = ["filename", "bytes", "stars", "color"];
        string[] headings = columns.Select(column => Texts.T("media.selection.copyTable." + column)).ToArray();
        string text = SelectionTableText(headings, rows);
        long query = _queryVersion, boundary = _stampBoundaryVersion;

        Control? origin = owner.FocusManager?.GetFocusedElement() as Control;
        Button cancel = new() { Content = Texts.T("action.cancel") };
        Button copy = new() { Content = Texts.T("media.selection.copyTable.confirm"), Classes = { "primary" } };
        TextBlock failure = new() { IsVisible = false, Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap };
        Window dialog = DialogWindow.Create(Texts.T("media.selection.copyTable"), DialogSize.S, modal: true, heightToContent: true);
        AutomationProperties.SetAutomationId(dialog, "MediaSelectionTablePreview");
        AutomationProperties.SetAutomationId(copy, "MediaSelectionTableCopy");
        AutomationProperties.SetLiveSetting(failure, AutomationLiveSetting.Polite);
        StackPanel preview = new()
        {
            Margin = new Thickness(16, 0, 16, 16), Spacing = 8,
            Children =
            {
                new TextBlock { Text = string.Format(CultureInfo.CurrentCulture, Texts.T("media.selection.copyTable.preview"), rows.Length) },
                new TextBlock { Text = string.Join(" · ", headings), TextWrapping = TextWrapping.Wrap },
                failure
            }
        };
        DialogWindow.Frame(dialog, DialogFrame.Build(header: null, preview, DialogFooter.Build(copy, [cancel])), modal: true);
        dialog.Opened += (_, _) => cancel.Focus();
        DialogEscape.Attach(dialog);
        cancel.Click += (_, _) => dialog.Close();
        copy.Click += (_, _) => OpenActions.Start(CopyAsync, "media.selection.copyTable.confirm");
        async Task CopyAsync()
        {
            if (_lifetime.IsCancellationRequested || !dialog.IsVisible || !copy.IsEnabled) return;
            if (query != _queryVersion || boundary != _stampBoundaryVersion || !MatchProjectionReady
                || !SelectionTableAllowed(rows))
            {
                dialog.Close();
                return;
            }
            copy.IsEnabled = false;
            if (await MenuClipboard.CopyAsync(dialog, text, message =>
                { failure.Text = message; failure.IsVisible = true; }))
            {
                if (dialog.IsVisible) dialog.Close();
            }
            else copy.IsEnabled = true;
        }
        _selectionTableDialog = dialog;
        try { await dialog.ShowDialog(owner); }
        finally
        {
            _selectionTableDialog = null;
            if (!_lifetime.IsCancellationRequested) RestoreMediaMenuActionFocus(origin, () => !OwnedWindowOpen());
        }
    }

    private bool SelectionTableAllowed(IReadOnlyList<MediaLibraryTileRow> rows)
    {
        HashSet<MediaLibraryEntry> visible = _shown.ToHashSet();
        if (rows.Any(row => !visible.Contains(row.Entry))) return false;
        if (!rows.Any(row => row.Entry.BooruPostId != null)) return true;
        if (MediaContentBoundary.RatingFilter(ReadContentProfile?.Invoke()) is not { } filter) return true;
        MediaContentBoundary current = new(filter, ReadBooruCatalog);
        return rows.All(row => current.Allows(row.Entry.Thread));
    }

    internal static string SelectionTableText(IReadOnlyList<string> headings, IEnumerable<MediaLibraryTileRow> rows)
    {
        StringBuilder text = new(string.Join('\t', headings.Select(TableCell)));
        foreach (MediaLibraryTileRow row in rows)
        {
            var state = row.State;
            text.Append("\r\n").Append(TableCell(row.Entry.Name)).Append('\t');
            if (row.Entry.Length is long length && length >= 0) text.Append(length.ToString(CultureInfo.InvariantCulture));
            text.Append('\t');
            if (state is { RatingKnown: true, UserRating: { } rating }) text.Append(rating.ToString(CultureInfo.InvariantCulture));
            text.Append('\t');
            if (state is { LabelKnown: true }) text.Append(TableCell(MediaLabelText.Name(state.Label)));
        }
        return text.ToString();
    }

    internal static string TableCell(string? value)
    {
        if (value == null) return string.Empty;
        string cell = string.Concat(value.Select(character =>
            char.IsControl(character) || character is '\u2028' or '\u2029' ? ' ' : character));
        int start = 0;
        while (start < cell.Length && (char.IsWhiteSpace(cell[start]) || char.GetUnicodeCategory(cell[start]) == UnicodeCategory.Format))
            start++;
        // Prevent a spreadsheet from interpreting text as a formula or consuming a leading quote as a TSV delimiter.
        return start < cell.Length && cell[start] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠' or '"'
            ? "'" + cell : cell;
    }
}
