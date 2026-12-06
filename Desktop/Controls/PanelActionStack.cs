using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls;

internal sealed class PanelActionStack : MinLineWrapPanel
{
    private readonly List<Control> _fillItems = new();
    private double _fillWidest;

    internal PanelActionStack(string name)
    {
        Name = name;
        ItemSpacing = LineSpacing = WorkspaceMetrics.Space8;
    }

    /// <summary>Distributes each line across equal-width columns filling the row, stacking at full width when narrow or when a label exceeds a shared column.</summary>
    internal bool FillRow { get; set; }

    /// <summary>Available width below which <see cref="FillRow"/> stacks visible buttons vertically at full width.</summary>
    internal double StackBelowWidth { get; set; }

    /// <summary>When positive, <see cref="FillRow"/> always lays the visible buttons out in this many equal columns (labels trim) and never stacks.</summary>
    internal int FixedColumns { get; set; }

    internal static void SizeButton(Button button, bool compactSpacing = false, bool fill = false)
    {
        button.Classes.Set("panel-action", true);
        button.HorizontalAlignment = fill ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        button.Padding = new Thickness(compactSpacing ? WorkspaceMetrics.Space8 : WorkspaceMetrics.Space12, 0);
        button.MinWidth = fill ? 0 : 96;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Height = WorkspaceMetrics.InputHeight;
    }

    internal static void Present(Button button, string icon, bool compactLabel = false, bool compactSpacing = false,
        bool allowIconOnly = false, bool fill = false)
    {
        SizeButton(button, compactSpacing, fill);
        double labelPadding = button.Padding.Left + button.Padding.Right;
        double gap = compactSpacing ? 4 : 8;
        if (allowIconOnly)
        {
            button.MinWidth = WorkspaceMetrics.InputHeight;
            button.Padding = new Thickness(0);
        }
        button.ContentTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<object>((content, _) =>
        {
            TextBlock text = new()
            {
                Text = content?.ToString(), Classes = { "panel-action-label" }, TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1, VerticalAlignment = VerticalAlignment.Center
            };
            text.Classes.Set("compact-action-label", compactLabel);
            Grid.SetColumn(text, 1);
            Border mark = (Border)CommandBindings.IconFromKey(icon, 16);
            mark.Bind(Border.BackgroundProperty, text.GetObservable(TextBlock.ForegroundProperty));
            if (allowIconOnly) return new FittingAction(mark, text, gap, labelPadding);
            return new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = gap, Children = { mark, text } };
        });
        ToolTip.SetTip(button, ToolTip.GetTip(button) ?? button.Content);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!FillRow) return base.MeasureOverride(availableSize);
        _fillItems.Clear();
        double widest = 0;
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            _fillItems.Add(child);
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            widest = Math.Max(widest, child.DesiredSize.Width);
        }
        _fillWidest = widest;
        if (_fillItems.Count == 0) return default;
        (int columns, double width) = ResolveFillGrid(_fillItems.Count, widest, availableSize.Width);
        double height = 0;
        double lineSpacing = Math.Max(0, LineSpacing);
        for (int start = 0; start < _fillItems.Count; start += columns)
        {
            double line = MinLineHeight;
            int end = Math.Min(_fillItems.Count, start + columns);
            for (int index = start; index < end; index++)
            {
                _fillItems[index].Measure(new Size(width, availableSize.Height));
                line = Math.Max(line, _fillItems[index].DesiredSize.Height);
            }
            height += (start > 0 ? lineSpacing : 0) + line;
        }
        int used = Math.Min(columns, _fillItems.Count);
        double spacing = Math.Max(0, ItemSpacing);
        return new Size(width * used + spacing * (used - 1), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!FillRow) return base.ArrangeOverride(finalSize);
        _fillItems.Clear();
        foreach (Control child in Children)
            if (child.IsVisible) _fillItems.Add(child);
        if (_fillItems.Count == 0) return finalSize;
        double widest = _fillWidest > 0 ? _fillWidest : _fillItems.Max(item => item.DesiredSize.Width);
        (int columns, double width) = ResolveFillGrid(_fillItems.Count, widest, finalSize.Width);
        double spacing = Math.Max(0, ItemSpacing);
        double lineSpacing = Math.Max(0, LineSpacing);
        double top = 0;
        for (int start = 0; start < _fillItems.Count; start += columns)
        {
            int end = Math.Min(_fillItems.Count, start + columns);
            double line = MinLineHeight;
            for (int index = start; index < end; index++) line = Math.Max(line, _fillItems[index].DesiredSize.Height);
            for (int index = start; index < end; index++)
                _fillItems[index].Arrange(new Rect((index - start) * (width + spacing), top, width, line));
            top += line + lineSpacing;
        }
        return finalSize;
    }

    private (int Columns, double ItemWidth) ResolveFillGrid(int count, double widest, double available)
    {
        if (count <= 0) return (0, 0);
        if (FixedColumns > 0 && double.IsFinite(available))
        {
            int fixedColumns = Math.Min(FixedColumns, count);
            double gap = Math.Max(0, ItemSpacing);
            return (fixedColumns, Math.Max(0, (available - gap * (fixedColumns - 1)) / fixedColumns));
        }
        if (double.IsFinite(available) && StackBelowWidth > 0 && available < StackBelowWidth)
            return (1, Math.Max(0, available));
        return EqualWidthWrapPanel.Grid(count, widest, available, ItemSpacing, fill: true);
    }

    private sealed class FittingAction : Border
    {
        private readonly Control _icon;
        private readonly TextBlock _label;
        private readonly Border _caption;
        private readonly double _labelPadding;

        internal FittingAction(Control icon, TextBlock label, double gap, double labelPadding)
        {
            _icon = icon;
            _label = label;
            _caption = new Border { Child = label, Margin = new Thickness(gap, 0, 0, 0) };
            _labelPadding = labelPadding;
            Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                Children = { icon, _caption } };
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            // The label stays measurable inside its collapsed caption, including after resizing or changing language.
            _icon.Measure(Size.Infinity);
            _label.Measure(Size.Infinity);
            double fullWidth = Math.Max(96 - 2, _icon.DesiredSize.Width + _caption.Margin.Left + _label.DesiredSize.Width + _labelPadding);
            _caption.IsVisible = fullWidth <= availableSize.Width;
            Size content = base.MeasureOverride(availableSize);
            return content.WithWidth(_caption.IsVisible ? fullWidth : content.Width);
        }
    }
}
