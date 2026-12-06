using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal static class CommandPaletteDialog
{
    internal sealed record Entry(string Id, string Label, string? Shortcut);

    internal static Window Create(IEnumerable<string> commandIds)
    {
        string title = CommandCatalog.Label("workspace.command-palette");
        Entry[] entries = commandIds.Select(id => new Entry(id, CommandCatalog.Label(id), CommandCatalog.ShortcutDisplay(id)))
            .OrderBy(entry => entry.Label, StringComparer.Create(Texts.Culture, ignoreCase: true)).ToArray();
        Window window = DialogWindow.Create(title, DialogSize.M, modal: true, heightToContent: true);
        AutomationProperties.SetAutomationId(window, "CommandPalette");
        string searchLabel = Texts.T("command.palette.search");
        TextBox search = new() { Name = "CommandPaletteSearch", Watermark = searchLabel };
        AutomationProperties.SetName(search, searchLabel);
        ListBox results = new()
        {
            Name = "CommandPaletteResults",
            MaxHeight = WorkspaceMetrics.DialogPreferredSize(DialogSize.M).Height - 3 * WorkspaceMetrics.TitleBarHeight,
            ItemTemplate = new FuncDataTemplate<Entry>((entry, _) => entry == null ? null : BuildRow(entry))
        };
        AutomationProperties.SetName(results, Texts.T("command.palette.results"));
        results.ContainerPrepared += (_, e) =>
        {
            if (e.Container is ListBoxItem { Content: Entry entry })
                AutomationProperties.SetName(e.Container, entry.Label);
        };
        WorkspaceEmptyState empty = WorkspaceEmptyState.Create("CommandPaletteEmpty", Texts.T("command.palette.empty"));
        AutomationProperties.SetLiveSetting(empty.Sentence!, AutomationLiveSetting.Polite);
        Button run = new() { Name = "CommandPaletteRun", Content = Texts.T("command.palette.run") };
        run.Classes.Add("primary");
        Button cancel = new() { Content = Texts.T("action.cancel") };

        Grid body = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = WorkspaceMetrics.Space8,
            Margin = new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset, WorkspaceMetrics.SectionInset)
        };
        Grid resultArea = new();
        resultArea.Children.Add(results);
        resultArea.Children.Add(empty);
        Grid.SetRow(resultArea, 1);
        body.Children.Add(search);
        body.Children.Add(resultArea);
        DialogWindow.Frame(window, DialogFrame.Build(null, body, DialogFooter.Build(run, [cancel]), fillBody: true), modal: true);

        void Refresh()
        {
            Entry[] matches = Filter(entries, search.Text, Texts.Culture.CompareInfo);
            results.ItemsSource = matches;
            results.SelectedIndex = matches.Length > 0 ? 0 : -1;
            results.IsVisible = matches.Length > 0;
            empty.IsVisible = matches.Length == 0;
            run.IsEnabled = results.SelectedItem != null;
        }

        bool SearchIsComposing() => search.IsKeyboardFocusWithin
            && search.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

        void Execute()
        {
            if (results.SelectedItem is Entry selected) window.Close(selected.Id);
        }

        search.TextChanged += (_, _) => Refresh();
        results.SelectionChanged += (_, _) => run.IsEnabled = results.SelectedItem != null;
        results.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
                Execute();
        };
        search.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || !results.IsVisible || SearchIsComposing()) return;
            if (e.Key is Key.Down or Key.Up)
            {
                results.SelectedIndex = Math.Clamp(results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, results.ItemCount - 1);
                results.ScrollIntoView(results.SelectedIndex);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None
                && (search.IsKeyboardFocusWithin || results.IsKeyboardFocusWithin) && results.SelectedItem != null && !SearchIsComposing())
            {
                e.Handled = true;
                Execute();
            }
        };
        run.Click += (_, _) => Execute();
        cancel.Click += (_, _) => window.Close(null);
        window.Opened += (_, _) => search.Focus();
        DialogEscape.Attach(window, tryCancelLocal: SearchIsComposing, close: () => window.Close(null));
        Refresh();
        return window;
    }

    private static Control BuildRow(Entry entry)
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        Control icon = CommandBindings.Icon(entry.Id);
        icon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        row.Children.Add(icon);
        TextBlock label = new() { Text = entry.Label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        if (entry.Shortcut != null)
        {
            // The shortcut column is secondary data: muted, and tabular so the rows line up.
            TextBlock shortcut = new() { Text = entry.Shortcut, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Classes = { "workspace-meta", "tnum" } };
            Grid.SetColumn(shortcut, 2);
            row.Children.Add(shortcut);
        }
        return row;
    }

    internal static Entry[] Filter(IEnumerable<Entry> entries, string? query, CompareInfo compare)
    {
        string[] words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return entries.Where(entry => words.All(word => compare.IndexOf(entry.Label, word, options) >= 0
            || entry.Shortcut is { } shortcut && compare.IndexOf(shortcut, word, options) >= 0)).ToArray();
    }
}
