using System;

namespace MeowChan.Desktop.Performance;

/// <summary>Wall time labels samples; only monotonic elapsed time is used for rates and buckets.</summary>
internal readonly struct PerformanceProbeClock(TimeProvider time)
{
    private readonly long _origin = time.GetTimestamp();

    internal (DateTimeOffset Utc, TimeSpan Uptime) Read() => (time.GetUtcNow(), time.GetElapsedTime(_origin));
}
