using System.Buffers;
using System.Security.Cryptography;

namespace MeowChan.PluginHost.Http;

/// <summary>
/// Accumulates bounded HTTP bodies in <see cref="ArrayPool{T}"/> chunks up to 64 KiB instead of
/// growing a <see cref="MemoryStream"/> through repeated LOH doubling arrays.
/// </summary>
internal sealed class PooledMetadataBuffer : IDisposable
{
    internal const int ChunkSize = 64 * 1024;

    private readonly int _maximumBytes;
    private readonly bool _clearOnReturn;
    private readonly ArrayPool<byte> _pool;
    private readonly List<Chunk> _chunks = new();
    private int _totalLength;
    private bool _disposed;

    internal PooledMetadataBuffer(int maximumBytes, bool clearOnReturn = false, ArrayPool<byte>? pool = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        _maximumBytes = maximumBytes;
        _clearOnReturn = clearOnReturn;
        _pool = pool ?? ArrayPool<byte>.Shared;
    }

    internal int Length => _totalLength;

    internal static bool HasIdentityEncoding(ICollection<string> encodings) => encodings.Count == 0
        || encodings.All(static encoding => string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads an identity body to EOF. A null result means the actual body exceeded the limit.</summary>
    internal static async ValueTask<byte[]?> ReadIdentityAsync(Stream body, long? declaredLength, int maximumBytes,
        CancellationToken token, bool clearOnReturn = false, ArrayPool<byte>? pool = null)
    {
        pool ??= ArrayPool<byte>.Shared;
        if (declaredLength is not > 0 || declaredLength > maximumBytes)
        {
            using PooledMetadataBuffer chunks = new(maximumBytes, clearOnReturn, pool);
            return await chunks.ReadChunksAsync(body, null, null, token).ConfigureAwait(false);
        }

        int length = (int)declaredLength.Value;
        byte[]? staging = null;
        byte[]? result = null;
        bool delivered = false;
        try
        {
            int filled = 0;
            // Require body data before reserving a large array based on an untrusted header.
            if (length > ChunkSize)
            {
                int probeLength = Math.Min(ChunkSize, length / 4);
                staging = pool.Rent(probeLength);
                filled = await FillAsync(body, staging.AsMemory(0, probeLength), token).ConfigureAwait(false);
                if (filled < probeLength) return staging.AsSpan(0, filled).ToArray();
            }

            token.ThrowIfCancellationRequested();
            result = GC.AllocateUninitializedArray<byte>(length);
            if (staging != null) staging.AsSpan(0, filled).CopyTo(result);
            filled += await FillAsync(body, result.AsMemory(filled), token).ConfigureAwait(false);
            if (filled < length) return result.AsSpan(0, filled).ToArray();

            // Check EOF even at the limit: custom transports may deliver more than they declared.
            byte? extra = await ReadExtraAsync(body, result, token).ConfigureAwait(false);
            if (extra == null)
            {
                delivered = true;
                return result;
            }
            if (length == maximumBytes) return null;

            using PooledMetadataBuffer tail = new(maximumBytes - length, clearOnReturn, pool);
            return await tail.ReadChunksAsync(body, result, extra, token).ConfigureAwait(false);
        }
        finally
        {
            if (clearOnReturn && !delivered && result != null) CryptographicOperations.ZeroMemory(result);
            if (staging != null) pool.Return(staging, clearOnReturn);
        }
    }

    private async ValueTask<byte[]?> ReadChunksAsync(Stream body, byte[]? prefix, byte? firstByte, CancellationToken token)
    {
        int remaining = _maximumBytes;
        int capacity = Math.Min(4 * 1024, remaining);
        while (remaining > 0)
        {
            byte[]? chunk = _pool.Rent(capacity);
            int filled = 0;
            try
            {
                if (firstByte is byte value)
                {
                    chunk[filled++] = value;
                    firstByte = null;
                }
                filled += await FillAsync(body, chunk.AsMemory(filled, capacity - filled), token).ConfigureAwait(false);
                if (filled > 0)
                {
                    _chunks.Add(new Chunk(chunk, filled));
                    chunk = null;
                    _totalLength += filled;
                }
                if (filled < capacity) return ToArray(prefix);
            }
            finally
            {
                if (chunk != null) _pool.Return(chunk, _clearOnReturn);
            }
            remaining -= filled;
            capacity = Math.Min(ChunkSize, remaining);
        }

        byte[] probe = _chunks.Count == 0 ? new byte[1] : _chunks[^1].Buffer;
        return await ReadExtraAsync(body, probe, token).ConfigureAwait(false) == null ? ToArray(prefix) : null;
    }

    private static async ValueTask<byte?> ReadExtraAsync(Stream body, byte[] buffer, CancellationToken token)
    {
        // The buffer is still private, so the EOF probe can borrow one byte and restore it.
        byte saved = buffer[^1];
        try
        {
            return await body.ReadAsync(buffer.AsMemory(buffer.Length - 1, 1), token).ConfigureAwait(false) == 0
                ? null : buffer[^1];
        }
        finally { buffer[^1] = saved; }
    }

    private static async ValueTask<int> FillAsync(Stream body, Memory<byte> target, CancellationToken token)
    {
        int filled = 0;
        while (filled < target.Length)
        {
            int read = await body.ReadAsync(target.Slice(filled, Math.Min(ChunkSize, target.Length - filled)), token)
                .ConfigureAwait(false);
            if (read == 0) break;
            filled += read;
        }
        return filled;
    }

    internal bool TryAppend(ReadOnlySpan<byte> source)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (source.IsEmpty) return true;
        if (source.Length > _maximumBytes - _totalLength) return false;

        int offset = 0;
        while (offset < source.Length)
        {
            if (_chunks.Count == 0 || _chunks[^1].Length == ChunkSize)
                _chunks.Add(new Chunk(_pool.Rent(ChunkSize), 0));

            int lastIndex = _chunks.Count - 1;
            Chunk current = _chunks[lastIndex];
            int copy = Math.Min(source.Length - offset, ChunkSize - current.Length);
            source.Slice(offset, copy).CopyTo(current.Buffer.AsSpan(current.Length, copy));
            _chunks[lastIndex] = new Chunk(current.Buffer, current.Length + copy);
            offset += copy;
            _totalLength += copy;
        }
        return true;
    }

    internal byte[] ToArray() => ToArray(null);

    private byte[] ToArray(byte[]? prefix)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_totalLength == 0 && prefix == null) return [];
        int offset = prefix?.Length ?? 0;
        byte[] result = GC.AllocateUninitializedArray<byte>(offset + _totalLength);
        if (prefix != null) prefix.AsSpan().CopyTo(result);
        foreach (Chunk chunk in _chunks)
        {
            chunk.Buffer.AsSpan(0, chunk.Length).CopyTo(result.AsSpan(offset, chunk.Length));
            offset += chunk.Length;
        }
        return result;
    }

    /// <summary>
    /// Creates a non-owning read-only stream over the buffered chunks (for streaming decompression without
    /// materializing an intermediate contiguous LOH array). Valid while this buffer remains undisposed.
    /// </summary>
    internal Stream CreateReadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new ChunkReadStream(this);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (Chunk chunk in _chunks)
            _pool.Return(chunk.Buffer, _clearOnReturn);
        _chunks.Clear();
        _totalLength = 0;
    }

    private readonly record struct Chunk(byte[] Buffer, int Length);

    private sealed class ChunkReadStream(PooledMetadataBuffer owner) : Stream
    {
        private int _chunkIndex;
        private int _chunkOffset;
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => owner._totalLength;
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(owner._disposed, owner);
            if (buffer.IsEmpty) return 0;
            int totalCopied = 0;
            while (!buffer.IsEmpty && _chunkIndex < owner._chunks.Count)
            {
                Chunk chunk = owner._chunks[_chunkIndex];
                int available = chunk.Length - _chunkOffset;
                if (available <= 0)
                {
                    _chunkIndex++;
                    _chunkOffset = 0;
                    continue;
                }
                int copy = Math.Min(buffer.Length, available);
                chunk.Buffer.AsSpan(_chunkOffset, copy).CopyTo(buffer);
                _chunkOffset += copy;
                _position += copy;
                totalCopied += copy;
                buffer = buffer[copy..];
                if (_chunkOffset == chunk.Length)
                {
                    _chunkIndex++;
                    _chunkOffset = 0;
                }
            }
            return totalCopied;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<int>(Read(buffer.Span));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Read(buffer.AsSpan(offset, count)));
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
