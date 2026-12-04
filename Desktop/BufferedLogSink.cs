using System;
using System.Collections.Generic;
using System.Threading;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace MeowChan.Desktop;

/// <summary>
/// Keeps routine log lines off the calling thread. The shared file sink locks, appends and flushes the file
/// per event; routine events are collected and written together after <see cref="FlushDelay"/> or once
/// <see cref="FlushThreshold"/> are pending. A warning or worse is written at once, after every earlier
/// pending line, so an error is never later in the file than the routine lines that preceded it and is
/// already on disk when the process is ended abruptly. Disposal writes what is left.
/// </summary>
internal sealed class BufferedLogSink : ILogEventSink, IDisposable
{
    internal static readonly TimeSpan FlushDelay = TimeSpan.FromSeconds(1);
    internal const int FlushThreshold = 256;
    // Beyond this the oldest routine lines are dropped instead of growing without limit.
    internal const int MaximumPending = 10_000;

    private readonly ILogEventSink _inner;
    private readonly object _gate = new();
    private readonly Queue<LogEvent> _pending = new();
    private readonly Timer _timer;
    private bool _timerArmed;
    private bool _disposed;
    private long _dropped;
    private long _writes;

    internal BufferedLogSink(ILogEventSink inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _timer = new Timer(static state => ((BufferedLogSink)state!).Flush(), this, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Calls into the wrapped sink; a test can tell batched writes from per-event writes.</summary>
    internal long InnerWrites => Interlocked.Read(ref _writes);

    internal int Pending { get { lock (_gate) return _pending.Count; } }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        lock (_gate)
        {
            if (_disposed) return;
            if (logEvent.Level >= LogEventLevel.Warning)
            {
                DrainLocked();
                Write(logEvent);
                return;
            }
            if (_pending.Count >= MaximumPending)
            {
                _pending.Dequeue();
                _dropped++;
            }
            _pending.Enqueue(logEvent);
            if (_pending.Count >= FlushThreshold) DrainLocked();
            else if (!_timerArmed)
            {
                _timerArmed = true;
                _timer.Change(FlushDelay, Timeout.InfiniteTimeSpan);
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
        (_inner as IDisposable)?.Dispose();
    }

    private void DrainLocked()
    {
        if (_dropped > 0)
        {
            long dropped = _dropped;
            _dropped = 0;
            Write(new LogEvent(DateTimeOffset.Now, LogEventLevel.Warning, null,
                new MessageTemplate([new TextToken($"{dropped} routine log lines were dropped while the log file was not keeping up.")]), []));
        }
        while (_pending.TryDequeue(out LogEvent? pending)) Write(pending);
    }

    private void Write(LogEvent logEvent)
    {
        Interlocked.Increment(ref _writes);
        // A failing file must not throw into the logging caller; Serilog's own sinks report to SelfLog.
        try { _inner.Emit(logEvent); }
        catch (Exception error) { Serilog.Debugging.SelfLog.WriteLine("Buffered log write failed: {0}", error); }
    }
}
