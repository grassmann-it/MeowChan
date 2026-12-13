using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;

namespace MeowChan;

/// <summary>Balances consecutive blocks into independently stacked columns in declared tab order.</summary>
public sealed class SettingsFormRows : StackPanel
{
    internal const double ReadingWidth = 600;
    private const double MinimumColumnWidth = 440;
    private const double HeightHysteresis = 16;
    private const double Gap = WorkspaceMetrics.Space24;
    internal const double MinimumTwoColumnWidth = 2 * MinimumColumnWidth + Gap;

    internal static readonly AttachedProperty<(bool Wide, double Viewport)> LayoutProperty =
        AvaloniaProperty.RegisterAttached<SettingsFormRows, Control, (bool, double)>("Layout", inherits: true);

    private readonly List<(Control Field, Rect Slot)> _slots = [];
    private readonly Dictionary<int, (int End, int Structure, int Split)> _splits = [];
    private (double Width, double Viewport, bool Wide, int Structure) _lastMeasure;
    private bool _preferColumns;
    private bool _hasColumns;
    private bool _arrangedWithColumns;

    static SettingsFormRows() => AffectsMeasure<SettingsFormRows>(LayoutProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!double.IsFinite(availableSize.Width))
        {
            _hasColumns = false;
            _slots.Clear();
            return base.MeasureOverride(availableSize);
        }

        double width = availableSize.Width;
        double readingWidth = Math.Min(width, ReadingWidth);
        var (wide, viewport) = GetValue(LayoutProperty);
        // Conditional rows and inline errors can grow without moving either column's blocks.
        bool canUseColumns = wide && width >= MinimumTwoColumnWidth && viewport > 0;
        if (canUseColumns)
        {
            var measure = (Width: width, Viewport: viewport, Wide: wide, Structure: StructureOf(0, Children.Count));
            if (measure != _lastMeasure)
            {
                if (width != _lastMeasure.Width) _splits.Clear();
                _lastMeasure = measure;
                _preferColumns = MeasureStack(readingWidth) > viewport + (_preferColumns ? 0 : HeightHysteresis);
            }
        }

        _slots.Clear();
        _hasColumns = false;
        double columnWidth = Math.Min(readingWidth, (width - Gap) / 2);
        double y = 0;
        int start = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            Control field = Children[i];
            if (!field.IsVisible || !SpansColumns(field)) continue;
            AddBand(start, i);
            if (canUseColumns) SetRemainingViewport(field, width, viewport - y);
            AddField(field, 0, width, ref y);
            start = i + 1;
        }
        AddBand(start, Children.Count);
        return new Size(width, Math.Max(0, y - Spacing));

        void AddBand(int from, int to)
        {
            if (from >= to) return;
            if (!canUseColumns || !_preferColumns || to - from < 2)
            {
                AddStack(from, to, 0, readingWidth, ref y);
                return;
            }

            int structure = StructureOf(from, to);
            if (!_splits.TryGetValue(from, out var band) || band.End != to || band.Structure != structure)
            {
                band = (to, structure, FindSplit(from, to, columnWidth));
                _splits[from] = band;
            }
            int split = band.Split;
            if (split == to)
            {
                AddStack(from, to, 0, readingWidth, ref y);
                return;
            }

            _hasColumns = true;
            double right = y;
            AddStack(from, split, 0, columnWidth, ref y);
            AddStack(split, to, columnWidth + Gap, columnWidth, ref right);
            y = Math.Max(y, right);
        }
    }

    private int StructureOf(int start, int end)
    {
        HashCode structure = new();
        for (int i = start; i < end; i++)
        {
            Control field = Children[i];
            structure.Add(field);
            if (!StaysWithPrevious(field)) structure.Add(field.IsVisible);
            if (field is Expander expander) structure.Add(expander.IsExpanded);
        }
        return structure.ToHashCode();
    }

    private static void SetRemainingViewport(Control field, double width, double remaining)
    {
        SettingsFormRows? form = field as SettingsFormRows ?? (field as Expander)?.Content as SettingsFormRows;
        if (form == null) return;
        if (field != form)
        {
            field.Measure(new Size(width, double.PositiveInfinity));
            remaining -= Math.Max(0, field.DesiredSize.Height - form.DesiredSize.Height);
        }
        form.SetValue(LayoutProperty, (true, Math.Max(double.Epsilon, remaining - form.Margin.Top - form.Margin.Bottom)));
    }

    private double MeasureStack(double width)
    {
        double height = 0;
        foreach (Control field in Children)
        {
            if (!field.IsVisible) continue;
            field.Measure(new Size(width, double.PositiveInfinity));
            height += field.DesiredSize.Height + Spacing;
        }
        return Math.Max(0, height - Spacing);
    }

    private int FindSplit(int start, int end, double width)
    {
        double total = 0;
        for (int i = start; i < end; i++)
        {
            Control field = Children[i];
            if (!field.IsVisible) continue;
            field.Measure(new Size(width, double.PositiveInfinity));
            total += field.DesiredSize.Height + Spacing;
        }

        double left = 0;
        double best = double.PositiveInfinity;
        int split = end;
        bool keepSections = Classes.Contains("settings-keep-sections");
        for (int i = start + 1; i < end; i++)
        {
            Control previous = Children[i - 1];
            Control next = Children[i];
            if (previous.IsVisible) left += previous.DesiredSize.Height + Spacing;
            if (left <= 0 || left >= total || !next.IsVisible || KeepsNext(previous) || StaysWithPrevious(next))
                continue;
            if (keepSections && !IsHeading(next)) continue;

            // Prefer a new subsection if it fits almost as evenly.
            double difference = Math.Abs(total - 2 * left) + (IsHeading(next) ? 0 : Gap);
            if (difference < best)
            {
                best = difference;
                split = i;
            }
        }
        return split;
    }

    private static bool IsHeading(Control field) => field.Classes.Contains("settings-subheading")
        || field.Classes.Contains("settings-group-header") || field.Classes.Contains("settings-subsection");

    private static bool KeepsNext(Control field) => IsHeading(field) || field.Classes.Contains("settings-keep-next");

    private static bool StaysWithPrevious(Control field) => field.Classes.Contains("settings-conditional")
        || field.Classes.Contains("settings-keep-previous");

    private static bool SpansColumns(Control field) => field.Classes.Contains("settings-wide")
        || field is SettingsFormRows or Expander { IsExpanded: true, Content: SettingsFormRows };

    private void AddStack(int start, int end, double x, double width, ref double y)
    {
        for (int i = start; i < end; i++)
            if (Children[i].IsVisible) AddField(Children[i], x, width, ref y);
    }

    private void AddField(Control field, double x, double width, ref double y)
    {
        field.Measure(new Size(width, double.PositiveInfinity));
        double height = field.DesiredSize.Height;
        _slots.Add((field, new Rect(x, y, width, height)));
        y += height + Spacing;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_slots.Count == 0) return base.ArrangeOverride(finalSize);
        if (_hasColumns != _arrangedWithColumns)
            PreserveVisibleFocus();
        _arrangedWithColumns = _hasColumns;
        foreach (var (field, slot) in _slots) field.Arrange(slot);
        return finalSize;
    }

    private void PreserveVisibleFocus()
    {
        TopLevel? owner = TopLevel.GetTopLevel(this);
        if (owner?.FocusManager?.GetFocusedElement() is not Control input || !this.IsVisualAncestorOf(input))
            return;
        if (this.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport
            || viewport.FindAncestorOfType<ScrollViewer>() is not { } scroll
            || input.TranslatePoint(default, viewport) is not { } before
            || before.Y >= viewport.Bounds.Height || before.Y + input.Bounds.Height <= 0)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (owner.FocusManager?.GetFocusedElement() == input && input.TranslatePoint(default, viewport) is { } after)
                scroll.Offset = new Vector(scroll.Offset.X, scroll.Offset.Y + after.Y - before.Y);
        }, DispatcherPriority.Loaded);
    }
}
