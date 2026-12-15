using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// A wrapping row whose lines are at least <see cref="MinLineHeight"/> high and never lower than their tallest item (narrow-window sweep,
/// 16.11.2026). A <see cref="WrapPanel"/> with <c>ItemHeight</c> gave every line exactly that height: a status text that needs two lines in a
/// narrow window or a long language was measured into one line's height and its second line vanished. Here each item is measured with the
/// row's width and unbounded height, so a wrapping text gets all its lines; the line it stands in is as high as it needs, at least the
/// minimum. Every item is arranged over its line's full height, so <c>VerticalAlignment.Center</c> centres a one-line text in a 32 dip line
/// exactly as <c>ItemHeight</c> did. Hidden items take no room and no gap.
/// </summary>
internal class MinLineWrapPanel : Panel
{
    public static readonly StyledProperty<double> ItemSpacingProperty =
        AvaloniaProperty.Register<MinLineWrapPanel, double>(nameof(ItemSpacing));
    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<MinLineWrapPanel, double>(nameof(LineSpacing));
    public static readonly StyledProperty<double> MinLineHeightProperty =
        AvaloniaProperty.Register<MinLineWrapPanel, double>(nameof(MinLineHeight));

    /// <summary>Whether an item expands to absorb unused width on its line after wrapping is determined.</summary>
    public static readonly AttachedProperty<bool> FillProperty =
        AvaloniaProperty.RegisterAttached<MinLineWrapPanel, Control, bool>("Fill");

    public static bool GetFill(Control control) => control.GetValue(FillProperty);
    public static void SetFill(Control control, bool value) => control.SetValue(FillProperty, value);

    static MinLineWrapPanel()
    {
        AffectsMeasure<MinLineWrapPanel>(ItemSpacingProperty, LineSpacingProperty, MinLineHeightProperty);
        FillProperty.Changed.AddClassHandler<Control>((item, _) => (item.Parent as MinLineWrapPanel)?.InvalidateMeasure());
    }

    /// <summary>Places a pair on opposite edges when they share one line.</summary>
    public bool AlignPairToEdges { get; set; }

    /// <summary>Below this width each visible group gets a line of its own.</summary>
    internal double WrapBelowWidth { get; init; }

    /// <summary>The gap between two items of one line, in dip.</summary>
    public double ItemSpacing { get => GetValue(ItemSpacingProperty); set => SetValue(ItemSpacingProperty, value); }
    /// <summary>The gap between two lines, in dip.</summary>
    public double LineSpacing { get => GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }
    /// <summary>The least height of a line, in dip (a line with a taller item is as high as that item).</summary>
    public double MinLineHeight { get => GetValue(MinLineHeightProperty); set => SetValue(MinLineHeightProperty, value); }

    internal bool KeepPairOnOneLine { get; init; }

    /// <summary>One line of the row: the first and the last item (indexes into the visible items), its width and its height.</summary>
    internal readonly record struct Line(int First, int Last, double Width, double Height);

    /// <summary>
    /// The pure line breaking (tests): items of the given widths and heights go left to right with <paramref name="itemSpacing"/> between them;
    /// an item that does not fit after another starts a new line (an item wider than the row stands alone on its line). A line is as high as
    /// its tallest item, at least <paramref name="minLineHeight"/>.
    /// </summary>
    internal static List<Line> Lines(IReadOnlyList<Size> items, double width, double itemSpacing, double minLineHeight)
    {
        List<Line> lines = new();
        double limit = double.IsNaN(width) ? double.PositiveInfinity : width;
        int first = 0;
        double lineWidth = 0, lineHeight = 0;
        for (int i = 0; i < items.Count; i++)
        {
            Size item = items[i];
            if (i > first && lineWidth + itemSpacing + item.Width > limit)
            {
                lines.Add(new Line(first, i - 1, lineWidth, Math.Max(minLineHeight, lineHeight)));
                first = i;
                lineWidth = 0;
                lineHeight = 0;
            }
            lineWidth += (i > first ? itemSpacing : 0) + item.Width;
            lineHeight = Math.Max(lineHeight, item.Height);
        }
        if (items.Count > 0) lines.Add(new Line(first, items.Count - 1, lineWidth, Math.Max(minLineHeight, lineHeight)));
        return lines;
    }

    private readonly List<Control> _shown = new();
    private readonly List<Size> _sizes = new();
    private readonly List<bool> _fills = new();
    private bool _hasFill;

    private void CollectShown()
    {
        _shown.Clear();
        _sizes.Clear();
        _fills.Clear();
        _hasFill = false;
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            _shown.Add(child);
            _sizes.Add(child.DesiredSize);
            bool fill = GetFill(child);
            _fills.Add(fill);
            _hasFill |= fill;
        }
    }

    private double[] FillLineWidths(Line line, double rowWidth)
    {
        int count = line.Last - line.First + 1;
        double[] widths = new double[count];
        int fillCount = 0;
        for (int k = 0; k < count; k++)
        {
            int idx = line.First + k;
            widths[k] = _sizes[idx].Width;
            if (_fills[idx]) fillCount++;
        }
        double extra = double.IsFinite(rowWidth) ? Math.Max(0, rowWidth - line.Width) : 0;
        if (fillCount == 0 || extra <= 0.01) return widths;

        bool[] capped = new bool[count];
        int open = fillCount;
        while (open > 0 && extra > 0.01)
        {
            double share = extra / open;
            double consumed = 0;
            int nextOpen = 0;
            for (int k = 0; k < count; k++)
            {
                int idx = line.First + k;
                if (!_fills[idx] || capped[k]) continue;
                double max = _shown[idx].MaxWidth;
                double room = double.IsFinite(max) ? Math.Max(0, max - widths[k]) : double.PositiveInfinity;
                if (room <= share)
                {
                    widths[k] += room;
                    consumed += room;
                    capped[k] = true;
                }
                else
                {
                    widths[k] += share;
                    consumed += share;
                    nextOpen++;
                }
            }
            if (consumed <= 0.01) break;
            extra -= consumed;
            open = nextOpen;
        }
        return widths;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Size item = new(availableSize.Width, double.PositiveInfinity);
        if (KeepPairOnOneLine && Children is [{ IsVisible: true } first, { IsVisible: true } second])
        {
            // Reserve the editor's natural width. The leading thread command can use its icon in the remaining space.
            second.Measure(item);
            double remaining = item.Width - ItemSpacing - second.DesiredSize.Width;
            first.Measure(remaining >= first.MinWidth ? item.WithWidth(remaining) : item);
            CollectShown();
        }
        else
        {
            _shown.Clear();
            _sizes.Clear();
            _fills.Clear();
            _hasFill = false;
            foreach (Control child in Children)
            {
                if (!child.IsVisible)
                {
                    child.Measure(item);
                    continue;
                }
                bool fill = GetFill(child);
                _shown.Add(child);
                _fills.Add(fill);
                _hasFill |= fill;
                if (fill)
                {
                    double minWidth = double.IsFinite(child.MinWidth) && child.MinWidth > 0 ? child.MinWidth : 0;
                    double baseMeasureWidth = minWidth > 0
                        ? (double.IsFinite(availableSize.Width) ? Math.Min(availableSize.Width, minWidth) : minWidth)
                        : availableSize.Width;
                    child.Measure(new Size(baseMeasureWidth, double.PositiveInfinity));
                    double baseWidth = minWidth > 0 ? baseMeasureWidth : child.DesiredSize.Width;
                    _sizes.Add(new Size(baseWidth, child.DesiredSize.Height));
                }
                else
                {
                    child.Measure(item);
                    _sizes.Add(child.DesiredSize);
                }
            }
        }
        List<Line> lines = Lines(_sizes, LineWidth(availableSize.Width), ItemSpacing, MinLineHeight);
        double width = 0, height = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            Line line = lines[i];
            double lineWidth = line.Width;
            double lineHeight = line.Height;
            if (_hasFill && double.IsFinite(availableSize.Width) && availableSize.Width > lineWidth)
            {
                double[] widths = FillLineWidths(line, availableSize.Width);
                double expandedWidth = 0;
                for (int j = line.First; j <= line.Last; j++)
                {
                    double itemWidth = widths[j - line.First];
                    if (j > line.First) expandedWidth += ItemSpacing;
                    expandedWidth += itemWidth;
                    if (_fills[j] && Math.Abs(itemWidth - _sizes[j].Width) > 0.01)
                    {
                        _shown[j].Measure(new Size(itemWidth, double.PositiveInfinity));
                        lineHeight = Math.Max(lineHeight, _shown[j].DesiredSize.Height);
                    }
                }
                lineWidth = expandedWidth;
            }
            width = Math.Max(width, lineWidth);
            height += lineHeight + (i > 0 ? LineSpacing : 0);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_hasFill) CollectShown();
        double y = 0;
        foreach (Line line in Lines(_sizes, LineWidth(finalSize.Width), ItemSpacing, MinLineHeight))
        {
            double[]? fillWidths = _hasFill ? FillLineWidths(line, finalSize.Width) : null;
            double lineHeight = line.Height;
            if (fillWidths != null)
            {
                for (int i = line.First; i <= line.Last; i++)
                    if (_fills[i]) lineHeight = Math.Max(lineHeight, _shown[i].DesiredSize.Height);
            }
            double x = 0;
            for (int i = line.First; i <= line.Last; i++)
            {
                if (AlignPairToEdges && _shown.Count == 2 && line.First == 0 && i == 1)
                    x = finalSize.Width - _sizes[i].Width;
                double planned = fillWidths != null ? fillWidths[i - line.First] : _sizes[i].Width;
                double itemWidth = Math.Min(planned, Math.Max(0, finalSize.Width - x));
                _shown[i].Arrange(new Rect(x, y, itemWidth, lineHeight));
                x += itemWidth + ItemSpacing;
            }
            y += lineHeight + LineSpacing;
        }
        return finalSize;
    }

    private double LineWidth(double width) => width < WrapBelowWidth ? 0 : width;
}
