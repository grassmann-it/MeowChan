using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// A <see cref="Grid"/> that lets one <c>Auto</c> row (<see cref="CappedRow"/>) size to its content without
/// starving a following star row: when measured with finite height, the capped row's children receive at most
/// <see cref="MaxShare"/> (default half) of the height remaining after all other non-star rows and row spacing.
/// Star rows also retain their explicit minimum heights.
/// </summary>
public sealed class CappedAutoRowGrid : Grid
{
    /// <summary>Zero-based row index whose children are capped when vertical space is finite.</summary>
    public static readonly StyledProperty<int> CappedRowProperty =
        AvaloniaProperty.Register<CappedAutoRowGrid, int>(nameof(CappedRow), -1);

    /// <summary>Maximum fraction (0..1) of the shared list height given to <see cref="CappedRow"/>.</summary>
    public static readonly StyledProperty<double> MaxShareProperty =
        AvaloniaProperty.Register<CappedAutoRowGrid, double>(nameof(MaxShare), 0.5);

    static CappedAutoRowGrid() => AffectsMeasure<CappedAutoRowGrid>(CappedRowProperty, MaxShareProperty);

    /// <inheritdoc cref="CappedRowProperty"/>
    public int CappedRow
    {
        get => GetValue(CappedRowProperty);
        set => SetValue(CappedRowProperty, value);
    }

    /// <inheritdoc cref="MaxShareProperty"/>
    public double MaxShare
    {
        get => GetValue(MaxShareProperty);
        set => SetValue(MaxShareProperty, value);
    }

    /// <summary>
    /// Maximum height (dip) allowed for <see cref="CappedRow"/> inside <paramref name="availableHeight"/> after
    /// subtracting <paramref name="fixedHeight"/>. Pure, for unit tests.
    /// </summary>
    internal static double ComputeCap(double availableHeight, double fixedHeight, double maxShare)
    {
        if (!double.IsFinite(availableHeight)) return double.PositiveInfinity;
        double share = Math.Clamp(double.IsFinite(maxShare) ? maxShare : 0.5, 0, 1);
        double remaining = Math.Max(0, availableHeight - Math.Max(0, fixedHeight));
        return Math.Floor(remaining * share);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int rowCount = RowDefinitions.Count;
        int cappedRow = CappedRow;
        if (cappedRow >= 0 && cappedRow < rowCount)
        {
            double cap = double.PositiveInfinity;
            if (double.IsFinite(availableSize.Height))
            {
                double fixedHeight = RowSpacing * Math.Max(0, rowCount - 1);
                double starMinimumHeight = 0;
                bool hasVisibleStarChild = false;
                for (int row = 0; row < rowCount; row++)
                {
                    if (RowDefinitions[row].Height.IsStar)
                    {
                        starMinimumHeight += RowDefinitions[row].MinHeight;
                        foreach (Control child in Children)
                            if (child.IsVisible && Math.Clamp(GetRow(child), 0, rowCount - 1) == row)
                                hasVisibleStarChild = true;
                        continue;
                    }
                    if (row == cappedRow) continue;
                    GridLength rowLength = RowDefinitions[row].Height;
                    if (rowLength.IsAbsolute)
                    {
                        fixedHeight += rowLength.Value;
                        continue;
                    }
                    double rowHeight = 0;
                    foreach (Control child in Children)
                    {
                        if (!child.IsVisible || GetRowSpan(child) != 1 || Math.Clamp(GetRow(child), 0, rowCount - 1) != row) continue;
                        child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                        rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
                    }
                    fixedHeight += rowHeight;
                }
                cap = Math.Max(0, Math.Floor(availableSize.Height - fixedHeight - starMinimumHeight));
                if (hasVisibleStarChild) cap = Math.Min(cap, ComputeCap(availableSize.Height, fixedHeight, MaxShare));
            }

            foreach (Control child in Children)
            {
                if (Math.Clamp(GetRow(child), 0, rowCount - 1) != cappedRow) continue;
                if (double.IsPositiveInfinity(cap))
                {
                    if (!double.IsPositiveInfinity(child.MaxHeight)) child.MaxHeight = double.PositiveInfinity;
                }
                else if (double.IsPositiveInfinity(child.MaxHeight) || Math.Abs(child.MaxHeight - cap) > 0.5)
                {
                    child.MaxHeight = cap;
                }
            }
        }
        return base.MeasureOverride(availableSize);
    }
}
