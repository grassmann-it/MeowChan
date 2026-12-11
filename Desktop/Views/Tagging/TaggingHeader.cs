using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop;

internal sealed class TaggingHeader : Panel, ILabelFitHost
{
    internal const double GroupSpacing = WorkspaceMetrics.Space16;
    internal const double LineSpacing = WorkspaceMetrics.Space8;
    private readonly Func<TaggingHeaderMetrics> _readMetrics;
    private readonly Action<TaggingHeaderPlan> _project;
    private readonly Action? _invalidateMetrics;
    private TaggingHeaderPlan? _pending;
    private TaggingHeaderProjection? _applied;
    private bool _projectionPosted;
    private TopLevel? _scaleOwner;
    private (Control Child, Rect Bounds)[] _bounds = [];

    internal TaggingHeader(Control[] groups, Func<TaggingHeaderMetrics> readMetrics, Action<TaggingHeaderPlan> project,
        Action? invalidateMetrics = null)
    {
        _readMetrics = readMetrics;
        _project = project;
        _invalidateMetrics = invalidateMetrics;
        Children.AddRange(groups);
        ActualThemeVariantChanged += (_, _) => InvalidateMetrics();
        ThemeRuntime.FollowApplied(this, InvalidateMetrics);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scaleOwner = TopLevel.GetTopLevel(this);
        if (_scaleOwner != null) _scaleOwner.ScalingChanged += OnScalingChanged;
        InvalidateMetrics();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scaleOwner != null) _scaleOwner.ScalingChanged -= OnScalingChanged;
        _scaleOwner = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScalingChanged(object? sender, EventArgs e) => InvalidateMetrics();

    internal TaggingHeaderPlan? Plan { get; private set; }
    internal Func<bool>? HoldProjection { get; init; }
    internal int ProjectionCount { get; private set; }
    internal bool HasPendingProjection => _projectionPosted;

    internal void InvalidateMetrics()
    {
        _invalidateMetrics?.Invoke();
        InvalidateMeasure();
    }

    internal void InvalidateProjection()
    {
        _applied = null;
        InvalidateMetrics();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        TaggingHeaderPlan plan = Plan is { } current && HoldProjection?.Invoke() == true
            ? current : TaggingHeaderPlan.Resolve(_readMetrics(), availableSize.Width, _pending ?? Plan);
        TaggingHeaderProjection projection = plan.Projection;
        if (_applied != projection)
        {
            _pending = plan;
            if (!_projectionPosted)
            {
                _projectionPosted = true;
                Dispatcher.UIThread.Post(Project, DispatcherPriority.Loaded);
            }
        }
        else
        {
            _pending = null;
            Plan = plan;
        }

        foreach (var slot in plan.Placements)
            Children[(int)slot.Group].Measure(new Size(slot.Width, double.PositiveInfinity));

        var bounds = new List<(Control, Rect)>(plan.Placements.Length);
        double y = 0;
        foreach (var row in plan.Placements.GroupBy(slot => slot.Row))
        {
            if (y > 0) y += LineSpacing;
            double height = Math.Max(WorkspaceMetrics.InputHeight, row.Max(slot => Children[(int)slot.Group].DesiredSize.Height));
            foreach (var slot in row)
            {
                Control child = Children[(int)slot.Group];
                double childHeight = child.DesiredSize.Height;
                bounds.Add((child, new Rect(slot.Left, y + (height - childHeight) / 2, slot.Width, childHeight)));
            }
            y += height;
        }
        _bounds = bounds.ToArray();
        return new Size(_bounds.Length == 0 ? 0 : _bounds.Max(item => item.Bounds.Right), y);
    }

    private void Project()
    {
        _projectionPosted = false;
        if (_pending is not { } plan) return;
        _pending = null;
        if (Plan != null && HoldProjection?.Invoke() == true) return;
        TaggingHeaderProjection projection = plan.Projection;
        if (_applied == projection)
        {
            Plan = plan;
            return;
        }
        _applied = projection;
        Plan = plan;
        ProjectionCount++;
        _project(plan);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (child, bounds) in _bounds) child.Arrange(bounds);
        return finalSize;
    }
}

/// <summary>Two fields that share a slot. At the narrowest widths they retain their individual minimums on separate lines.</summary>
internal sealed class TaggingHeaderPair(Control first, Control second, double gap, double firstMin, double secondMin,
    bool firstAuto = false, bool secondAutoMin = false, double secondMaxSpan = double.PositiveInfinity,
    Func<double>? firstPreferred = null) : Panel
{
    private Rect _first, _second;

    internal double Gap => gap;

    internal void Initialize() => Children.AddRange([first, second]);

    protected override Size MeasureOverride(Size availableSize)
    {
        first.Measure(Size.Infinity);
        if (!second.IsVisible)
        {
            first.Measure(availableSize);
            _first = new Rect(first.DesiredSize);
            _second = default;
            return first.DesiredSize;
        }
        double width = availableSize.Width;
        double preferred = firstAuto ? first.DesiredSize.Width : firstMin;
        double minSecond = secondMin;
        if (secondAutoMin)
        {
            second.Measure(Size.Infinity);
            minSecond = Math.Max(minSecond, second.DesiredSize.Width);
        }
        double maxSecond = secondAutoMin ? Math.Min(second.MaxWidth, minSecond + secondMaxSpan) : second.MaxWidth;
        bool stack = preferred + gap + minSecond > width + 1e-6;
        double firstWidth, secondWidth;
        if (stack)
        {
            double firstConstraint = firstAuto ? width : Math.Min(width, first.MaxWidth);
            first.Measure(new Size(firstConstraint, availableSize.Height));
            firstWidth = firstAuto ? Math.Min(width, first.DesiredSize.Width) : firstConstraint;
            secondWidth = Math.Min(width, maxSecond);
        }
        else if (firstAuto)
        {
            firstWidth = preferred;
            secondWidth = Math.Min(width - firstWidth - gap, maxSecond);
        }
        else
        {
            double target = Math.Min(width, first.MaxWidth + gap + maxSecond);
            double low = Math.Max(firstMin, target - gap - maxSecond);
            double high = Math.Min(first.MaxWidth, target - gap - minSecond);
            if (firstPreferred != null) low = Math.Max(low, Math.Min(high, firstPreferred()));
            firstWidth = Math.Clamp((target - gap) / 2, low, Math.Max(low, high));
            secondWidth = Math.Min(maxSecond, target - firstWidth - gap);
            first.Measure(new Size(firstWidth, availableSize.Height));
        }
        second.Measure(new Size(secondWidth, availableSize.Height));
        double height = stack ? first.DesiredSize.Height + gap + second.DesiredSize.Height
            : Math.Max(first.DesiredSize.Height, second.DesiredSize.Height);
        _first = new Rect(0, stack ? 0 : (height - first.DesiredSize.Height) / 2, firstWidth, first.DesiredSize.Height);
        _second = new Rect(stack ? 0 : firstWidth + gap, stack ? first.DesiredSize.Height + gap : (height - second.DesiredSize.Height) / 2,
            secondWidth, second.DesiredSize.Height);
        double desiredWidth = stack ? Math.Max(firstWidth, secondWidth) : firstWidth + gap + secondWidth;
        return new Size(double.IsFinite(width) ? Math.Min(width, desiredWidth) : desiredWidth, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        first.Arrange(_first);
        if (second.IsVisible) second.Arrange(_second);
        return finalSize;
    }
}

internal sealed class TaggingHeaderCounter : TextBlock
{
    private string? _sample;
    private (string Text, Typeface Font, double Size, FlowDirection Direction, double Spacing, FontFeatureCollection? Features)? _measurement;
    private double _sampleWidth;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    internal void Reserve(string sample)
    {
        if (_sample == sample) return;
        _sample = sample;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Size actual = base.MeasureOverride(availableSize);
        if (string.IsNullOrEmpty(_sample)) return actual;
        Typeface typeface = new(FontFamily, FontStyle, FontWeight, FontStretch);
        var key = (_sample, typeface, FontSize, FlowDirection, LetterSpacing, FontFeatures);
        if (_measurement != key)
        {
            _measurement = key;
            using TextLayout reserved = new(_sample, typeface, FontSize, flowDirection: FlowDirection,
                letterSpacing: LetterSpacing, fontFeatures: FontFeatures);
            _sampleWidth = reserved.WidthIncludingTrailingWhitespace;
        }
        double scale = LayoutHelper.GetLayoutScale(this);
        return actual.WithWidth(Math.Max(actual.Width, Math.Ceiling(_sampleWidth * scale) / scale));
    }
}

/// <summary>All faces keep their natural size available to the planner. Only the chosen face has an arranged slot.</summary>
internal sealed class TaggingStampFace : Panel
{
    private TaggingStampTier _tier = TaggingStampTier.Label;

    internal TaggingStampTier Tier
    {
        get => _tier;
        set
        {
            if (_tier == value) return;
            _tier = value;
            for (int i = 0; i < Children.Count; i++) Children[i].IsVisible = i == (int)value;
            InvalidateMeasure();
        }
    }

    internal void Initialize(params Control[] faces)
    {
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        IsHitTestVisible = false;
        for (int i = 0; i < faces.Length; i++) Children.Add(new Border { Child = faces[i], IsVisible = i == (int)Tier });
    }

    internal double WidthOf(TaggingStampTier tier)
    {
        Control face = ((Border)Children[(int)tier]).Child!;
        face.Measure(Size.Infinity);
        return face.DesiredSize.Width;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Control face = Children[(int)Tier];
        face.Measure(availableSize);
        return face.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Children[(int)Tier].Arrange(new Rect(finalSize));
        return finalSize;
    }
}
