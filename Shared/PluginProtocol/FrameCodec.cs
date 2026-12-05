using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;

namespace MeowChan.PluginProtocol;

/// <summary>One reader per pipe; all writers share this instance's asynchronous lock.</summary>
internal sealed class FrameCodec : IDisposable
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly SemaphoreSlim _writer = new(1, 1);
    // Only the single reader uses the prefix buffer.
    private readonly byte[] _prefix = new byte[4];
    private int _sawLargeFrame;
    internal const int LargeFrameThresholdBytes = 256 * 1024;
    public FrameCodec(Stream input, Stream output, bool leaveOpen = true)
    {
        _input = input;
        _output = output;
        _leaveOpen = leaveOpen;
    }

    internal bool ConsumeLargeFrameFlag() => Interlocked.Exchange(ref _sawLargeFrame, 0) != 0;

    public async Task<WireEnvelope?> ReadAsync(CancellationToken cancellationToken)
    {
        // One read for the whole prefix where available; end of stream before the first
        // byte is a clean close, inside the prefix a truncated frame.
        int read = await _input.ReadAtLeastAsync(_prefix, _prefix.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (read == 0) return null;
        if (read < _prefix.Length) throw new EndOfStreamException("The protocol frame header is incomplete.");
        int length = BinaryPrimitives.ReadInt32LittleEndian(_prefix);
        if (length <= 0 || length > ProtocolVersion.MaximumFrameBytes)
            throw new FrameLimitException("The protocol frame length is outside the allowed range.");
        if (length >= LargeFrameThresholdBytes) Volatile.Write(ref _sawLargeFrame, 1);
        // The payload owns its parsed JSON. Keep large, short-lived pipe bodies out of the
        // process-wide pool, where a burst on different worker threads can retain each size class.
        byte[] bytes = FrameBuffer.Allocate(length);
        WireEnvelope envelope;
        try
        {
            await _input.ReadExactlyAsync(bytes.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
            envelope = JsonSerializer.Deserialize<WireEnvelope>(bytes.AsSpan(0, length), WireJson.Options)
                ?? throw new JsonException("Empty protocol envelope.");
        }
        finally { FrameBuffer.Release(bytes); }
        if (envelope.Version != ProtocolVersion.Major || string.IsNullOrWhiteSpace(envelope.RequestId)
            || envelope.RequestId.Length > 128 || string.IsNullOrWhiteSpace(envelope.Operation))
            throw new InvalidDataException("Invalid protocol version or envelope identity.");
        return envelope;
    }

    public Task WriteAsync(WireEnvelope envelope, CancellationToken cancellationToken) =>
        TryWriteAsync(envelope, null, cancellationToken);

    internal Task WriteAsync<TPayload>(WireEnvelope<TPayload> envelope, CancellationToken cancellationToken) =>
        TryWriteAsync(envelope, null, cancellationToken);

    /// <summary>Runs admission with the writer held. The admission callback must start the write synchronously if accepted.</summary>
    internal Task<bool> TryWriteAsync(WireEnvelope envelope, Func<Action, bool>? tryStart,
        CancellationToken cancellationToken) =>
        TryWriteSerializedAsync(() => FrameBuffer.Serialize(envelope), tryStart, cancellationToken);

    internal Task<bool> TryWriteAsync<TPayload>(WireEnvelope<TPayload> envelope, Func<Action, bool>? tryStart,
        CancellationToken cancellationToken) =>
        TryWriteSerializedAsync(() => FrameBuffer.Serialize(envelope), tryStart, cancellationToken);

    private async Task<bool> TryWriteSerializedAsync(Func<FrameBuffer> serialize, Func<Action, bool>? tryStart,
        CancellationToken cancellationToken)
    {
        await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        Task? write = null;
        FrameBuffer? frame = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            frame = serialize();
            if (frame.BodyBytes >= LargeFrameThresholdBytes) Volatile.Write(ref _sawLargeFrame, 1);
            cancellationToken.ThrowIfCancellationRequested();
            if (tryStart is null) StartWrite();
            else if (!tryStart(StartWrite)) return false;
        }
        finally
        {
            if (write is null)
            {
                frame?.Dispose();
                _writer.Release();
            }
        }

        // After publication starts the stream owns the frame and the semaphore through Flush,
        // even if the caller stops waiting or a worker exits.
        try { await write!.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _ = write!.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
        return true;

        void StartWrite() => write = WriteFrameAsync(frame!);
    }

    private async Task WriteFrameAsync(FrameBuffer frame)
    {
        try
        {
            await frame.WriteToAsync(_output, CancellationToken.None).ConfigureAwait(false);
            await _output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            frame.Dispose();
            _writer.Release();
        }
    }

    public void Dispose()
    {
        try
        {
            if (_leaveOpen) return;
            try { _input.Dispose(); }
            finally { if (!ReferenceEquals(_input, _output)) _output.Dispose(); }
        }
        finally { _writer.Dispose(); }
    }
}

internal sealed class FrameLimitException(string message) : IOException(message);

/// <summary>
/// A length-prefixed frame backed by pooled chunks rather than a doubling contiguous array.
/// Multi-MiB metadata responses avoid LOH growth and array copies; serialization still fails as
/// soon as the written JSON exceeds the 16 MiB frame limit.
/// </summary>
internal sealed class FrameBuffer : IBufferWriter<byte>, IDisposable
{
    private const int PrefixBytes = 4;
    private const int ChunkBytes = 16 * 1024;
    private const int MaxPooledBytes = 64 * 1024;
    private const int LimitBytes = PrefixBytes + ProtocolVersion.MaximumFrameBytes;
    private const long MaximumBufferRequestBytes = LimitBytes * 6L;
    private readonly List<(byte[] Buffer, int Used)> _sealed = new();
    private byte[]? _current = Allocate(ChunkBytes);
    private int _currentUsed = PrefixBytes;
    private int _totalWritten = PrefixBytes;
    private int _disposed;

    /// <summary>Frames currently holding buffers, for lifetime tests.</summary>
    internal static int Outstanding => Volatile.Read(ref s_outstanding);
    private static int s_outstanding;

    internal int BodyBytes => _totalWritten - PrefixBytes;
    internal int ChunkCount => _sealed.Count + (_current != null && _currentUsed > 0 ? 1 : 0);

    private FrameBuffer() => Interlocked.Increment(ref s_outstanding);

    // Pooled chunks stay below the 85 KiB LOH threshold so large bursts never retain huge pooled arrays.
    internal static byte[] Allocate(int size) => size <= MaxPooledBytes
        ? ArrayPool<byte>.Shared.Rent(size) : GC.AllocateUninitializedArray<byte>(size);

    internal static void Release(byte[] buffer)
    {
        if (buffer.Length <= MaxPooledBytes) ArrayPool<byte>.Shared.Return(buffer);
    }

    internal static FrameBuffer Serialize(WireEnvelope envelope) => SerializeCore(envelope);

    internal static FrameBuffer Serialize<TPayload>(WireEnvelope<TPayload> envelope) => SerializeCore(envelope);

    private static FrameBuffer SerializeCore<T>(T envelope)
    {
        FrameBuffer frame = new();
        try
        {
            using (Utf8JsonWriter writer = new(frame, new JsonWriterOptions { Encoder = WireJson.Options.Encoder, SkipValidation = true }))
                JsonSerializer.Serialize(writer, envelope, WireJson.Options);
            byte[] headerChunk = frame._sealed.Count > 0 ? frame._sealed[0].Buffer : frame._current!;
            BinaryPrimitives.WriteInt32LittleEndian(headerChunk, frame._totalWritten - PrefixBytes);
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    internal async ValueTask WriteToAsync(Stream output, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(FrameBuffer));
        for (int index = 0; index < _sealed.Count; index++)
        {
            (byte[] buffer, int used) = _sealed[index];
            await output.WriteAsync(buffer.AsMemory(0, used), cancellationToken).ConfigureAwait(false);
        }
        if (_current is { } tail && _currentUsed > 0)
            await output.WriteAsync(tail.AsMemory(0, _currentUsed), cancellationToken).ConfigureAwait(false);
    }

    public void Advance(int count)
    {
        if (count < 0 || _current is null || count > _current.Length - _currentUsed) throw new InvalidOperationException("Invalid frame advance.");
        // A failed flush leaves the writer's pending bytes available for disposal to flush again.
        if (count > LimitBytes - _totalWritten) throw new FrameLimitException("The protocol frame exceeds 16 MiB.");
        _currentUsed += count;
        _totalWritten += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0) => Ensure(sizeHint).AsMemory(_currentUsed);

    public Span<byte> GetSpan(int sizeHint = 0) => Ensure(sizeHint).AsSpan(_currentUsed);

    private byte[] Ensure(int sizeHint)
    {
        byte[] current = _current ?? throw new ObjectDisposedException(nameof(FrameBuffer));
        int required = Math.Max(sizeHint, 1);
        // Allow pessimistic JSON escaping hints while bounding the rent before Advance checks the actual bytes.
        long minimumSize = (long)_totalWritten + required;
        if (minimumSize > MaximumBufferRequestBytes) throw new FrameLimitException("The protocol frame exceeds 16 MiB.");
        if (current.Length - _currentUsed >= required) return current;
        _sealed.Add((current, _currentUsed));
        int nextSize = required <= ChunkBytes ? ChunkBytes
            : required <= MaxPooledBytes ? MaxPooledBytes : required;
        byte[] next = Allocate(nextSize);
        _current = next;
        _currentUsed = 0;
        return next;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        for (int index = 0; index < _sealed.Count; index++) Release(_sealed[index].Buffer);
        _sealed.Clear();
        byte[]? tail = Interlocked.Exchange(ref _current, null);
        if (tail is not null) Release(tail);
        Interlocked.Decrement(ref s_outstanding);
    }
}
