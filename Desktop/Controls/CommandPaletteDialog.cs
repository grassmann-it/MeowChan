using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

internal static class CommandPaletteDialog
{
    private const double MinimumFuzzyScore = 20;
    private const CompareOptions DirectCompareOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    internal sealed record Entry(string Id, string Label, string? Shortcut, string? Area = null, string? EnglishLabel = null, bool ShowArea = false);

    internal static Entry[] BuildEntries(IEnumerable<string> commandIds)
    {
        StringComparer labelComparer = StringComparer.Create(Texts.Culture, ignoreCase: true);
        (string Id, string Label, string? Shortcut, string? Area, string? EnglishLabel)[] raw = commandIds
            .Distinct(StringComparer.Ordinal)
            .Select(id =>
            {
                CommandCatalog.TryGet(id, out CommandDefinition? definition);
                return (
                    Id: id,
                    Label: CommandCatalog.Label(id),
                    Shortcut: CommandCatalog.ShortcutDisplay(id),
                    Area: ResolveArea(definition),
                    EnglishLabel: definition?.LabelEn);
            })
            .ToArray();

        Dictionary<string, int> labelCounts = new(labelComparer);
        foreach (var item in raw)
            labelCounts[item.Label] = labelCounts.TryGetValue(item.Label, out int count) ? count + 1 : 1;

        return raw
            .Select(item => new Entry(
                item.Id,
                item.Label,
                item.Shortcut,
                item.Area,
                item.EnglishLabel,
                ShowArea: labelCounts[item.Label] > 1 && !string.IsNullOrEmpty(item.Area)))
            .OrderBy(entry => entry.Label, labelComparer)
            .ThenBy(entry => entry.Area ?? string.Empty, labelComparer)
            .ThenBy(entry => entry.Id, StringComparer.Ordinal)
            .ToArray();
    }

    internal static string AccessibleName(Entry entry) =>
        entry.ShowArea && !string.IsNullOrEmpty(entry.Area) ? $"{entry.Label} · {entry.Area}" : entry.Label;

    private static string? ResolveArea(CommandDefinition? definition)
    {
        if (definition == null) return null;
        if (definition.ExecutionContexts is ["tagging"])
            return CommandCatalog.Label("navigation.tagging");
        return ShortcutGroups.Label(ShortcutGroups.Primary(definition));
    }

    internal static Window Create(IEnumerable<string> commandIds)
    {
        string title = CommandCatalog.Label("workspace.command-palette");
        Entry[] entries = BuildEntries(commandIds);
        Window window = DialogWindow.Create(title, DialogSize.L, modal: true);
        AutomationProperties.SetAutomationId(window, "CommandPalette");
        string searchLabel = Texts.T("command.palette.search");
        SearchBox search = new() { Name = "CommandPaletteSearch", PlaceholderText = searchLabel, Watermark = searchLabel };
        AutomationProperties.SetName(search, searchLabel);
        ListBox results = new()
        {
            Name = "CommandPaletteResults",
            Padding = default, BorderThickness = default,
            ItemsPanel = new FuncTemplate<Panel>(() => new StackPanel()),
            ItemTemplate = new FuncDataTemplate<Entry>((entry, _) => entry == null ? null : BuildRow(entry))
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalSnapPointsType(results, SnapPointsType.Mandatory);
        ResultsViewport viewport = new()
        {
            Child = results, VerticalAlignment = VerticalAlignment.Top, UseLayoutRounding = false,
            [!ResultsViewport.RowHeightProperty] = new DynamicResourceExtension("Workspace.Layout.RowHeight.Comfortable")
        };
        AutomationProperties.SetName(results, Texts.T("command.palette.results"));
        results.ContainerPrepared += (_, e) =>
        {
            if (e.Container is ListBoxItem { Content: Entry entry } item)
            {
                item[!Layoutable.HeightProperty] = viewport[!ResultsViewport.RowHeightProperty];
                AutomationProperties.SetName(item, AccessibleName(entry));
                if (e.Index == results.SelectedIndex)
                    KeyboardNavigation.SetTabOnceActiveElement(results, item);
            }
        };
        WorkspaceEmptyState empty = WorkspaceEmptyState.Create("CommandPaletteEmpty", Texts.T("command.palette.empty"));
        AutomationProperties.SetLiveSetting(empty.Sentence!, AutomationLiveSetting.Polite);
        Button run = new() { Name = "CommandPaletteRun", Content = Texts.T("command.palette.run") };
        run.Classes.Add("primary");
        Button cancel = new() { Content = Texts.T("action.cancel") };
        cancel.Classes.Add("subtle");

        Grid body = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = WorkspaceMetrics.Space8
        };
        Grid resultArea = new();
        resultArea.Children.Add(viewport);
        resultArea.Children.Add(empty);
        Grid.SetRow(resultArea, 1);
        body.Children.Add(search);
        body.Children.Add(resultArea);
        DialogWindow.Frame(window, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(run, [cancel]), fillBody: true), modal: true);

        void Refresh()
        {
            Entry[] matches = Filter(entries, search.Text, Texts.Culture.CompareInfo);
            results.ItemsSource = matches;
            KeyboardNavigation.SetTabOnceActiveElement(results, null);
            results.SelectedIndex = matches.Length > 0 ? 0 : -1;
            if (results.SelectedIndex >= 0 && results.ContainerFromIndex(results.SelectedIndex) is Control selected)
                KeyboardNavigation.SetTabOnceActiveElement(results, selected);
            viewport.IsVisible = matches.Length > 0;
            empty.IsVisible = matches.Length == 0;
            run.IsEnabled = results.SelectedItem != null;
        }

        bool SearchIsComposing() => search.IsKeyboardFocusWithin && search.IsComposing;

        void Execute(Entry? entry)
        {
            if (entry != null) window.Close(entry.Id);
        }

        search.TextChanged += (_, _) => Refresh();
        results.SelectionChanged += (_, _) =>
        {
            run.IsEnabled = results.SelectedItem != null;
            if (results.SelectedIndex >= 0 && results.ContainerFromIndex(results.SelectedIndex) is Control selected)
                KeyboardNavigation.SetTabOnceActiveElement(results, selected);
        };
        results.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { Content: Entry entry })
                Execute(entry);
        };
        search.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || !viewport.IsVisible || SearchIsComposing()) return;
            if (e.Key is Key.Down or Key.Up)
            {
                results.SelectedIndex = Math.Clamp(results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, results.ItemCount - 1);
                results.ScrollIntoView(results.SelectedIndex);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        // Activate the focused result before Enter reaches the dialog's other input handlers.
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || SearchIsComposing()) return;
            if (e.Source is Visual source && results.IsVisualAncestorOf(source)
                && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { Content: Entry entry })
            {
                e.Handled = true;
                Execute(entry);
            }
            else if (search.IsFocused && results.SelectedItem is Entry selected)
            {
                e.Handled = true;
                Execute(selected);
            }
        }, RoutingStrategies.Tunnel);
        run.Click += (_, _) => Execute(results.SelectedItem as Entry);
        cancel.Click += (_, _) => window.Close(null);
        window.Opened += (_, _) => search.Focus();
        DialogEscape.Attach(window, tryCancelLocal: SearchIsComposing, close: () => window.Close(null));
        Refresh();
        return window;
    }

    private static Control BuildRow(Entry entry)
    {
        bool showArea = entry.ShowArea && !string.IsNullOrEmpty(entry.Area);
        Grid row = new()
        {
            ColumnDefinitions = new ColumnDefinitions(showArea ? "Auto,*,Auto,Auto" : "Auto,*,Auto"),
            ColumnSpacing = WorkspaceMetrics.Space8
        };
        Control icon = CommandBindings.Icon(entry.Id);
        icon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        row.Children.Add(icon);
        TextBlock label = new()
        {
            Text = entry.Label,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        if (showArea)
        {
            Border area = WorkspaceChips.MarkReadOnly(WorkspaceChips.CreateBadge("CommandPaletteArea", entry.Area!, compact: true));
            if (area.Child is TextBlock areaLabel) areaLabel.Name = "CommandPaletteArea";
            area.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            Grid.SetColumn(area, 2);
            row.Children.Add(area);
        }
        if (entry.Shortcut != null)
        {
            Border shortcut = new()
            {
                Child = new TextBlock { Text = entry.Shortcut, Classes = { "tnum" } },
                Classes = { KeyCapText.CapClass },
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            Grid.SetColumn(shortcut, showArea ? 3 : 2);
            row.Children.Add(shortcut);
        }
        return row;
    }

    private sealed class ResultsViewport : Decorator
    {
        internal static readonly StyledProperty<double> RowHeightProperty =
            AvaloniaProperty.Register<ResultsViewport, double>("RowHeight", 40);

        static ResultsViewport() => AffectsMeasure<ResultsViewport>(RowHeightProperty);

        protected override Size MeasureOverride(Size availableSize) => base.MeasureOverride(WholeRows(availableSize));
        protected override Size ArrangeOverride(Size finalSize) => base.ArrangeOverride(WholeRows(finalSize));

        private Size WholeRows(Size size)
        {
            double rowHeight = GetValue(RowHeightProperty);
            return double.IsFinite(size.Height) ? size.WithHeight(Math.Floor(size.Height / rowHeight) * rowHeight) : size;
        }
    }

    internal static Entry[] Filter(IEnumerable<Entry> entries, string? query, CompareInfo compare)
    {
        Entry[] source = entries as Entry[] ?? entries.ToArray();
        string[] words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return source.ToArray();

        string[] foldedWords = words.Select(word => MeowChan.SettingsSearchMatcher.Fold(word)).ToArray();
        bool[] allowFuzzy = words.Select(word => word.All(char.IsLetterOrDigit)).ToArray();
        string? foldedPhrase = words.Length > 1 ? string.Join(' ', foldedWords) : null;

        List<(Entry Entry, double Score, int Order)> scored = new();
        for (int index = 0; index < source.Length; index++)
        {
            Entry entry = source[index];
            if (ScoreEntry(entry, words, foldedWords, allowFuzzy, foldedPhrase, compare) is double score)
                scored.Add((entry, score, index));
        }

        return scored
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Order)
            .Select(item => item.Entry)
            .ToArray();
    }

    private static double? ScoreEntry(Entry entry, string[] rawWords, string[] foldedWords, bool[] allowFuzzy,
        string? foldedPhrase, CompareInfo compare)
    {
        string? englishLabel = entry.EnglishLabel
            ?? (CommandCatalog.TryGet(entry.Id, out CommandDefinition? definition) ? definition?.LabelEn : null);
        string foldedLabel = MeowChan.SettingsSearchMatcher.Fold(entry.Label);
        string? foldedEnglish = string.IsNullOrEmpty(englishLabel) ? null : MeowChan.SettingsSearchMatcher.Fold(englishLabel);
        string? foldedShortcut = string.IsNullOrEmpty(entry.Shortcut) ? null : MeowChan.SettingsSearchMatcher.Fold(entry.Shortcut);
        string? foldedArea = string.IsNullOrEmpty(entry.Area) ? null : MeowChan.SettingsSearchMatcher.Fold(entry.Area);
        string? foldedKey = null;

        double total = 0;
        for (int index = 0; index < rawWords.Length; index++)
        {
            string rawWord = rawWords[index];
            string foldedWord = foldedWords[index];
            double best = DirectTextScore(entry.Label, foldedLabel, rawWord, foldedWord, compare, 140, 120, 95);
            best = Math.Max(best, DirectTextScore(englishLabel, foldedEnglish, rawWord, foldedWord, compare, 105, 95, 90));
            best = Math.Max(best, DirectIdScore(entry.Id, rawWord));
            best = Math.Max(best, DirectShortcutScore(entry.Shortcut, foldedShortcut, rawWord, foldedWord, compare));
            best = Math.Max(best, DirectTextScore(entry.Area, foldedArea, rawWord, foldedWord, compare, 65, 65, 60));

            if (best <= 0 && allowFuzzy[index] && foldedWord.Length > 0)
            {
                foldedKey ??= MeowChan.SettingsSearchMatcher.FoldKey(entry.Id);
                ReadOnlySpan<char> querySpan = foldedWord.AsSpan();
                double fuzzy = BestFuzzyWordScore(querySpan, foldedLabel, 0.8);
                fuzzy = Math.Max(fuzzy, BestFuzzyWordScore(querySpan, foldedEnglish, 0.7));
                fuzzy = Math.Max(fuzzy, BestFuzzyWordScore(querySpan, foldedKey, 0.6, minWordLength: 2));
                if (fuzzy >= MinimumFuzzyScore) best = fuzzy;
            }

            if (best <= 0) return null;
            total += best;
        }

        if (!string.IsNullOrWhiteSpace(foldedPhrase))
        {
            int labelAt = foldedLabel.IndexOf(foldedPhrase, StringComparison.Ordinal);
            if (labelAt == 0) total += 30;
            else if (labelAt > 0) total += 15;
            else if (!string.IsNullOrEmpty(foldedArea)
                && (foldedLabel + " " + foldedArea).IndexOf(foldedPhrase, StringComparison.Ordinal) >= 0)
                total += 15;
            else if (!string.IsNullOrEmpty(foldedEnglish)
                && foldedEnglish.IndexOf(foldedPhrase, StringComparison.Ordinal) >= 0)
                total += 10;
        }

        return total;
    }

    private static double DirectTextScore(string? text, string? foldedText, string rawWord, string foldedWord,
        CompareInfo compare, double exactScore, double wordStartScore, double substringScore)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        bool directHit = compare.IndexOf(text, rawWord, DirectCompareOptions) >= 0;
        bool foldedHit = foldedWord.Length > 0 && !string.IsNullOrEmpty(foldedText)
            && foldedText.IndexOf(foldedWord, StringComparison.Ordinal) >= 0;
        if (!directHit && !foldedHit) return 0;
        if (foldedWord.Length > 0 && string.Equals(foldedText, foldedWord, StringComparison.Ordinal)
            || compare.Compare(text, rawWord, DirectCompareOptions) == 0)
            return exactScore;
        if (directHit && IsWordStartMatch(text, rawWord, compare)
            || foldedHit && IsFoldedWordStartMatch(foldedText!, foldedWord))
            return wordStartScore;
        return substringScore;
    }

    private static double DirectIdScore(string id, string rawWord)
    {
        if (string.Equals(id, rawWord, StringComparison.OrdinalIgnoreCase)) return 100;
        if (id.IndexOf(rawWord, StringComparison.OrdinalIgnoreCase) >= 0) return 85;
        return 0;
    }

    private static double DirectShortcutScore(string? shortcut, string? foldedShortcut, string rawWord, string foldedWord,
        CompareInfo compare)
    {
        if (string.IsNullOrEmpty(shortcut)) return 0;
        bool directHit = compare.IndexOf(shortcut, rawWord, DirectCompareOptions) >= 0;
        bool foldedHit = foldedWord.Length > 0 && !string.IsNullOrEmpty(foldedShortcut)
            && foldedShortcut.IndexOf(foldedWord, StringComparison.Ordinal) >= 0;
        if (!directHit && !foldedHit) return 0;
        return compare.Compare(shortcut, rawWord, DirectCompareOptions) == 0 ? 85 : 80;
    }

    private static bool IsWordStartMatch(string text, string pattern, CompareInfo compare)
    {
        int index = 0;
        while (index < text.Length)
        {
            int hit = compare.IndexOf(text, pattern, index, DirectCompareOptions);
            if (hit < 0) return false;
            if (hit == 0 || !char.IsLetterOrDigit(text[hit - 1])) return true;
            index = hit + 1;
        }
        return false;
    }

    private static bool IsFoldedWordStartMatch(string foldedText, string foldedPattern)
    {
        int index = 0;
        while (index < foldedText.Length)
        {
            int hit = foldedText.IndexOf(foldedPattern, index, StringComparison.Ordinal);
            if (hit < 0) return false;
            if (hit == 0 || !char.IsLetterOrDigit(foldedText[hit - 1])) return true;
            index = hit + 1;
        }
        return false;
    }

    private static double BestFuzzyWordScore(ReadOnlySpan<char> queryWord, string? foldedText, double weight, int minWordLength = 1)
    {
        if (string.IsNullOrEmpty(foldedText)) return 0;
        double best = 0;
        int start = -1;
        for (int index = 0; index <= foldedText.Length; index++)
        {
            bool isWordChar = index < foldedText.Length && char.IsLetterOrDigit(foldedText[index]);
            if (isWordChar && start < 0) start = index;
            else if (!isWordChar && start >= 0)
            {
                int length = index - start;
                if (length >= minWordLength)
                {
                    double score = MeowChan.SettingsSearchMatcher.ScoreWord(queryWord, foldedText.AsSpan(start, length),
                        fuzzy: true, out _, out _, out _);
                    if (score > 0)
                    {
                        double weighted = score * weight;
                        if (weighted > best) best = weighted;
                    }
                }
                start = -1;
            }
        }
        return best;
    }
}
