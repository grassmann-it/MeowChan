using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;

namespace MeowChan.Desktop;

/// <summary>
/// SP1: the one settings row for the rows that are built in code (the markup of the settings page writes the same structure by hand, and a
/// contract test holds both to it): <c>Border.settings-divider &gt; Grid.settings-row[*,340 / Auto,Auto] &gt; (StackPanel.settings-label, control in column 1)</c>.
/// The label cell holds the label and, under it, the description; the control is in the fixed 340 dip column.
/// </summary>
internal static class SettingsRowFactory
{
    internal const string DividerClass = "settings-divider";
    internal const string RowClass = "settings-row";
    internal const string LabelClass = "settings-label";
    internal const string ControlColumnWidth = "340";

    internal static Border Create(IEnumerable<Control> labelCell, Control editor)
    {
        var cell = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        cell.Classes.Add(LabelClass);
        foreach (Control child in labelCell) cell.Children.Add(child);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*," + ControlColumnWidth),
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
        internal const double InlineFrom = 760;
        private const double ValueWidth = 340;
        private const double FieldMaximum = 400;
        private const double FieldMinimum = 320;
        private readonly Grid _row;
        private readonly Control _editor;
        private readonly (Control Field, bool Composite, double MaxWidth)[] _fields;
        private readonly bool _needsFullRow;
        private double _width = double.NaN;

        internal Layout(Grid row)
        {
            _row = row;
            _editor = row.Children[1];
            if (row.RowDefinitions.Count < 2)
                row.RowDefinitions = new RowDefinitions("Auto,Auto");
            row.Children[0].VerticalAlignment = VerticalAlignment.Top;
            _editor.VerticalAlignment = VerticalAlignment.Top;
            if (_editor is Button or ToggleSwitch or NumericUpDown)
                _editor.HorizontalAlignment = HorizontalAlignment.Left;

            _fields = _editor.GetSelfAndLogicalDescendants().OfType<Control>()
                .Where(field => field is TextBox or ComboBox)
                .Select(field => (field, IsPairedTextField(field), field.MaxWidth)).ToArray();
            _needsFullRow = _fields.Any(field => field.Composite);
        }

        internal void Apply(double width)
        {
            if (width == _width) return;
            _width = width;
            bool inline = width >= InlineFrom && !_needsFullRow;
            Grid.SetRow(_editor, inline ? 0 : 1);
            Grid.SetColumn(_editor, inline ? 1 : 0);
            _row.ColumnDefinitions[1].Width = new GridLength(inline ? ValueWidth : 0);
            _row.ColumnSpacing = inline ? 24 : 0;
            _row.RowSpacing = inline ? 0 : 8;

            double valueWidth = inline ? ValueWidth : width;
            foreach (var (field, composite, originalMaximum) in _fields)
            {
                double maximum = Math.Min(originalMaximum, Math.Min(FieldMaximum, valueWidth));
                field.MinWidth = field is TextBox && !composite ? Math.Min(FieldMinimum, maximum) : 0;
                field.MaxWidth = maximum;
                field.HorizontalAlignment = composite ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
                if (composite && field.Parent is Grid pair)
                    pair.ColumnDefinitions[0].MaxWidth = maximum;
            }
        }

        private static bool IsPairedTextField(Control field) =>
            field is TextBox && field.Parent is Grid pair && !pair.Classes.Contains(RowClass)
            && pair.ColumnDefinitions.Count >= 2 && pair.ColumnDefinitions[0].Width.IsStar
            && Grid.GetColumn(field) == 0;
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
