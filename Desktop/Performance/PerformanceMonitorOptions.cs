using System;

namespace MeowChan.Desktop.Performance;

/// <summary>
/// Performance-tab settings as one immutable value. Out-of-range inputs are clamped so a hand-built value
/// can never create a zero-length timer or an unbounded in-memory buffer.
/// </summary>
internal sealed record PerformanceMonitorOptions
{
    internal static PerformanceMonitorOptions Default { get; } = new();

    internal int SampleIntervalMs { get; init; } = Config.PerfSampleIntervalMsDefault;
    internal int BackgroundIntervalSeconds { get; init; } = Config.PerfBackgroundIntervalSecondsDefault;
    internal bool RecordInBackground { get; init; } = true;
    internal int BackgroundIntervalMs => BackgroundIntervalSeconds * 1000;
    internal int HistorySamples { get; init; } = Config.PerfHistorySamplesDefault;
    internal int HistoryMiB { get; init; } = Config.PerfHistoryMiBDefault;
    internal int GraphMinutes { get; init; } = Config.PerfGraphMinutesDefault;
    internal bool CpuSingleCore { get; init; }
    // Estimated managed storage for a sample including its phase text and chart projection.
    // Half the budget serves the live history; each export queue has its own quarter.
    private const int EstimatedLiveSampleBytes = 2048;
    private const int EstimatedExportRowBytes = 2048;
    internal int HistoryCapacity => Math.Min(HistoryMiB * 1048576 / (2 * EstimatedLiveSampleBytes),
        Math.Max(HistorySamples, (int)Math.Ceiling(GraphMinutes * 60_000.0 /
            (RecordInBackground ? Math.Min(SampleIntervalMs, BackgroundIntervalMs) : SampleIntervalMs)) + 1));
    internal int ExportMinutes { get; init; } = Config.PerfExportMinutesDefault;
    internal int ExportCapacity => Math.Min(ExportMinutes, HistoryMiB * 1048576 / (4 * EstimatedExportRowBytes));
    internal int UnattributedReadThresholdMiB { get; init; } = Config.PerfUnattributedReadThresholdMiBDefault;
    internal int UnattributedReadMinutes { get; init; } = Config.PerfUnattributedReadMinutesDefault;

    internal static PerformanceMonitorOptions FromConfig(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new PerformanceMonitorOptions
        {
            SampleIntervalMs = config.PerfSampleIntervalMs,
            BackgroundIntervalSeconds = config.PerfBackgroundIntervalSeconds,
            RecordInBackground = config.PerfRecordInBackground,
            HistorySamples = config.PerfHistorySamples,
            HistoryMiB = config.PerfHistoryMiB,
            GraphMinutes = config.PerfGraphMinutes,
            CpuSingleCore = config.PerfCpuSingleCore,
            ExportMinutes = config.PerfExportMinutes,
            UnattributedReadThresholdMiB = config.PerfUnattributedReadThresholdMiB,
            UnattributedReadMinutes = config.PerfUnattributedReadMinutes
        }.Normalized();
    }

    internal PerformanceMonitorOptions Normalized() => this with
    {
        SampleIntervalMs = Math.Clamp(SampleIntervalMs, Config.PerfSampleIntervalMsMinimum, Config.PerfSampleIntervalMsMaximum),
        BackgroundIntervalSeconds = Math.Clamp(BackgroundIntervalSeconds,
            Config.PerfBackgroundIntervalSecondsMinimum, Config.PerfBackgroundIntervalSecondsMaximum),
        HistorySamples = Math.Clamp(HistorySamples, Config.PerfHistorySamplesMinimum, Config.PerfHistorySamplesMaximum),
        HistoryMiB = Math.Clamp(HistoryMiB, Config.PerfHistoryMiBMinimum, Config.PerfHistoryMiBMaximum),
        GraphMinutes = Math.Clamp(GraphMinutes, Config.PerfGraphMinutesMinimum, Config.PerfGraphMinutesMaximum),
        ExportMinutes = Math.Clamp(ExportMinutes, Config.PerfExportMinutesMinimum, Config.PerfExportMinutesMaximum),
        UnattributedReadThresholdMiB = Math.Clamp(UnattributedReadThresholdMiB, Config.PerfUnattributedReadThresholdMiBMinimum, Config.PerfUnattributedReadThresholdMiBMaximum),
        UnattributedReadMinutes = Math.Clamp(UnattributedReadMinutes, Config.PerfUnattributedReadMinutesMinimum, Config.PerfUnattributedReadMinutesMaximum)
    };
}
