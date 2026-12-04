using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Rule 2.2 (polish plan 04.12.2026, Tom's theme buttons): a group of equal-ranking buttons that wraps keeps one width for all of them.
/// Every visible item is as wide as the widest item needs; as many go in a line as fit, the rest wrap into further lines of the same
/// column grid, so a wrapped group never mixes narrow and wide buttons. With <see cref="FillLine"/> (the default) the columns share the
/// whole width the panel is given: in a settings column of 280 dip the line of buttons is exactly as wide as the single stretched
/// button above it. Hidden items take no room and no gap. Heights follow the tallest item of each line; a line is never lower than
/// <see cref="MinLineHeight"/>.
/// </summary>
/// <remarks>
/// Only for buttons of one rank (Create, Import, Export, Remove). A primary or destructive action keeps its own class; a dialog footer
/// keeps <see cref="DialogFooter"/>, whose buttons are as wide as their text.
/// </remarks>
internal sealed class EqualWidthWrapPanel : Panel
{
    public static readonly StyledProperty<double> ItemSpacingProperty =
        AvaloniaProperty.Register<EqualWidthWrapPanel, double>(nameof(ItemSpacing), 8);
    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<EqualWidthWrapPanel, double>(nameof(LineSpacing), 8);
    public static readonly StyledProperty<bool> FillLineProperty =
        AvaloniaProperty.Register<EqualWidthWrapPanel, bool>(nameof(FillLine), true);
    public static readonly StyledProperty<double> MinLineHeightProperty =
        AvaloniaProperty.Register<EqualWidthWrapPanel, double>(nameof(MinLineHeight));

    static EqualWidthWrapPanel() =>
        AffectsMeasure<EqualWidthWrapPanel>(ItemSpacingProperty, LineSpacingProperty, FillLineProperty, MinLineHeightProperty);

    /// <summary>The gap between two items of a line, in dip (Workspace.Space.BarGap: 8).</summary>
    public double ItemSpacing { get => GetValue(ItemSpacingProperty); set => SetValue(ItemSpacingProperty, value); }
    /// <summary>The gap between two lines, in dip.</summary>
    public double LineSpacing { get => GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }
    /// <summary>Whether the columns stretch so a line takes the panel's whole width (true) or keep the widest item's width (false).</summary>
    public bool FillLine { get => GetValue(FillLineProperty); set => SetValue(FillLineProperty, value); }
    /// <summary>The least height of a line, in dip.</summary>
    public double MinLineHeight { get => GetValue(MinLineHeightProperty); set => SetValue(MinLineHeightProperty, value); }

    /// <summary>The columns of the last layout (tests and smokes).</summary>
    internal int Columns { get; private set; }
    /// <summary>The width every item got in the last layout (tests and smokes).</summary>
    internal double ItemWidth { get; private set; }

    /// <summary>
    /// The pure grid (tests): how many columns of the widest item (<paramref name="widest"/>) fit into <paramref name="available"/>
    /// with <paramref name="spacing"/> between them, at least one and at most <paramref name="count"/>, and the width each column gets.
    /// </summary>
    internal static (int Columns, double ItemWidth) Grid(int count, double widest, double available, double spacing, bool fill)
    {
        if (count <= 0) return (0, 0);
        widest = Math.Max(0, widest);
        spacing = Math.Max(0, spacing);
        if (!double.IsFinite(available)) return (count, widest);
        int columns = widest + spacing <= 0 ? count
            : (int)Math.Clamp(Math.Floor((available + spacing) / (widest + spacing)), 1, count);
        double width = fill ? Math.Max(widest, (available - spacing * (columns - 1)) / columns) : widest;
        // A single item wider than the room is given the room; it trims or wraps its own text.
        if (columns == 1) width = fill ? Math.Max(0, available) : Math.Min(widest, Math.Max(0, available));
        return (columns, width);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        List<Control> items = Visible();
        double widest = 0;
        foreach (Control item in items)
        {
            item.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            widest = Math.Max(widest, item.DesiredSize.Width);
        }
        (int columns, double width) = Grid(items.Count, widest, availableSize.Width, ItemSpacing, FillLine);
        Columns = columns;
        ItemWidth = width;
        if (items.Count == 0) return default;
        double height = 0;
        for (int start = 0; start < items.Count; start += columns)
        {
            double line = MinLineHeight;
            for (int index = start; index < Math.Min(items.Count, start + columns); index++)
            {
                items[index].Measure(new Size(width, availableSize.Height));
                line = Math.Max(line, items[index].DesiredSize.Height);
            }
            height += (start > 0 ? LineSpacing : 0) + line;
        }
        int used = Math.Min(columns, items.Count);
        return new Size(width * used + ItemSpacing * (used - 1), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        List<Control> items = Visible();
        if (items.Count == 0 || Columns == 0) return finalSize;
        int columns = Columns;
        double width = ItemWidth;
        // A wider final size (a stretched panel) gives a filling grid the extra room too.
        if (FillLine && columns > 0)
            width = Math.Max(width, (finalSize.Width - ItemSpacing * (columns - 1)) / columns);
        double top = 0;
        for (int start = 0; start < items.Count; start += columns)
        {
            int end = Math.Min(items.Count, start + columns);
            double line = MinLineHeight;
            for (int index = start; index < end; index++) line = Math.Max(line, items[index].DesiredSize.Height);
            for (int index = start; index < end; index++)
                items[index].Arrange(new Rect((index - start) * (width + ItemSpacing), top, width, line));
            top += line + LineSpacing;
        }
        return finalSize;
    }

    private List<Control> Visible()
    {
        List<Control> items = new(Children.Count);
        foreach (Control child in Children)
            if (child.IsVisible) items.Add(child);
        return items;
    }
}
