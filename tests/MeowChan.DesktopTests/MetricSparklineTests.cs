using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Performance;

namespace MeowChan.DesktopTests;

[Collection("Theme logo")]
public sealed class MetricSparklineTests
{
    [Fact]
    public void ScalingDualSeriesLayoutAndIdleResetBehaveLikeIoGraph()
    {
        MetricSparkline sparkline = new()
        {
            MinimumPeak = 10,
            Stroke = new SolidColorBrush(Colors.SteelBlue),
            SecondaryStroke = new SolidColorBrush(Colors.MediumPurple),
            GuideStroke = new SolidColorBrush(Colors.Gray)
        };

        Assert.True(sparkline.IsIdle);
        Assert.False(sparkline.HasActivity);
        Assert.Equal(10, sparkline.Peak);

        PerformanceSeries timeline = new(
            capacity: 10, count: 3,
            cpuPct: [2f, 8f, 18f], rssMiB: [], managedHeapMiB: [1f, 22f, 12f],
            diskReadMiBPerMin: [], diskWriteMiBPerMin: [], recheckMiBPerMin: [],
            workerRssMiB: [], activeDownloads: [], processThreads: [])
        {
            Positions = [0, 0.5, 1],
            SegmentStarts = [true, false, false]
        };
        sparkline.SetSeries([2f, 8f, 18f], [1f, 22f, 12f], timeline);

        Assert.True(sparkline.HasActivity);
        Assert.Equal(18, sparkline.PrimaryPeak);
        Assert.Equal(22, sparkline.SecondaryPeak);
        Assert.Equal(22, sparkline.ValuePeak);
        Assert.Equal(40, sparkline.Peak);

        (Point[] primary, Point[] secondary) = sparkline.Layout(new Size(120, 56));
        Assert.Equal(3, primary.Length);
        Assert.Equal(3, secondary.Length);
        Assert.True(primary[0].X < primary[1].X && primary[1].X < primary[2].X);
        Assert.True(secondary[1].Y < secondary[0].Y);

        sparkline.SetSeries([], null, PerformanceSeries.Empty);
        Assert.True(sparkline.IsIdle);
        Assert.Equal(0, sparkline.SampleCount);
        Assert.Equal(10, sparkline.Peak);
        (Point[] emptyPrimary, Point[] emptySecondary) = sparkline.Layout(new Size(120, 56));
        Assert.Empty(emptyPrimary);
        Assert.Empty(emptySecondary);
    }

    [Fact]
    public void ThemeVariantChangeInvalidatesCachedPens() => OnOwnedDispatcher(() =>
    {
        MetricSparkline sparkline = new()
        {
            Stroke = new SolidColorBrush(Colors.Teal),
            SecondaryStroke = new SolidColorBrush(Colors.CornflowerBlue),
            GuideStroke = new SolidColorBrush(Colors.Gray)
        };
        ThemeVariantScope scope = new() { RequestedThemeVariant = ThemeVariant.Light, Child = sparkline };

        Assert.Equal(ThemeVariant.Light, sparkline.ActualThemeVariant);
        var light = sparkline.RenderPens;
        Assert.Same(light.Primary, sparkline.RenderPens.Primary);
        Assert.Equal(new[] { 3d, 2d }, light.Secondary.DashStyle!.Dashes);

        scope.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.Equal(ThemeVariant.Dark, sparkline.ActualThemeVariant);
        var dark = sparkline.RenderPens;
        Assert.NotSame(light.Primary, dark.Primary);
        Assert.NotSame(light.Secondary, dark.Secondary);
        Assert.Same(dark.Primary, sparkline.RenderPens.Primary);
    });

    private static void OnOwnedDispatcher(Action test)
    {
        FieldInfo primary = typeof(Dispatcher).GetField("s_uiThread", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Avalonia primary dispatcher slot is missing.");
        object? previous = primary.GetValue(null);
        Dispatcher owner = Dispatcher.CurrentDispatcher;
        try
        {
            primary.SetValue(null, owner);
            owner.Invoke(test, DispatcherPriority.Send);
        }
        finally { primary.SetValue(null, previous); }
    }
}
