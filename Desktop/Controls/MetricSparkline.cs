using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop.Performance;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Performance history with a solid primary line and an optional dashed secondary line on a shared axis.
/// </summary>
public sealed class MetricSparkline : Control
{
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<MetricSparkline, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<IBrush?> SecondaryStrokeProperty = AvaloniaProperty.Register<MetricSparkline, IBrush?>(nameof(SecondaryStroke));
    public static readonly StyledProperty<IBrush?> GuideStrokeProperty = AvaloniaProperty.Register<MetricSparkline, IBrush?>(nameof(GuideStroke));
    public static readonly StyledProperty<double> LineThicknessProperty = AvaloniaProperty.Register<MetricSparkline, double>(nameof(LineThickness), 1.5);
    public static readonly StyledProperty<double> MinimumPeakProperty = AvaloniaProperty.Register<MetricSparkline, double>(nameof(MinimumPeak), 1.0);

    private float[] _primary = [];
    private float[] _secondary = [];
    private PerformanceSeries _timeline = PerformanceSeries.Empty;
    private double _multiplier = 1;
    private bool _binaryUnits;
    private bool _idle = true;
    private StreamGeometry? _line, _secondaryLine;
    private readonly List<Point> _primaryDots = [];
    private readonly List<Point> _secondaryDots = [];
    private Size _geometrySize;
    private bool _geometryDirty = true;
    private readonly IoGraphPenCache _penCache = new();

    static MetricSparkline() => AffectsRender<MetricSparkline>(
        StrokeProperty, SecondaryStrokeProperty, GuideStrokeProperty, LineThicknessProperty, MinimumPeakProperty);

    public MetricSparkline()
    {
        Peak = ScalePeak(0);
        ActualThemeVariantChanged += (_, _) =>
        {
            _penCache.Invalidate();
            InvalidateVisual();
        };
        ThemeRuntime.FollowApplied(this, () =>
        {
            _penCache.Invalidate();
            InvalidateVisual();
        });
    }

    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush? SecondaryStroke { get => GetValue(SecondaryStrokeProperty); set => SetValue(SecondaryStrokeProperty, value); }
    public IBrush? GuideStroke { get => GetValue(GuideStrokeProperty); set => SetValue(GuideStrokeProperty, value); }
    public double LineThickness { get => GetValue(LineThicknessProperty); set => SetValue(LineThicknessProperty, value); }
    public double MinimumPeak { get => GetValue(MinimumPeakProperty); set => SetValue(MinimumPeakProperty, value); }

    internal double Peak { get; private set; }
    internal double PrimaryPeak { get; private set; }
    internal double SecondaryPeak { get; private set; }
    internal double ValuePeak { get; private set; }
    internal int SampleCount => _primary.Length;
    internal int SecondarySampleCount => _secondary.Length;
    internal IReadOnlyList<PerformanceChartGap> Gaps => _timeline.Gaps;
    internal bool HasActivity => !_idle;
    internal bool IsIdle => _idle;
    /// <summary>Full-pixel guide lines: half-pixel pens washed out to half intensity, most visibly on the light theme.</summary>
    private const double GuideThickness = 1.0;

    internal IBrush? EffectiveSecondaryStroke => SecondaryStroke ?? Stroke;
    internal (Pen Baseline, Pen Primary, Pen Secondary, Pen? Guide) RenderPens =>
        _penCache.Get(Stroke, EffectiveSecondaryStroke, GuideStroke, LineThickness, IoGraph.SecondaryDashes, ActualThemeVariant, GuideThickness);

    internal void SetSeries(float[] primary, float[]? secondary, PerformanceSeries timeline, double multiplier = 1, bool binaryUnits = false)
    {
        if (ReferenceEquals(_timeline, timeline) && ReferenceEquals(_primary, primary)
            && (ReferenceEquals(_secondary, secondary) || secondary == null && _secondary.Length == 0)
            && _multiplier == multiplier && _binaryUnits == binaryUnits) return;
        bool reset = _multiplier != multiplier || primary.Length == 0;
        _primary = primary;
        _secondary = secondary ?? [];
        _timeline = timeline;
        _multiplier = multiplier;
        _binaryUnits = binaryUnits;
        PrimaryPeak = timeline.PeakOf(_primary) * multiplier;
        SecondaryPeak = timeline.PeakOf(_secondary) * multiplier;
        ValuePeak = Math.Max(PrimaryPeak, SecondaryPeak);
        Peak = ScalePeak(reset ? 0 : Peak);
        _idle = ValuePeak <= 0;
        _geometryDirty = true;
        InvalidateVisual();
    }

    private double ScalePeak(double previous) =>
        PerformanceChartScale.Peak(previous, ValuePeak, Math.Max(MinimumPeak, 0.001), _binaryUnits);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StrokeProperty || change.Property == SecondaryStrokeProperty
            || change.Property == GuideStrokeProperty || change.Property == LineThicknessProperty)
            _penCache.Invalidate();
        if (change.Property == MinimumPeakProperty)
        {
            Peak = ScalePeak(0);
            _geometryDirty = true;
        }
    }

    internal (Point[] Primary, Point[] Secondary) Layout(Size size)
    {
        if (size.Width <= 4 || size.Height <= 4) return ([], []);
        return (Points(_primary), Points(_secondary));

        Point[] Points(float[] values)
        {
            Point[] result = new Point[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                double x = 2 + _timeline.Positions[i] * (size.Width - 4);
                double y = size.Height - 2 - Math.Clamp(values[i] * _multiplier / Peak, 0, 1) * (size.Height - 4);
                result[i] = new Point(x, y);
            }
            return result;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 4 || Bounds.Height <= 4) return;
        double right = Bounds.Width - 2;
        double bottom = Bounds.Height - 2;

        var pens = RenderPens;
        DrawGaps(context, pens.Guide ?? pens.Baseline);
        if (pens.Guide is { } guidePen)
        {
            context.DrawLine(guidePen, new Point(2, 2), new Point(right, 2));
            context.DrawLine(guidePen, new Point(2, Bounds.Height / 2), new Point(right, Bounds.Height / 2));
            context.DrawLine(guidePen, new Point(2, bottom), new Point(right, bottom));
        }
        if (_geometryDirty || _geometrySize != Bounds.Size) BuildGeometry();
        if (_line is { } line) context.DrawGeometry(null, pens.Primary, line);
        if (_secondaryLine is { } secondary) context.DrawGeometry(null, pens.Secondary, secondary);
        foreach (Point dot in _primaryDots) context.DrawEllipse(Stroke, null, dot, 2, 2);
        foreach (Point dot in _secondaryDots) context.DrawEllipse(EffectiveSecondaryStroke, null, dot, 2, 2);
    }

    private void DrawGaps(DrawingContext context, Pen pen)
    {
        const double hatchSpacing = 8;
        double width = Bounds.Width - 4;
        double height = Bounds.Height - 4;
        foreach (PerformanceChartGap gap in _timeline.Gaps)
        {
            double left = 2 + gap.Start * width;
            double right = 2 + gap.End * width;
            Rect band = new(left, 2, right - left, height);
            // The whole band accepts the chart tooltip, including the space between hatch lines.
            context.DrawRectangle(Brushes.Transparent, null, band);
            using (context.PushClip(band))
            {
                for (double x = left - height; x < right; x += hatchSpacing)
                    context.DrawLine(pen, new Point(x, height + 2), new Point(x + height, 2));
            }
        }
    }

    private void BuildGeometry()
    {
        _geometryDirty = false;
        _geometrySize = Bounds.Size;
        _line = Line(_primary, PrimaryPeak, _primaryDots);
        _secondaryLine = Line(_secondary, SecondaryPeak, _secondaryDots);
    }

    private StreamGeometry? Line(float[] values, double valuePeak, List<Point> dots)
    {
        dots.Clear();
        if (values.Length == 0) return null;
        StreamGeometry line = new();
        using StreamGeometryContext path = line.Open();
        int start = 0;
        while (start < values.Length)
        {
            int end = start + 1;
            while (end < values.Length && !_timeline.SegmentStarts[end]) end++;
            Point first = PointAt(start);
            if (end - start == 1)
                dots.Add(first);
            else
            {
                path.BeginFigure(first, false);
                if (valuePeak <= 0) path.LineTo(PointAt(end - 1));
                else
                {
                    Point from = first;
                    for (int i = start + 1; i < end; i++)
                    {
                        Point to = PointAt(i);
                        double inset = (to.X - from.X) * 0.25;
                        if (inset < 1 || from.Y == to.Y)
                            path.LineTo(to);
                        else
                            path.CubicBezierTo(new Point(from.X + inset, from.Y), new Point(to.X - inset, to.Y), to, true);
                        from = to;
                    }
                }
                path.EndFigure(false);
            }
            start = end;
        }
        return line;

        Point PointAt(int index) => new(2 + _timeline.Positions[index] * (Bounds.Width - 4),
            Bounds.Height - 2 - Math.Clamp(values[index] * _multiplier / Peak, 0, 1) * (Bounds.Height - 4));
    }
}
