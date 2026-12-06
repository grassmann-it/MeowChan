using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;

namespace MeowChan.Storage;

/// <summary>Non-owning, seekable view. A rewind never restores read credit.</summary>
internal sealed class BudgetedMediaReadStream(Stream source, Func<int, CancellationToken, Task> reserve,
    CancellationToken lifetime, bool nativeCallbacks = false, bool chargeAfterRead = false) : Stream
{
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
    private readonly SourceCounters? _counters = source is FileStream ? TransferMeter.For(TransferMeter.LocalKey) : null;
    internal void CheckRead()
    {
        lifetime.ThrowIfCancellationRequested();
        if (_readError is { } error) throw new IOException("The budgeted media stream could not be read.", error);
    }
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    public override long Position { get => source.Position; set => source.Position = value; }
    public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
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
                int count = Count(buffer.Length - total);
                if (count == 0) break;
                if (!chargeAfterRead) reserve(count, lifetime).GetAwaiter().GetResult();
                lifetime.ThrowIfCancellationRequested();
                int read = source.Read(buffer.Slice(total, count));
                if (read == 0) break;
                CountDiskRead(read);
                if (chargeAfterRead) reserve(read, lifetime).GetAwaiter().GetResult();
                total += read;
            }
        }
        catch (Exception error) when (nativeCallbacks && error is (IOException or OperationCanceledException or UnauthorizedAccessException))
        {
            // Do not let exceptions unwind through a native Skia callback.
            _readError = error;
        }
        return total;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        lifetime.ThrowIfCancellationRequested();
        cancellationToken.ThrowIfCancellationRequested();
        int count = Count(buffer.Length);
        if (count == 0) return 0;
        if (!chargeAfterRead) await reserve(count, cancellationToken).ConfigureAwait(false);
        lifetime.ThrowIfCancellationRequested();
        int read = await source.ReadAsync(buffer[..count], cancellationToken).ConfigureAwait(false);
        CountDiskRead(read);
        if (chargeAfterRead && read > 0) await reserve(read, cancellationToken).ConfigureAwait(false);
        return read;
    }

    private void CountDiskRead(int read)
    {
        if (_counters != null) Interlocked.Add(ref _counters.DiskRead, read);
    }

    private int Count(int requested) => (int)Math.Min(Math.Max(0, Length - Position),
        Math.Min(requested, LocalMediaReadBudget.BlockBytes));
}
