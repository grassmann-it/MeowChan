using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Storage;

/// <summary>Read-only, seekable snapshot of the exact bytes consumed by the verifier.</summary>
internal sealed class PooledMediaSource : Stream
{
    private const int SegmentBytes = 64 * 1024;
    // Keep at most eight returned segments in this bucket; large preload bursts
    // must not fill the process-wide shared pool with otherwise idle originals.
    private static readonly ArrayPool<byte> Segments = ArrayPool<byte>.Create(SegmentBytes, 8);

    internal static long BufferBytes(long length) =>
        checked((Math.Max(1L, length) - 1) / SegmentBytes * SegmentBytes + SegmentBytes);

    private readonly List<byte[]> _segments = [];
    private bool _disposed;
    private long _length, _position;

    internal async Task<byte[]> LoadAndHashAsync(FileStream source, long expectedLength, CancellationToken token)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await LoadAsync(source, expectedLength, hash, token).ConfigureAwait(false);
        return hash.GetHashAndReset();
    }

    internal Task LoadAsync(FileStream source, long expectedLength, CancellationToken token) =>
        LoadAsync(source, expectedLength, null, token);

    private async Task LoadAsync(FileStream source, long expectedLength, IncrementalHash? hash, CancellationToken token)
    {
        var meter = new MediaAssetSnapshot.AssetReadMeter(source, hash == null ? MediaReadLane.Image : MediaReadLane.OriginalSha);
        while (_length < expectedLength)
        {
            token.ThrowIfCancellationRequested();
            byte[] segment = RentSegment();
            int length = (int)Math.Min(expectedLength - _length, SegmentBytes);
            for (int offset = 0; offset < length;)
            {
                int read = await meter.ReadAsync(segment.AsMemory(offset, length - offset), token)
                    .ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                hash?.AppendData(segment, offset, read);
                offset += read;
            }
            _length += length;
        }
        // EOF cannot alter the existing bytes; a non-EOF read invalidates the entire snapshot.
        byte[] probe = _segments.Count == 0 ? RentSegment() : _segments[0];
        if (await meter.ReadAsync(probe.AsMemory(0, 1), token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("The recorded media asset has changed length.");
        token.ThrowIfCancellationRequested();
    }

    private byte[] RentSegment()
    {
        _segments.EnsureCapacity(_segments.Count + 1);
        byte[] segment = Segments.Rent(SegmentBytes);
        _segments.Add(segment);
        return segment;
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => false;
    public override long Length { get { ObjectDisposedException.ThrowIf(_disposed, this); return _length; } }
    public override long Position { get => Seek(0, SeekOrigin.Current); set => Seek(value, SeekOrigin.Begin); }
    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long start = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => _length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        long next = checked(start + offset);
        if (next < 0) throw new IOException();
        return _position = next;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int count = (int)Math.Min(buffer.Length, Math.Max(0, _length - _position));
        for (int copied = 0; copied < count;)
        {
            int offset = (int)(_position % SegmentBytes);
            int size = Math.Min(SegmentBytes - offset, count - copied);
            _segments[(int)(_position / SegmentBytes)].AsSpan(offset, size).CopyTo(buffer[copied..]);
            _position += size;
            copied += size;
        }
        return count;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            foreach (byte[] segment in _segments) Segments.Return(segment, clearArray: true);
            _segments.Clear();
        }
        base.Dispose(disposing);
    }
}
