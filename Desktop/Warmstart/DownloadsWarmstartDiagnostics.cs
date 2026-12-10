using System;
using System.Diagnostics;
using System.Threading;
using Serilog;

namespace MeowChan.Desktop.Warmstart;

/// <summary>
/// Exactly one decision per start: either the Downloads page bound a snapshot or the attempt
/// finally missed for one concrete reason. A transient lease conflict is never a final miss.
/// </summary>
internal sealed class DownloadsWarmstartDiagnostics
{
    private readonly ILogger _logger;
    private readonly long _startedAt;
    private int _decided;

    internal DownloadsWarmstartDiagnostics(ILogger logger, long startedAt)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _startedAt = startedAt;
    }

    internal bool IsDecided => Volatile.Read(ref _decided) != 0;

    internal bool TryRecordBound(int rows, int attempt)
    {
        if (Interlocked.Exchange(ref _decided, 1) != 0) return false;
        _logger.Information("Downloads warm start: bound ({Rows} rows, {Milliseconds} ms, attempt {Attempt})",
            rows, ElapsedMilliseconds(), attempt);
        return true;
    }

    internal bool TryRecordMiss(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (Interlocked.Exchange(ref _decided, 1) != 0) return false;
        _logger.Information("Downloads warm start: missed: {Reason}", reason);
        return true;
    }

    private long ElapsedMilliseconds() => (long)Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds;
}
