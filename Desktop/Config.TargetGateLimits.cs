using System;

namespace MeowChan;

public partial class Config
{
    internal const int TargetGateRecheckSecondsDefault = Downloader.DownloadTargetGate.RecheckIntervalSecondsDefault;
    internal const int TargetGateRecheckSecondsMinimum = Downloader.DownloadTargetGate.RecheckIntervalSecondsMinimum;
    internal const int TargetGateRecheckSecondsMaximum = Downloader.DownloadTargetGate.RecheckIntervalSecondsMaximum;
    internal const int TargetGateMaximumTargetsDefault = Downloader.DownloadTargetGate.MaximumTargetsDefault;
    internal const int TargetGateMaximumTargetsMinimum = Downloader.DownloadTargetGate.MaximumTargetsMinimum;
    internal const int TargetGateMaximumTargetsMaximum = Downloader.DownloadTargetGate.MaximumTargetsMaximum;

    /// <summary>Seconds between availability rechecks of a blocked download target folder.</summary>
    public int TargetGateRecheckSeconds { get; set; } = TargetGateRecheckSecondsDefault;
    /// <summary>How many download target folders are tracked at once.</summary>
    public int TargetGateMaximumTargets { get; set; } = TargetGateMaximumTargetsDefault;

    internal readonly record struct TargetGateLimitOptions(int RecheckSeconds, int MaximumTargets)
    {
        internal TargetGateLimitOptions Clamped() => new(
            Math.Clamp(RecheckSeconds, TargetGateRecheckSecondsMinimum, TargetGateRecheckSecondsMaximum),
            Math.Clamp(MaximumTargets, TargetGateMaximumTargetsMinimum, TargetGateMaximumTargetsMaximum));
    }

    internal TargetGateLimitOptions GetTargetGateLimitOptions() => new(TargetGateRecheckSeconds, TargetGateMaximumTargets);

    internal void SetTargetGateLimitOptions(TargetGateLimitOptions options)
    {
        TargetGateRecheckSeconds = options.RecheckSeconds;
        TargetGateMaximumTargets = options.MaximumTargets;
    }
}
