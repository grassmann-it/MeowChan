using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Avalonia.Layout;
using Avalonia.LogicalTree;

namespace MeowChan.Desktop;

/// <summary>
/// SP1: the one settings row for the rows that are built in code (the markup of the settings page writes the same structure by hand, and a
/// contract test holds both to it): <c>Border.settings-divider &gt; Grid.settings-row[*,280 / Auto,Auto] &gt; (StackPanel.settings-label, control in column 1)</c>.
/// The label cell holds the label and, under it, the description; the control is in the fixed 280 dip column.
/// </summary>
internal static class SettingsRowFactory
{
    internal const string DividerClass = "settings-divider";
    internal const string RowClass = "settings-row";
    internal const string LabelClass = "settings-label";
    internal const double ControlColumnWidth = 280;

    internal static Border Create(IEnumerable<Control> labelCell, Control editor)
    {
        var cell = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        cell.Classes.Add(LabelClass);
        foreach (Control child in labelCell) cell.Children.Add(child);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions { new(1, GridUnitType.Star), new(ControlColumnWidth, GridUnitType.Pixel) },
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 24
        };
        grid.Classes.Add(RowClass);
        Grid.SetColumn(editor, 1);
        grid.Children.Add(cell);
        grid.Children.Add(editor);
        var border = new Border { Child = grid };
        border.Classes.Add(DividerClass);
        return border;
    }

    internal sealed class Layout
    {
        internal const double InlineFrom = 560;
        private const double ColumnGap = 24;
        private readonly Grid _row;
        private readonly Control _editor;
        private readonly (Control Field, bool Composite, double MaxWidth)[] _fields;
        private readonly bool _alignValue;
        private readonly Control[] _compactFields;
        private readonly StackPanel? _label;
        private readonly TextBlock[] _hints;
        private readonly HelpButton? _help;

        internal Layout(Grid row)
        {
            _row = row;
            _editor = row.Children[1];
            if (row.RowDefinitions.Count < 2)
                row.RowDefinitions = new RowDefinitions("Auto,Auto");
            row.Children[0].VerticalAlignment = VerticalAlignment.Center;
            _editor.VerticalAlignment = VerticalAlignment.Center;
            _alignValue = IsCompactValue(_editor);
            _compactFields = _editor is StackPanel values ? values.Children.Where(IsCompactValue).ToArray() : [];

            _fields = _editor.GetSelfAndLogicalDescendants().OfType<Control>()
                .Where(field => field is TextBox or ComboBox)
                .Select(field => (field, IsPairedTextField(field), field.MaxWidth)).ToArray();

            _label = row.Children[0] as StackPanel;
            _hints = _label?.Children.OfType<TextBlock>()
                .Where(block => block.Classes.Contains("workspace-help")).ToArray() ?? [];
            if (_hints.Length == 0) return;
            foreach (TextBlock hint in _hints)
            {
                hint.TextWrapping = TextWrapping.NoWrap;
                hint.TextTrimming = TextTrimming.CharacterEllipsis;
            }
            if (_label!.Children.FirstOrDefault() is not Control label || label is LabelHelpPanel) return;
            _help = new HelpButton
            {
                Source = () => new HelpContent(
                    label.GetSelfAndLogicalDescendants().OfType<TextBlock>().FirstOrDefault()?.Text ?? string.Empty,
                    _hints.Select(hint => hint.Text ?? string.Empty).Where(text => text.Length > 0).ToArray(), [])
            };
            _label.Children.RemoveAt(0);
            _label.Children.Insert(0, new LabelHelpPanel { Spacing = 8, Children = { label, _help } });
        }

        internal void Apply(double width, double labelInset = 0)
        {
            bool inline = width >= InlineFrom;
            Grid.SetRow(_editor, inline ? 0 : 1);
            Grid.SetColumn(_editor, inline ? 1 : 0);
            _row.ColumnDefinitions[1].Width = new GridLength(inline ? ControlColumnWidth : 0);
            _row.ColumnSpacing = inline ? ColumnGap : 0;
            _row.RowSpacing = inline ? 0 : 8;
            HorizontalAlignment compactAlignment = inline ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (_alignValue) _editor.HorizontalAlignment = compactAlignment;
            foreach (Control compact in _compactFields) compact.HorizontalAlignment = compactAlignment;

            double valueWidth = inline ? ControlColumnWidth : Math.Max(0, width - labelInset);
            if (_editor.Classes.Contains("settings-path-value"))
            {
                _editor.Width = Math.Min(400, valueWidth);
                _editor.HorizontalAlignment = HorizontalAlignment.Left;
            }
            foreach (var (field, composite, originalMaximum) in _fields)
            {
                double maximum = Math.Min(originalMaximum, Math.Min(400, valueWidth));
                field.MinWidth = 0;
                field.MaxWidth = maximum;
                field.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (composite && ValueHost(field).Parent is Grid pair)
                    pair.ColumnDefinitions[0].MaxWidth = maximum;
            }

            if (_help != null)
            {
                double labelWidth = width - labelInset - (inline ? ControlColumnWidth + ColumnGap : 0);
                _help.IsVisible = _hints.Any(hint => hint.Text is { Length: > 0 } text &&
                    new FormattedText(text, Texts.Culture, hint.FlowDirection,
                        new Typeface(hint.FontFamily, hint.FontStyle, hint.FontWeight, hint.FontStretch),
                        hint.FontSize, Brushes.Transparent).Width > labelWidth);
            }
        }

        private static bool IsCompactValue(Control control) =>
            control is ToggleSwitch or NumericUpDown || control is Button { HorizontalAlignment: not HorizontalAlignment.Stretch }
            || control is DockPanel dock && dock.Classes.Contains("settings-compact-value");

        private static Control ValueHost(Control field) =>
            field.Parent is DockPanel dock && dock.Classes.Contains("settings-reset-value") ? dock : field;

        private static bool IsPairedTextField(Control field) =>
            field is TextBox && ValueHost(field) is { Parent: Grid pair } host && !pair.Classes.Contains(RowClass)
            && pair.ColumnDefinitions.Count >= 2 && pair.ColumnDefinitions[0].Width.IsStar
            && Grid.GetColumn(host) == 0;
    }

    internal static Grid Actions(params Button[] buttons)
    {
        Grid grid = new() { Classes = { "settings-actions" } };
        for (int index = 0; index < buttons.Length; index++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            Grid.SetColumn(buttons[index], index);
            grid.Children.Add(buttons[index]);
        }
        return grid;
    }
}
