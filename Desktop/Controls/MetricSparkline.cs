using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Generic mini-graph in the same visual family as <see cref="IoGraph"/> (header and Statistics sparklines):
/// filled primary curve with solid stroke, optional dashed secondary curve sharing the same Y-axis scale,
/// subtle 50 % / 100 % guide rules, decayed stepped peak scaling and theme-aware pen caching.
/// </summary>
public sealed class MetricSparkline : Control
{
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<MetricSparkline, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<MetricSparkline, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> SecondaryStrokeProperty = AvaloniaProperty.Register<MetricSparkline, IBrush?>(nameof(SecondaryStroke));
    public static readonly StyledProperty<IBrush?> GuideStrokeProperty = AvaloniaProperty.Register<MetricSparkline, IBrush?>(nameof(GuideStroke));
    public static readonly StyledProperty<double> LineThicknessProperty = AvaloniaProperty.Register<MetricSparkline, double>(nameof(LineThickness), 1.5);
    public static readonly StyledProperty<double> MinimumPeakProperty = AvaloniaProperty.Register<MetricSparkline, double>(nameof(MinimumPeak), 1.0);

    private float[] _primary = [];
    private float[] _secondary = [];
    private int _capacity = 1;
    private double _tracked;
    private bool _idle = true;
    private StreamGeometry? _area, _line, _secondaryLine;
    private Size _geometrySize;
    private bool _geometryDirty = true;
    private readonly IoGraphPenCache _penCache = new();

    static MetricSparkline() => AffectsRender<MetricSparkline>(
        StrokeProperty, FillProperty, SecondaryStrokeProperty, GuideStrokeProperty, LineThicknessProperty, MinimumPeakProperty);

    public MetricSparkline()
    {
        Peak = Math.Max(MinimumPeak, 1.0);
        ActualThemeVariantChanged += (_, _) =>
        {
            _penCache.Invalidate();
            InvalidateVisual();
        };
    }

    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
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
    internal bool HasActivity => !_idle;
    internal bool IsIdle => _idle;
    /// <summary>Full-pixel guide lines: half-pixel pens washed out to half intensity, most visibly on the light theme.</summary>
    private const double GuideThickness = 1.0;

    internal IBrush? EffectiveSecondaryStroke => SecondaryStroke ?? Stroke;
    internal (Pen Baseline, Pen Primary, Pen Secondary, Pen? Guide) RenderPens =>
        _penCache.Get(Stroke, EffectiveSecondaryStroke, GuideStroke, LineThickness, IoGraph.SecondaryDashes, ActualThemeVariant, GuideThickness);

    internal void SetSeries(float[] primary, float[]? secondary, int capacity)
    {
        ArgumentNullException.ThrowIfNull(primary);
        int previousCount = _primary.Length;
        _primary = primary;
        _secondary = secondary ?? [];
        _capacity = Math.Max(capacity, Math.Max(_primary.Length, 1));
        bool reset = _primary.Length < previousCount;
        _tracked = IoGraphGeometry.Track(reset ? 0 : _tracked, _primary, _secondary);
        Peak = IoGraphGeometry.Scale(_tracked, Math.Max(MinimumPeak, 1.0));
        PrimaryPeak = IoGraphGeometry.Largest(_primary);
        SecondaryPeak = IoGraphGeometry.Largest(_secondary);
        ValuePeak = Math.Max(PrimaryPeak, SecondaryPeak);
        _idle = ValuePeak <= 0;
        _geometryDirty = true;
        InvalidateVisual();
    }

    internal void Clear()
    {
        _primary = [];
        _secondary = [];
        _capacity = 1;
        _tracked = 0;
        Peak = Math.Max(MinimumPeak, 1.0);
        PrimaryPeak = 0;
        SecondaryPeak = 0;
        ValuePeak = 0;
        _idle = true;
        _area = _line = _secondaryLine = null;
        _geometryDirty = true;
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StrokeProperty || change.Property == SecondaryStrokeProperty
            || change.Property == GuideStrokeProperty || change.Property == LineThicknessProperty)
            _penCache.Invalidate();
        if (change.Property == MinimumPeakProperty)
        {
            Peak = IoGraphGeometry.Scale(_tracked, Math.Max(MinimumPeak, 1.0));
            _geometryDirty = true;
        }
    }

    internal (Point[] Primary, Point[] Secondary) Layout(Size size)
    {
        if (size.Width <= 2 || size.Height <= 2 || _idle) return ([], []);
        double bottom = size.Height - 1, width = size.Width - 2, height = size.Height - 3;
        Point[] primary = PrimaryPeak > 0 ? IoGraphGeometry.Points(_primary, _capacity, width, height, Peak, 1, bottom) : [];
        Point[] secondary = SecondaryPeak > 0 ? IoGraphGeometry.Points(_secondary, _capacity, width, height, Peak, 1, bottom) : [];
        return (primary.Length >= 2 ? primary : [], secondary.Length >= 2 ? secondary : []);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 2 || Bounds.Height <= 2) return;
        double bottom = Bounds.Height - 1, width = Bounds.Width - 2, height = Bounds.Height - 3;

        var pens = RenderPens;
        if (pens.Guide is { } guidePen)
        {
            context.DrawLine(guidePen, new Point(1, bottom - 0.5 * height), new Point(width + 1, bottom - 0.5 * height));
            context.DrawLine(guidePen, new Point(1, bottom - height), new Point(width + 1, bottom - height));
        }
        bool light = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light;
        using (context.PushOpacity(light ? (_idle ? 0.9 : 0.7) : (_idle ? 0.55 : 0.35)))
            context.DrawLine(pens.Baseline, new Point(1, bottom), new Point(width + 1, bottom));
        if (_idle || (_primary.Length < 2 && _secondary.Length < 2)) return;
        if (_geometryDirty || _geometrySize != Bounds.Size) BuildGeometry(bottom);
        if (_area is { } area) context.DrawGeometry(Fill, null, area);
        if (_line is { } line) context.DrawGeometry(null, pens.Primary, line);
        if (_secondaryLine is { } secondaryLine) context.DrawGeometry(null, pens.Secondary, secondaryLine);
    }

    private void BuildGeometry(double bottom)
    {
        _geometryDirty = false;
        _geometrySize = Bounds.Size;
        (Point[] primary, Point[] secondary) = Layout(Bounds.Size);
        _area = primary.Length >= 2 ? Area(primary, bottom) : null;
        _line = primary.Length >= 2 ? Line(primary) : null;
        _secondaryLine = secondary.Length >= 2 ? Line(secondary) : null;
    }

    private static StreamGeometry Area(Point[] points, double bottom)
    {
        StreamGeometry area = new();
        using (StreamGeometryContext path = area.Open())
        {
            path.BeginFigure(new Point(points[0].X, bottom), true);
            foreach (Point point in points) path.LineTo(point);
            path.LineTo(new Point(points[^1].X, bottom));
            path.EndFigure(true);
        }
        return area;
    }

    private static StreamGeometry Line(Point[] points)
    {
        StreamGeometry line = new();
        using (StreamGeometryContext path = line.Open())
        {
            path.BeginFigure(points[0], false);
            for (int i = 1; i < points.Length; i++) path.LineTo(points[i]);
            path.EndFigure(false);
        }
        return line;
    }
}
