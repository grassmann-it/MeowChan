using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;

namespace MeowChan.Storage;

/// <summary>Non-owning, seekable view; sync codec callbacks share a budgeted read-ahead block.</summary>
internal sealed class BudgetedMediaReadStream(Stream source, Func<int, CancellationToken, Task> reserve,
    CancellationToken lifetime, bool nativeCallbacks = false, bool chargeAfterRead = false,
    MediaReadLane lane = MediaReadLane.Unclassified) : Stream
{
    private const int ReadAheadBytes = 64 * 1024;
    // LibVLC invokes reads on native threads, without the caller's ExecutionContext.
    internal static BudgetedMediaReadStream? ForVerification(Stream source, CancellationToken token, bool nativeCallbacks = false)
    {
        if (IntegrityReadMeter.ActiveScope is not { Limiter: { } limit } scope) return null;
        return new(source, (count, cancel) =>
        {
            scope.Record(count);
            return limit.ThrottleAsync(count, cancel);
        }, token, nativeCallbacks, chargeAfterRead: true);
    }

    private Exception? _readError;
    private byte[]? _buffer;
    private long _position = source.Position;
    private long _bufferStart;
    private int _bufferCount;
    private bool _disposed;
    private readonly SourceCounters? _counters = source is FileStream ? TransferMeter.For(TransferMeter.LocalKey) : null;
    internal void CheckRead()
    {
        lifetime.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_readError is { } error) throw new IOException("The budgeted media stream could not be read.", error);
    }
    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    public override long Position { get => Seek(0, SeekOrigin.Current); set => Seek(value, SeekOrigin.Begin); }
    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long start = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        long next = checked(start + offset);
        if (next < 0) throw new IOException();
        return _position = next;
    }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        int total = 0;
        try
        {
            CheckRead();
            // Skia requests exact reads in its callbacks. Split large requests without reporting a short read unless EOF.
            while (total < buffer.Length)
            {
                lifetime.ThrowIfCancellationRequested();
                int copied = CopyBuffered(buffer[total..]);
                if (copied == 0 && !Refill()) break;
                total += copied;
            }
        }
        catch (Exception error) when (nativeCallbacks && error is (IOException or OperationCanceledException or UnauthorizedAccessException))
        {
            // Do not let exceptions unwind through a native Skia callback.
            _readError = error;
        }
        return total;
    }

    private int CopyBuffered(Span<byte> target)
    {
        long offset = _position - _bufferStart;
        if (offset < 0 || offset >= _bufferCount) return 0;
        int count = Math.Min(target.Length, _bufferCount - (int)offset);
        _buffer!.AsSpan((int)offset, count).CopyTo(target);
        _position += count;
        return count;
    }

    private bool Refill()
    {
        int count = Count(ReadAheadBytes);
        if (count == 0) return false;
        // Only a refill can block on budget. Cached reads (including rewinds inside this block) cost no I/O.
        if (!chargeAfterRead) reserve(count, lifetime).GetAwaiter().GetResult();
        lifetime.ThrowIfCancellationRequested();
        _buffer ??= ArrayPool<byte>.Shared.Rent(ReadAheadBytes);
        _bufferCount = 0;
        SeekSource();
        int read = source.Read(_buffer.AsSpan(0, count));
        CountDiskRead(read);
        if (chargeAfterRead && read > 0) reserve(read, lifetime).GetAwaiter().GetResult();
        _bufferStart = _position;
        _bufferCount = read;
        return read != 0;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        CheckRead();
        cancellationToken.ThrowIfCancellationRequested();
        int cached = CopyBuffered(buffer.Span);
        if (cached != 0) return cached;
        // Verification already reads sizeable, sequential blocks. No read-ahead or extra copy on that path.
        int count = Count(buffer.Length);
        if (count == 0) return 0;
        if (!chargeAfterRead) await reserve(count, cancellationToken).ConfigureAwait(false);
        lifetime.ThrowIfCancellationRequested();
        cancellationToken.ThrowIfCancellationRequested();
        SeekSource();
        int read = await source.ReadAsync(buffer[..count], cancellationToken).ConfigureAwait(false);
        CountDiskRead(read);
        _position += read;
        if (chargeAfterRead && read > 0) await reserve(read, cancellationToken).ConfigureAwait(false);
        return read;
    }

    private void SeekSource()
    {
        if (source.Position != _position) source.Position = _position;
    }

    private void CountDiskRead(int read)
    {
        if (_counters != null) Interlocked.Add(ref _counters.DiskRead, read);
        MediaReadAttribution.Record(lane, read);
    }

    private int Count(int requested) => (int)Math.Min(Math.Max(0, Length - Position),
        Math.Min(requested, LocalMediaReadBudget.BlockBytes));

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (_buffer is { } leased) ArrayPool<byte>.Shared.Return(leased, clearArray: true);
            _buffer = null;
            _bufferCount = 0;
        }
        base.Dispose(disposing);
    }
}
