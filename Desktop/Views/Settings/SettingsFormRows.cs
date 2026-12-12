using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop;

namespace MeowChan;

/// <summary>Keeps settings in their declared tab order, packing visible fields across each row.</summary>
public sealed class SettingsFormRows : StackPanel
{
    private static readonly double Gap = WorkspaceMetrics.Space24;
    private readonly List<(Control Field, Rect Slot)> _slots = [];
    private bool _twoColumns;

    internal bool TwoColumns
    {
        get => _twoColumns;
        set
        {
            if (_twoColumns == value) return;
            _twoColumns = value;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!TwoColumns || !double.IsFinite(availableSize.Width)) return base.MeasureOverride(availableSize);
        _slots.Clear();
        double cell = Math.Max(0, (availableSize.Width - Gap) / 2);
        double y = 0, rowHeight = 0;
        bool right = false;
        foreach (Control field in Children)
        {
            if (!field.IsVisible) continue;
            bool pair = field is Border { Child: Grid row } && field.Classes.Contains("settings-divider")
                && row.Classes.Contains("settings-row");
            if (!pair && right)
            {
                y += rowHeight;
                rowHeight = 0;
                right = false;
            }
            double width = pair ? cell : availableSize.Width;
            field.Measure(new Size(width, double.PositiveInfinity));
            _slots.Add((field, new Rect(right ? cell + Gap : 0, y, width, field.DesiredSize.Height)));
            rowHeight = Math.Max(rowHeight, field.DesiredSize.Height);
            if (!pair || right)
            {
                y += rowHeight;
                rowHeight = 0;
            }
            right = pair && !right;
        }
        return new Size(availableSize.Width, y + rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!TwoColumns) return base.ArrangeOverride(finalSize);
        foreach (var (field, slot) in _slots) field.Arrange(slot);
        return finalSize;
    }
}
