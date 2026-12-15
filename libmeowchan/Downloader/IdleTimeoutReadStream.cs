using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Downloader;

/// <summary>
/// Borrows a response stream and limits each asynchronous read. Time spent between
/// reads, including bandwidth admission and disk writes, does not consume this limit.
/// The caller retains ownership of the underlying stream.
/// </summary>
internal sealed class IdleTimeoutReadStream : Stream
{
    private readonly Stream _inner;
    private readonly TimeSpan _idleTimeout;
    private readonly TimeProvider _timeProvider;
    private readonly Func<ReadOnlyMemory<byte>, CancellationToken, Task>? _afterRead;
    private readonly object _gate = new();
    private readonly List<ReadDeadline> _active = new();
    private ReadDeadline? _idle;
    private bool _disposed;
    private volatile bool _detachedRead;

    public IdleTimeoutReadStream(Stream inner, TimeSpan idleTimeout, TimeProvider timeProvider,
        Func<ReadOnlyMemory<byte>, CancellationToken, Task>? afterRead = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        ValidateTimeout(idleTimeout, nameof(idleTimeout));
        _idleTimeout = idleTimeout;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _afterRead = afterRead;
    }

    internal static void ValidateTimeout(TimeSpan timeout, string parameterName)
    {
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1L)
            throw new ArgumentOutOfRangeException(parameterName, "The body idle timeout must be positive and fit within a timer interval.");
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    // A detached read can still mutate the caller's memory. Its array must
    // stay out of the pool even after this wrapper or the response is disposed.
    internal bool CanReturnReadBuffer => !_detachedRead;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadDeadline deadline;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            deadline = _idle ?? new ReadDeadline(this);
            _idle = null;
            deadline.Arm();
            _active.Add(deadline);
        }

        int count;
        try
        {
            using AsyncCancellationLink linked = new AsyncCancellationLink(cancellationToken, deadline.Token);
            Task<int>? read = null;
            try
            {
                ValueTask<int> pending = _inner.ReadAsync(buffer, linked.Token);
                if (pending.IsCompletedSuccessfully) count = pending.Result;
                else
                {
                    read = pending.AsTask();
                    // Caller cancellation waits for cooperative cleanup. The idle
                    // deadline can detach a read that will not drain.
                    count = await read.WaitAsync(deadline.Token).ConfigureAwait(false);
                }
                deadline.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException exception)
            {
                // WaitAsync can win before the deadline's forwarding callback.
                linked.RequestCancellation();
                if (read != null)
                {
                    if (!read.IsCompleted) _detachedRead = true;
                    _ = ObserveLateReadAsync(read);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (deadline.Expired)
                    throw new TimeoutException("The media body did not supply data within the idle timeout.", exception);
                throw;
            }
        }
        finally
        {
            lock (_gate)
            {
                _active.Remove(deadline);
                if (_disposed || deadline.Expired || _idle != null)
                    deadline.Dispose();
                else
                {
                    deadline.Disarm();
                    _idle = deadline;
                }
            }
        }
        // Accounting and validation of a completed read are outside the HTTP idle deadline.
        if (_afterRead != null && !buffer.IsEmpty)
            await _afterRead(buffer[..count], cancellationToken).ConfigureAwait(false);
        return count;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_gate)
            {
                _disposed = true;
                _idle?.Dispose();
                _idle = null;
                foreach (ReadDeadline deadline in _active)
                    deadline.Cancel();
            }
        }
        base.Dispose(disposing);
    }

    private static async Task ObserveLateReadAsync(Task read)
    {
        // A custom stream may ignore cancellation. The worker disposes the owning
        // response after our bounded wait; observe any subsequently reported error.
        try { await read.ConfigureAwait(false); }
        catch (Exception) { }
    }

    // All timer changes and callbacks use the stream gate. A cancelled source
    // is retired, so a detached read can only retain its own cancelled token.
    private sealed class ReadDeadline(IdleTimeoutReadStream owner) : IDisposable
    {
        private readonly CancellationTokenSource _source = new();
        private ITimer? _timer;
        private Task? _cancellation;
        private bool _armed;
        private bool _rearmed;
        private long _started;
        private volatile bool _expired;

        internal CancellationToken Token => _source.Token;
        internal bool Expired => _expired;

        internal void Arm()
        {
            _started = owner._timeProvider.GetTimestamp();
            _armed = true;
            if (_timer == null)
            {
                try
                {
                    _timer = owner._timeProvider.CreateTimer(OnElapsed, _source, owner._idleTimeout, Timeout.InfiniteTimeSpan);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }
            else
            {
                _rearmed = true;
                _timer.Change(owner._idleTimeout, Timeout.InfiniteTimeSpan);
            }
        }

        internal void Disarm()
        {
            _armed = false;
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        private void OnElapsed(object? state)
        {
            lock (owner._gate)
            {
                if (!_armed) return;
                if (_rearmed || OperatingSystem.IsWindows())
                {
                    // A queued callback can outlive an earlier read, and Windows
                    // timers can fire early even on the first read.
                    TimeSpan remaining = owner._idleTimeout - owner._timeProvider.GetElapsedTime(_started);
                    if (remaining > TimeSpan.Zero)
                    {
                        _timer!.Change(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
                        return;
                    }
                }

                _armed = false;
                _expired = true;
                _cancellation = ((CancellationTokenSource)state!).CancelAsync();
            }
        }

        internal void Cancel()
        {
            StopTimer();
            _cancellation ??= _source.CancelAsync();
        }

        public void Dispose()
        {
            StopTimer();
            if (_cancellation is { } cancellation && !cancellation.IsCompletedSuccessfully)
                _ = DisposeAfterCancellationAsync(cancellation);
            else
                _source.Dispose();
        }

        private void StopTimer()
        {
            _armed = false;
            _timer?.Dispose();
            _timer = null;
        }

        private async Task DisposeAfterCancellationAsync(Task cancellation)
        {
            try { await cancellation.ConfigureAwait(false); }
            catch (Exception) { } // Observe callback failures independently of the read result.
            finally { _source.Dispose(); }
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use asynchronous reads.");
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
