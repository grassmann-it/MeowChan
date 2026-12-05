using System;
using System.Collections.Generic;
using System.Threading;
using Serilog.Core;
using Serilog.Events;

namespace MeowChan.Desktop;

internal interface ILogBatchSink : IDisposable
{
    void WriteBatch(IReadOnlyList<LogEvent> events);
}

/// <summary>
/// Collects routine events for <see cref="FlushDelay"/> or until <see cref="FlushThreshold"/> are pending.
/// A warning or worse is written synchronously in the same batch as any earlier pending lines.
/// Disposal writes what is left.
/// </summary>
internal sealed class BufferedLogSink : ILogEventSink, IDisposable
{
    internal static readonly TimeSpan FlushDelay = TimeSpan.FromSeconds(1);
    internal const int FlushThreshold = 256;
    private readonly ILogBatchSink _inner;
    private readonly object _gate = new();
    // Emit and drain share the gate: the list cannot grow past the threshold.
    private readonly List<LogEvent> _pending = new();
    private readonly Timer _timer;
    private readonly TimeSpan _flushDelay;
    private bool _timerArmed;
    private bool _disposed;

    internal BufferedLogSink(ILogBatchSink inner, TimeSpan? flushDelay = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _flushDelay = flushDelay ?? FlushDelay;
        _timer = new Timer(static state => ((BufferedLogSink)state!).Flush(), this, Timeout.Infinite, Timeout.Infinite);
    }

    internal int Pending { get { lock (_gate) return _pending.Count; } }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        lock (_gate)
        {
            if (_disposed) return;
            _pending.Add(logEvent);
            if (logEvent.Level >= LogEventLevel.Warning || _pending.Count >= FlushThreshold) DrainLocked();
            else if (!_timerArmed)
            {
                _timerArmed = true;
                _timer.Change(_flushDelay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <summary>Writes every pending line now.</summary>
    internal void Flush()
    {
        lock (_gate)
        {
            _timerArmed = false;
            if (!_disposed) DrainLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            DrainLocked();
            _disposed = true;
        }
        _timer.Dispose();
        _inner.Dispose();
    }

    private void DrainLocked()
    {
        if (_pending.Count == 0) return;
        // A failing file must not throw into the logging caller or escape the timer callback.
        try { _inner.WriteBatch(_pending); }
        catch (Exception error) { Serilog.Debugging.SelfLog.WriteLine("Buffered log write failed: {0}", error); }
        finally { _pending.Clear(); }
    }
}
