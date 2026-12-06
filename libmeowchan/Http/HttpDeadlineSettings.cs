using System;
using System.Threading;

namespace MeowChan.Http;

// One active desktop profile per process. Publish all three values together;
// library callers can still supply their own policy or reader/worker deadlines.
internal sealed record HttpDeadlineSettings(TimeSpan Header, TimeSpan Overall, TimeSpan BodyIdle)
{
    internal const int HeaderDefaultSeconds = 10;
    internal const int OverallDefaultSeconds = 60;
    internal const int BodyIdleDefaultSeconds = 30;
    private static HttpDeadlineSettings _current = new(TimeSpan.FromSeconds(HeaderDefaultSeconds),
        TimeSpan.FromSeconds(OverallDefaultSeconds), TimeSpan.FromSeconds(BodyIdleDefaultSeconds));

    internal static HttpDeadlineSettings Current
    {
        get => Volatile.Read(ref _current);
        set => Volatile.Write(ref _current, value);
    }
}
