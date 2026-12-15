using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;

namespace MeowChan.Http;

internal enum TransferFailureKind { HttpStatus, Request, ResponseBody }

// Keep only the fields needed in Diagnostics. Request URLs, headers, bodies and exception messages are not retained.
internal sealed record TransferFailure(string Source, long Number, DateTimeOffset At, TransferFailureKind Kind, HttpStatusCode? Status);

internal sealed class TransferFailureHistory
{
    internal const int DefaultLimit = 256, MinimumLimit = 1, MaximumLimit = 4096;

    private readonly object _gate = new();
    private readonly Queue<TransferFailure> _failures = new();
    private int _limit = DefaultLimit;

    internal void Record(SourceCounters counters, string source, TransferFailureKind kind, HttpStatusCode? status)
    {
        lock (_gate)
        {
            long number = Interlocked.Increment(ref counters.Errors);
            _failures.Enqueue(new(source, number, DateTimeOffset.UtcNow, kind, status));
            Trim();
        }
    }

    internal TransferFailure[] Snapshot()
    {
        lock (_gate) return _failures.ToArray();
    }

    internal void SetLimit(int limit)
    {
        lock (_gate)
        {
            _limit = Math.Clamp(limit, MinimumLimit, MaximumLimit);
            Trim();
        }
    }

    private void Trim()
    {
        while (_failures.Count > _limit) _failures.Dequeue();
    }
}
