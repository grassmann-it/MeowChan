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
    public FrameCodec(Stream input, Stream output, bool leaveOpen = true)
    {
        _input = input;
        _output = output;
        _leaveOpen = leaveOpen;
    }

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

    public Task WritePayloadAsync<TPayload>(WireEnvelope<TPayload> envelope, CancellationToken cancellationToken, int payloadBytesHint = 0) =>
        TryWritePayloadAsync(envelope, null, cancellationToken, payloadBytesHint);

    /// <summary>Runs admission with the writer held. The admission callback must start the write synchronously if accepted.</summary>
    internal Task<bool> TryWriteAsync(WireEnvelope envelope, Func<Action, bool>? tryStart,
        CancellationToken cancellationToken) =>
        TryWriteCoreAsync(() => FrameBuffer.Serialize(envelope), tryStart, cancellationToken);

    /// <summary>Streams a typed payload directly into the length-prefixed frame without an intermediate JsonElement DOM.</summary>
    internal Task<bool> TryWritePayloadAsync<TPayload>(WireEnvelope<TPayload> envelope, Func<Action, bool>? tryStart,
        CancellationToken cancellationToken, int payloadBytesHint = 0) =>
        TryWriteCoreAsync(() => FrameBuffer.SerializePayload(envelope, payloadBytesHint), tryStart, cancellationToken);

    private async Task<bool> TryWriteCoreAsync(Func<FrameBuffer> serialize, Func<Action, bool>? tryStart,
        CancellationToken cancellationToken)
    {
        await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        Task? write = null;
        FrameBuffer? frame = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            frame = serialize();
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
            await _output.WriteAsync(frame.Memory, CancellationToken.None).ConfigureAwait(false);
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
/// A length-prefixed frame. Serialization fails as soon as the written JSON
/// exceeds the frame limit. Only the initial scratch size is pooled.
/// </summary>
internal sealed class FrameBuffer : IBufferWriter<byte>, IDisposable
{
    private const int PrefixBytes = 4;
    private const int InitialBytes = 16 * 1024;
    private const int LimitBytes = PrefixBytes + ProtocolVersion.MaximumFrameBytes;
    private const long MaximumBufferRequestBytes = LimitBytes * 6L;
    private byte[]? _buffer;
    private int _written = PrefixBytes;

    /// <summary>Frames currently holding a buffer, for lifetime tests.</summary>
    internal static int Outstanding => Volatile.Read(ref s_outstanding);
    private static int s_outstanding;

    private FrameBuffer(int initialCapacity = InitialBytes)
    {
        int size = (int)Math.Clamp((long)initialCapacity, InitialBytes, LimitBytes);
        _buffer = Allocate(size);
        Interlocked.Increment(ref s_outstanding);
    }

    // A large frame or a pessimistic JSON escape hint needs contiguous storage for this write
    // only. Rent up to the existing scratch size and allocate larger requests at their exact size.
    internal static byte[] Allocate(int size) => size <= InitialBytes
        ? ArrayPool<byte>.Shared.Rent(size) : GC.AllocateUninitializedArray<byte>(size);

    internal static void Release(byte[] buffer)
    {
        if (buffer.Length <= InitialBytes) ArrayPool<byte>.Shared.Return(buffer);
    }

    internal ReadOnlyMemory<byte> Memory => (_buffer ?? throw new ObjectDisposedException(nameof(FrameBuffer))).AsMemory(0, _written);
    internal int BufferCapacity => _buffer?.Length ?? 0;

    internal static FrameBuffer Serialize(WireEnvelope envelope) => SerializeCore(envelope, InitialBytes);

    internal static FrameBuffer SerializePayload<TPayload>(WireEnvelope<TPayload> envelope, int payloadBytesHint = 0)
    {
        int initialBytes = payloadBytesHint <= 0
            ? InitialBytes
            : (int)Math.Clamp((long)PrefixBytes + 256 + payloadBytesHint, InitialBytes, LimitBytes);
        return SerializeCore(envelope, initialBytes);
    }

    private static FrameBuffer SerializeCore<TEnvelope>(TEnvelope envelope, int initialBytes)
    {
        FrameBuffer frame = new(initialBytes);
        try
        {
            using (Utf8JsonWriter writer = new(frame, new JsonWriterOptions { Encoder = WireJson.Options.Encoder, SkipValidation = true }))
                JsonSerializer.Serialize(writer, envelope, WireJson.Options);
            BinaryPrimitives.WriteInt32LittleEndian(frame._buffer, frame._written - PrefixBytes);
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    public void Advance(int count)
    {
        if (count < 0 || _buffer is null || count > _buffer.Length - _written) throw new InvalidOperationException("Invalid frame advance.");
        // A failed flush leaves the writer's pending bytes available for disposal to flush again.
        if (count > LimitBytes - _written) throw new FrameLimitException("The protocol frame exceeds 16 MiB.");
        _written += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsMemory(_written);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsSpan(_written);
    }

    private void Ensure(int sizeHint)
    {
        byte[] buffer = _buffer ?? throw new ObjectDisposedException(nameof(FrameBuffer));
        int required = Math.Max(sizeHint, 1);
        if (required <= buffer.Length - _written) return;
        // Allow pessimistic JSON escaping hints while bounding the rent before Advance checks the actual bytes.
        long minimumSize = (long)_written + required;
        if (minimumSize > MaximumBufferRequestBytes) throw new FrameLimitException("The protocol frame exceeds 16 MiB.");
        if (buffer.Length - _written >= required) return;
        long doubled = Math.Min((long)buffer.Length * 2, LimitBytes);
        long size = Math.Max(minimumSize, doubled);
        byte[] next = Allocate((int)size);
        buffer.AsSpan(0, _written).CopyTo(next);
        _buffer = next;
        Release(buffer);
    }

    public void Dispose()
    {
        byte[]? buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is null) return;
        Release(buffer);
        Interlocked.Decrement(ref s_outstanding);
    }
}
