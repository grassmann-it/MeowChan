using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Rule 2.2 (polish plan 04.12.2026, Tom's theme buttons): a group of equal-ranking buttons that wraps keeps one width for all of them.
/// The widest item determines how many columns fit, and the remaining items wrap into further lines of the same
/// column grid, so a wrapped group never mixes narrow and wide buttons. With <see cref="FillLine"/> (the default) the columns share the
/// whole width the panel is given: in a settings column of 280 dip the line of buttons is exactly as wide as the single stretched
/// button above it. Hidden items take no room and no gap. Heights follow the tallest item in the group; a line is never lower than
/// <see cref="MinLineHeight"/>.
/// </summary>
/// <remarks>
/// Button roles and tab order come from the caller. Standard dialog footers use <see cref="DialogFooter"/>.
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
    public static readonly StyledProperty<int> MinColumnsProperty =
        AvaloniaProperty.Register<EqualWidthWrapPanel, int>(nameof(MinColumns), 1);
    public static readonly StyledProperty<bool> BalanceRowsProperty =
        AvaloniaProperty.Register<EqualWidthWrapPanel, bool>(nameof(BalanceRows));

    static EqualWidthWrapPanel() => AffectsMeasure<EqualWidthWrapPanel>(
        ItemSpacingProperty, LineSpacingProperty, FillLineProperty, MinLineHeightProperty, MinColumnsProperty, BalanceRowsProperty);

    private double _naturalWidth;
    private double _lineHeight;

    /// <summary>The gap between two items of a line, in dip (Workspace.Space.BarGap: 8).</summary>
    public double ItemSpacing { get => GetValue(ItemSpacingProperty); set => SetValue(ItemSpacingProperty, value); }
    /// <summary>The gap between two lines, in dip.</summary>
    public double LineSpacing { get => GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }
    /// <summary>Whether the columns stretch so a line takes the panel's whole width (true) or keep the widest item's width (false).</summary>
    public bool FillLine { get => GetValue(FillLineProperty); set => SetValue(FillLineProperty, value); }
    /// <summary>The least height of a line, in dip.</summary>
    public double MinLineHeight { get => GetValue(MinLineHeightProperty); set => SetValue(MinLineHeightProperty, value); }
    /// <summary>Keeps at least this many columns. Labels may wrap inside the columns.</summary>
    public int MinColumns { get => GetValue(MinColumnsProperty); set => SetValue(MinColumnsProperty, value); }
    /// <summary>Uses the widest grid that can put the same number of buttons on every row.</summary>
    public bool BalanceRows { get => GetValue(BalanceRowsProperty); set => SetValue(BalanceRowsProperty, value); }

    /// <summary>The columns of the last layout (tests and smokes).</summary>
    internal int Columns { get; private set; }
    /// <summary>The width every item got in the last layout (tests and smokes).</summary>
    internal double ItemWidth { get; private set; }

    /// <summary>
    /// The pure grid (tests): how many columns of the widest item (<paramref name="widest"/>) fit into <paramref name="available"/>
    /// with <paramref name="spacing"/> between them, at least one and at most <paramref name="count"/>, and the width each column gets.
    /// </summary>
    internal static (int Columns, double ItemWidth) Grid(int count, double widest, double available, double spacing, bool fill,
        int minColumns = 1, bool balanceRows = false)
    {
        if (count <= 0) return (0, 0);
        widest = Math.Max(0, widest);
        spacing = Math.Max(0, spacing);
        if (!double.IsFinite(available)) return (count, widest);
        int columns = widest + spacing <= 0 ? count
            : (int)Math.Clamp(Math.Floor((available + spacing) / (widest + spacing)), 1, count);
        int minimum = Math.Clamp(minColumns, 1, count);
        if (balanceRows)
        {
            while (count % minimum != 0) minimum++;
            while (columns > minimum && count % columns != 0) columns--;
        }
        columns = Math.Max(columns, minimum);
        double room = Math.Max(0, (available - spacing * (columns - 1)) / columns);
        return (columns, fill ? room : Math.Min(widest, room));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        List<Control> items = Visible();
        _naturalWidth = 0;
        foreach (Control item in items)
        {
            item.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            _naturalWidth = Math.Max(_naturalWidth, item.DesiredSize.Width);
        }
        double spacing = Math.Max(0, ItemSpacing);
        (int columns, double width) = Grid(items.Count, _naturalWidth, availableSize.Width, spacing, FillLine, MinColumns, BalanceRows);
        Columns = columns;
        ItemWidth = width;
        if (items.Count == 0) return default;
        _lineHeight = MinLineHeight;
        foreach (Control item in items)
        {
            item.Measure(new Size(width, availableSize.Height));
            _lineHeight = Math.Max(_lineHeight, item.DesiredSize.Height);
        }
        int rows = (items.Count + columns - 1) / columns;
        return new Size(width * columns + spacing * (columns - 1), _lineHeight * rows + Math.Max(0, LineSpacing) * (rows - 1));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        List<Control> items = Visible();
        double spacing = Math.Max(0, ItemSpacing);
        double lineSpacing = Math.Max(0, LineSpacing);
        (int columns, double width) = Grid(items.Count, _naturalWidth, finalSize.Width, spacing, FillLine, MinColumns, BalanceRows);
        Columns = columns;
        ItemWidth = width;
        for (int index = 0; index < items.Count; index++)
            items[index].Arrange(new Rect(index % columns * (width + spacing),
                index / columns * (_lineHeight + lineSpacing), width, _lineHeight));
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
