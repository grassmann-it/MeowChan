using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>
/// "Show full history…": a modal list of every remembered thread, newest first. A click (or Enter) on a row returns its place; the
/// caller opens it. Every row carries the icon of the one "continue reading" command. The title stands in the title bar only, and a
/// lone Close button is left out: × and Escape close the window (the dialog rules).
/// </summary>
internal static class ReadingHistoryWindow
{
    internal const string ListName = "ReadingHistoryList";
    internal const string SearchName = "ReadingHistorySearch";
    internal const string EmptyStateName = "ReadingHistoryEmptyState";
    internal const string ClearSearchName = "ReadingHistoryClearSearch";

    /// <summary>Shows the window over <paramref name="owner"/>; null when it closes without a choice.</summary>
    internal static async Task<LocalReadingPosition?> ShowAsync(Window owner, IReadOnlyList<LocalReadingHistoryEntry> entries, DateTimeOffset now)
    {
        LocalReadingPosition? chosen = null;
        Window dialog = CreateWindow(entries, now, place => chosen = place);
        await dialog.ShowDialog(owner);
        return chosen;
    }

    /// <summary>Creates the modal history window without showing it (seam for headless UI tests).</summary>
    internal static Window CreateWindow(IReadOnlyList<LocalReadingHistoryEntry> entries, DateTimeOffset now, Action<LocalReadingPosition> onChosen)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(onChosen);
        Window dialog = DialogWindow.Create(Texts.T("resume.history.menu"), DialogSize.M, modal: true);
        dialog.Name = "ReadingHistoryWindow";
        void Choose(LocalReadingPosition place) { onChosen(place); dialog.Close(); }
        ListBox list = BuildList(entries, now, Choose);
        list.ClearValue(Layoutable.MarginProperty);
        TextBlock hint = new() { Text = Texts.T("resume.history.dialogHint"), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        hint.Classes.Add("workspace-help");

        Button clearSearch = new()
        {
            Name = ClearSearchName,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        AutomationProperties.SetAutomationId(clearSearch, ClearSearchName);

        WorkspaceEmptyState empty = WorkspaceEmptyState.Create(EmptyStateName, string.Empty, sentenceName: "ReadingHistoryEmptyText");
        AutomationProperties.SetAutomationId(empty, EmptyStateName);
        if (empty.Sentence != null) AutomationProperties.SetLiveSetting(empty.Sentence, AutomationLiveSetting.Polite);

        SearchBox? search = entries.Count > 0
            ? new SearchBox { Name = SearchName, HorizontalAlignment = HorizontalAlignment.Stretch }
            : null;
        if (search != null) AutomationProperties.SetAutomationId(search, SearchName);

        Grid contentArea = new() { Children = { list, empty } };
        Grid body = new()
        {
            [!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody")
        };
        if (search != null)
        {
            body.RowDefinitions = new RowDefinitions("Auto,*");
            body.RowSpacing = WorkspaceMetrics.Space8;
            body.Children.Add(search);
            Grid.SetRow(contentArea, 1);
            body.Children.Add(contentArea);
        }
        else
        {
            body.RowDefinitions = new RowDefinitions("*");
            body.Children.Add(contentArea);
        }

        IReadOnlyList<LocalReadingHistoryEntry> shown = entries;
        bool closed = false;

        void ApplyFilter()
        {
            LocalReadingHistoryEntry? previous = list.SelectedItem as LocalReadingHistoryEntry;
            shown = search == null ? entries : FilterEntries(entries, search.Text, Texts.Culture.CompareInfo);
            bool hasMatches = shown.Count > 0;
            bool hadListFocus = !hasMatches && list.IsKeyboardFocusWithin;
            list.ItemsSource = shown;
            list.IsVisible = hasMatches;
            empty.IsVisible = !hasMatches;
            if (hasMatches)
            {
                int keep = previous == null ? -1 : IndexOfEntry(shown, previous);
                list.SelectedIndex = keep >= 0 ? keep : 0;
            }
            else
            {
                list.SelectedIndex = -1;
                empty.Show(Texts.T(entries.Count == 0 ? "resume.history.empty" : "diagnostics.noMatch"),
                    entries.Count == 0 ? null : clearSearch);
                if (hadListFocus && search != null) search.Focus();
            }
        }

        void ApplyTexts(bool refreshRows)
        {
            if (Volatile.Read(ref closed)) return;
            dialog.Title = Texts.T("resume.history.menu");
            hint.Text = Texts.T("resume.history.dialogHint");
            AutomationProperties.SetName(list, Texts.T("resume.history.menu"));
            if (search != null) search.PlaceholderText = Texts.T("readerGroups.searchAccessible");
            clearSearch.Content = Texts.T("search.clear");
            if (empty.IsVisible)
                empty.Show(Texts.T(entries.Count == 0 ? "resume.history.empty" : "diagnostics.noMatch"),
                    entries.Count == 0 ? null : clearSearch);
            if (refreshRows && shown.Count > 0)
            {
                object? selected = list.SelectedItem;
                list.ItemsSource = null;
                list.ItemsSource = shown;
                if (selected != null) list.SelectedItem = selected;
            }
        }

        if (search != null)
        {
            search.QueryChanged += (_, _) => ApplyFilter();
            clearSearch.Click += (_, _) => search.ClearAndFocus();
            search.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Handled || e.KeyModifiers != KeyModifiers.None || search.IsComposing || !list.IsVisible || list.ItemCount == 0) return;
                if (e.Key is Key.Down or Key.Up)
                {
                    int current = list.SelectedIndex;
                    int next = current < 0 ? 0 : Math.Clamp(current + (e.Key == Key.Down ? 1 : -1), 0, list.ItemCount - 1);
                    list.SelectedIndex = next;
                    list.ScrollIntoView(next);
                    e.Handled = true;
                }
                else if (ItemActivation.IsPrimaryKey(e) && list.SelectedItem is LocalReadingHistoryEntry selected)
                {
                    e.Handled = true;
                    Choose(selected.Position);
                }
            }, RoutingStrategies.Tunnel);
            dialog.KeyDown += (_, e) =>
            {
                KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
                if (e.Handled || e.Key != Key.F || e.KeyModifiers != primary) return;
                search.Focus();
                search.SelectAll();
                e.Handled = true;
            };
        }

        Grid layout = DialogFrame.Build(hint, body, footer: null, fillBody: true);
        DialogWindow.Frame(dialog, layout, modal: true);
        DialogEscape.Attach(dialog, tryCancelLocal: search == null ? null : () =>
        {
            if (search.IsComposing) return true;
            if (!search.HasText) return false;
            search.ClearAndFocus();
            return true;
        });

        void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref closed)) return;
            if (Dispatcher.UIThread.CheckAccess()) ApplyTexts(refreshRows: true);
            else Dispatcher.UIThread.Post(() => ApplyTexts(refreshRows: true));
        }

        dialog.Closed += (_, _) =>
        {
            Volatile.Write(ref closed, true);
            Texts.Changed -= OnLanguageChanged;
        };
        dialog.Opened += (_, _) =>
        {
            if (!Volatile.Read(ref closed))
            {
                Texts.Changed -= OnLanguageChanged;
                Texts.Changed += OnLanguageChanged;
                ApplyTexts(refreshRows: false);
            }
            if (search != null)
            {
                if (list.IsVisible && list.ItemCount > 0 && list.SelectedIndex < 0) list.SelectedIndex = 0;
                search.Focus();
            }
            else
            {
                dialog.Focus();
            }
        };

        ApplyFilter();
        ApplyTexts(refreshRows: false);
        return dialog;
    }

    /// <summary>Filters reading history entries across title, source, board, thread id and post number (all whitespace-separated terms must match).</summary>
    internal static IReadOnlyList<LocalReadingHistoryEntry> FilterEntries(
        IReadOnlyList<LocalReadingHistoryEntry> entries, string? query, CompareInfo? compare = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        string[] tokens = (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return entries;
        CompareInfo info = compare ?? Texts.Culture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        List<LocalReadingHistoryEntry> matches = new();
        foreach (LocalReadingHistoryEntry entry in entries)
            if (MatchesEntry(entry.Position, tokens, info, options)) matches.Add(entry);
        return matches;
    }

    private static bool MatchesEntry(LocalReadingPosition place, string[] tokens, CompareInfo info, CompareOptions options)
    {
        string board = "/" + place.Board + "/";
        foreach (string token in tokens)
        {
            bool matched = (place.Title is { } title && info.IndexOf(title, token, options) >= 0)
                || info.IndexOf(place.Source, token, options) >= 0
                || info.IndexOf(board, token, options) >= 0
                || info.IndexOf(place.Thread, token, options) >= 0
                || info.IndexOf(place.PostId, token, options) >= 0;
            if (!matched) return false;
        }
        return true;
    }

    private static int IndexOfEntry(IReadOnlyList<LocalReadingHistoryEntry> items, LocalReadingHistoryEntry target)
    {
        for (int i = 0; i < items.Count; i++)
            if (ReferenceEquals(items[i], target) || items[i].Position.ThreadId == target.Position.ThreadId) return i;
        return -1;
    }

    /// <summary>The list of the window (a seam for tests: no window needed). <paramref name="choose"/> receives the place of the row that was clicked or entered.</summary>
    internal static ListBox BuildList(IReadOnlyList<LocalReadingHistoryEntry> entries, DateTimeOffset now, Action<LocalReadingPosition> choose)
    {
        ListBox list = new()
        {
            Name = ListName, ItemsSource = entries, SelectionMode = SelectionMode.Single,
            [!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody")
        };
        AutomationProperties.SetAutomationId(list, ListName);
        AutomationProperties.SetName(list, Texts.T("resume.history.menu"));
        list.ItemTemplate = new FuncDataTemplate<LocalReadingHistoryEntry>((entry, _) =>
        {
            if (entry == null) return new TextBlock();
            (string title, string detail) = ReadingHistoryMenu.Row(entry, now);
            TextBlock titleText = new()
            {
                Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            };
            TextBlock detailText = new() { Text = detail, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            detailText.Classes.Add("workspace-meta");
            detailText.Classes.Add("tnum");
            Control icon = CommandBindings.Icon(ReadingHistoryMenu.ContinueCommandId);
            icon.VerticalAlignment = VerticalAlignment.Center;
            StackPanel lines = new() { Spacing = WorkspaceMetrics.Space2, Children = { titleText, detailText } };
            // A grid, not a horizontal stack: a stack measures its children without a width limit, so a long thread title never wrapped
            // and ran past the list edge at the window's minimum width (narrow-window sweep, 16.11.2026).
            Grid row = new()
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = WorkspaceMetrics.Space12,
                Margin = new Thickness(WorkspaceMetrics.Space4, WorkspaceMetrics.Space8),
                Children = { icon, lines }
            };
            Grid.SetColumn(lines, 1);
            AutomationProperties.SetName(row, title + ", " + detail);
            ToolTip.SetTip(row, ReadingHistoryMenu.EntryTip(entry.Position));
            return row;
        });
        // A click on a row opens it; the arrow keys only move.
        list.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>()?.DataContext is LocalReadingHistoryEntry entry) choose(entry.Position);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // Enter opens the row that has the focus. A focused ListBoxItem consumes Enter before a bubble handler of the list sees it (Avalonia 12), so the
        // key is taken in the tunnel phase; with the list itself focused, the selected row counts. The rows hold no interactive parts.
        list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!ItemActivation.IsPrimaryKey(e)) return;
            LocalReadingHistoryEntry? entry = ItemActivation.ItemAt<LocalReadingHistoryEntry>(e.Source, list)
                ?? (ReferenceEquals(e.Source, list) ? list.SelectedItem as LocalReadingHistoryEntry : null);
            if (entry == null) return;
            e.Handled = true;
            choose(entry.Position);
        }, RoutingStrategies.Tunnel);
        return list;
    }
}
