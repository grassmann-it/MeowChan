using System.Buffers;

namespace MeowChan.PluginHost.Http;

/// <summary>
/// Accumulates bounded HTTP metadata responses in 64 KiB <see cref="ArrayPool{T}"/> SOH chunks instead of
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

    internal byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_totalLength == 0) return [];
        byte[] result = GC.AllocateUninitializedArray<byte>(_totalLength);
        int offset = 0;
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
