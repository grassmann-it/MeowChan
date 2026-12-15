using MeowChan.Desktop.Performance;

namespace MeowChan.DesktopTests;

public sealed class PerformanceChartTests
{
    [Theory]
    [InlineData(4000, 20, 200, 2)]
    [InlineData(400, 2, 20, 0.2)]
    [InlineData(0, 0, 0, 0)]
    public void CpuTimeCanBeExpressedInBothPercentageBasesAndCoreEquivalents(
        long cpuMilliseconds, double allCores, double oneCore, double equivalents)
    {
        double sample = PerformanceCpu.OneCorePercent(cpuMilliseconds, wallMilliseconds: 2000);
        Assert.Equal(allCores, PerformanceCpu.Percent(sample, logicalCores: 10, singleCore: false));
        Assert.Equal(oneCore, PerformanceCpu.Percent(sample, logicalCores: 10, singleCore: true));
        Assert.Equal(equivalents, PerformanceCpu.CoreEquivalents(sample));
        Assert.Equal(0, PerformanceCpu.OneCorePercent(cpuMilliseconds, wallMilliseconds: 0));
    }

    [Fact]
    public void HistoryStartsAtFirstReadingUsesActualIntervalsAndPreservesRecordingGaps()
    {
        PerformanceRing ring = new(8);
        Assert.Empty(ring.ToSeries(60).Positions);
        AddReading(100);
        Assert.Equal([0.5], ring.ToSeries(60).Positions);
        AddReading(109);
        AddReading(140);

        PerformanceSeries startup = ring.ToSeries(60);
        Assert.Equal(40, startup.SpanSeconds);
        Assert.Equal([0, 0.225, 1], startup.Positions);
        Assert.Equal([true, false, false], startup.SegmentStarts);
        Assert.Empty(startup.Gaps);

        AddReading(193, generation: 1);
        PerformanceSeries trailing = ring.ToSeries(60);
        Assert.Equal(60, trailing.SpanSeconds);
        Assert.Equal([0, 7 / 60.0, 1], trailing.Positions);
        Assert.Equal([true, false, true], trailing.SegmentStarts);
        Assert.Equal(new PerformanceChartGap(7 / 60.0, 1, PerformanceGapReason.Inactive), Assert.Single(trailing.Gaps));

        AddReading(300, generation: 2);
        AddReading(305, generation: 2);
        PerformanceSeries resumed = ring.ToSeries(60);
        Assert.Equal(60, resumed.SpanSeconds);
        Assert.Equal([55 / 60.0, 1], resumed.Positions);
        Assert.Equal([true, false], resumed.SegmentStarts);
        Assert.Equal(new PerformanceChartGap(0, 55 / 60.0, PerformanceGapReason.Inactive), Assert.Single(resumed.Gaps));

        void AddReading(double uptime, int generation = 0) =>
            ring.Add(new PerformanceLiveSample { UptimeExactSeconds = uptime, RecordingGeneration = generation });
    }

    [Fact]
    public void OneMinuteWindowIncludesTheVisiblePortionOfALateSampleInterval()
    {
        PerformanceRing ring = new(8);
        ring.Add(new PerformanceLiveSample { UptimeExactSeconds = 100, CpuPct = 0 });
        ring.Add(new PerformanceLiveSample { UptimeExactSeconds = 164, CpuPct = 16 });

        PerformanceSeries series = ring.ToSeries(60);
        Assert.Equal(60, series.SpanSeconds);
        Assert.Equal([0, 1], series.Positions);
        Assert.Equal([1f, 16f], series.CpuPct);
    }

    [Theory]
    [InlineData(181, 2, 360)]
    [InlineData(7201, 0.5, 3600)]
    public void PixelProjectionPreservesExtremaGapsAndSinglePoints(int count, double interval, double window)
    {
        PerformanceRing ring = new(count);
        for (int i = 0; i < count; i++)
            ring.Add(new PerformanceLiveSample
            {
                UptimeExactSeconds = i * interval + (i >= count / 2 ? 10 : 0),
                RecordingGeneration = i < count / 2 ? 0 : i < count - 1 ? 1 : 2,
                CpuPct = i == count / 4 ? 500 : i == count / 4 + 1 ? 0 : 10,
                ActiveDownloads = i == count * 3 / 4 ? 20 : 2
            });

        PerformanceSeries full = ring.ToSeries(window);
        PerformanceSeries chart = ring.ToSeries(window, pixelColumns: 32);
        Assert.True(chart.Count < full.Count);
        Assert.Equal(500, chart.PeakOf(chart.CpuPct));
        Assert.Contains(0f, chart.CpuPct);
        Assert.Equal(20, chart.PeakOf(chart.ActiveDownloads));
        Assert.Equal(full.SpanSeconds, chart.SpanSeconds);
        Assert.Equal(full.Positions.Where((_, index) => full.SegmentStarts[index]),
            chart.Positions.Where((_, index) => chart.SegmentStarts[index]));
        Assert.Equal(full.Gaps, chart.Gaps);
        Assert.True(chart.SegmentStarts[^1]);
        Assert.Equal(1d, chart.Positions[^1]);
    }

    [Theory]
    [InlineData(0, 1, 0.2, false, 1)]
    [InlineData(0, 21, 0.2, false, 40)]
    [InlineData(40, 19, 0.2, false, 40)]
    [InlineData(40, 18, 0.2, false, 20)]
    [InlineData(0, 800, 16, true, 1024)]
    [InlineData(1024, 500, 16, true, 1024)]
    [InlineData(1024, 450, 16, true, 512)]
    public void ChartScaleGrowsImmediatelyAndShrinksWithHysteresis(
        double previous, double observed, double minimum, bool binaryUnits, double expected) =>
        Assert.Equal(expected, PerformanceChartScale.Peak(previous, observed, minimum, binaryUnits));
}
