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
    internal int HistorySamples { get; init; } = Config.PerfHistorySamplesDefault;
    internal int ExportMinutes { get; init; } = Config.PerfExportMinutesDefault;
    internal int UnattributedReadThresholdMiB { get; init; } = Config.PerfUnattributedReadThresholdMiBDefault;

    internal static PerformanceMonitorOptions FromConfig(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new PerformanceMonitorOptions
        {
            SampleIntervalMs = config.PerfSampleIntervalMs,
            HistorySamples = config.PerfHistorySamples,
            ExportMinutes = config.PerfExportMinutes,
            UnattributedReadThresholdMiB = config.PerfUnattributedReadThresholdMiB
        }.Normalized();
    }

    internal PerformanceMonitorOptions Normalized() => this with
    {
        SampleIntervalMs = Math.Clamp(SampleIntervalMs, Config.PerfSampleIntervalMsMinimum, Config.PerfSampleIntervalMsMaximum),
        HistorySamples = Math.Clamp(HistorySamples, Config.PerfHistorySamplesMinimum, Config.PerfHistorySamplesMaximum),
        ExportMinutes = Math.Clamp(ExportMinutes, Config.PerfExportMinutesMinimum, Config.PerfExportMinutesMaximum),
        UnattributedReadThresholdMiB = Math.Clamp(UnattributedReadThresholdMiB, Config.PerfUnattributedReadThresholdMiBMinimum, Config.PerfUnattributedReadThresholdMiBMaximum)
    };
}
