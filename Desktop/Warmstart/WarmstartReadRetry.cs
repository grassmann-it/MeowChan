using System;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop.Warmstart;

/// <summary>
/// Retries a warmstart read while the profile monitor is only briefly held by another store
/// operation. Runs on the startup worker and never blocks the UI or the session start.
/// </summary>
internal static class WarmstartReadRetry
{
    internal const int InitialDelayMilliseconds = 5;
    internal const int MaximumDelayMilliseconds = 100;

    internal static async Task<WarmstartRead> ReadAsync(Func<WarmstartRead> attempt, Func<bool> stop,
        CancellationToken token, int initialDelayMs = InitialDelayMilliseconds, int maximumDelayMs = MaximumDelayMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentNullException.ThrowIfNull(stop);
        int delay = Math.Max(1, initialDelayMs);
        int ceiling = Math.Max(delay, maximumDelayMs);
        while (true)
        {
            WarmstartRead result = attempt();
            if (result.IsHit || result.Reason != WarmstartMissReason.LeaseBusy || stop() || token.IsCancellationRequested)
                return result;
            await Task.Delay(delay, token).ConfigureAwait(false);
            delay = Math.Min(delay * 2, ceiling);
        }
    }
}
