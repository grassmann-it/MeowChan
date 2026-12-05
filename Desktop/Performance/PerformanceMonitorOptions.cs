using System;

namespace MeowChan.Desktop.Performance;

/// <summary>
/// The three Performance-tab bounds as one immutable value. Out-of-range inputs are clamped so a hand-built value
/// can never create a zero-length timer or an unbounded in-memory buffer.
/// </summary>
internal sealed record PerformanceMonitorOptions
{
    internal static PerformanceMonitorOptions Default { get; } = new();

    internal int SampleIntervalMs { get; init; } = Config.PerfSampleIntervalMsDefault;
    internal int HistorySamples { get; init; } = Config.PerfHistorySamplesDefault;
    internal int ExportMinutes { get; init; } = Config.PerfExportMinutesDefault;

    internal static PerformanceMonitorOptions FromConfig(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new PerformanceMonitorOptions
        {
            SampleIntervalMs = config.PerfSampleIntervalMs,
            HistorySamples = config.PerfHistorySamples,
            ExportMinutes = config.PerfExportMinutes
        }.Normalized();
    }

    internal PerformanceMonitorOptions Normalized() => this with
    {
        SampleIntervalMs = Math.Clamp(SampleIntervalMs, Config.PerfSampleIntervalMsMinimum, Config.PerfSampleIntervalMsMaximum),
        HistorySamples = Math.Clamp(HistorySamples, Config.PerfHistorySamplesMinimum, Config.PerfHistorySamplesMaximum),
        ExportMinutes = Math.Clamp(ExportMinutes, Config.PerfExportMinutesMinimum, Config.PerfExportMinutesMaximum)
    };
}
