using System;
using MeowChan.PluginHost.Contracts;

namespace MeowChan;

public partial class Config
{
    /// <summary>Consecutive failed automatic worker starts before the plugin needs manual intervention. Applies after restart.</summary>
    public int PluginConsecutiveFailedStartLimit { get; set; } = PluginWorkerOptions.ConsecutiveFailedStartsDefault;
    /// <summary>Seconds a worker's output pipe may stay open after its process exited. Applies after restart.</summary>
    public int PluginExitDrainGraceSeconds { get; set; } = PluginWorkerOptions.ExitDrainGraceSecondsDefault;

    internal readonly record struct PluginLimitOptions(int ConsecutiveFailedStartLimit, int ExitDrainGraceSeconds)
    {
        internal PluginLimitOptions Clamped() => new(
            Math.Clamp(ConsecutiveFailedStartLimit, PluginWorkerOptions.ConsecutiveFailedStartsMinimum, PluginWorkerOptions.ConsecutiveFailedStartsMaximum),
            Math.Clamp(ExitDrainGraceSeconds, PluginWorkerOptions.ExitDrainGraceSecondsMinimum, PluginWorkerOptions.ExitDrainGraceSecondsMaximum));
    }

    internal PluginLimitOptions GetPluginLimitOptions() => new(PluginConsecutiveFailedStartLimit, PluginExitDrainGraceSeconds);

    internal void SetPluginLimitOptions(PluginLimitOptions options)
    {
        PluginConsecutiveFailedStartLimit = options.ConsecutiveFailedStartLimit;
        PluginExitDrainGraceSeconds = options.ExitDrainGraceSeconds;
    }
}
