using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Gallery;

/// <summary>
/// Read-only counting adapter that records bytes read from local files into <see cref="TransferMeter"/>
/// (<see cref="TransferMeter.LocalKey"/> by default).
/// </summary>
internal sealed class GalleryDiskReadStream : Stream
{
    private static readonly SourceCounters LocalCounters = TransferMeter.For(TransferMeter.LocalKey);

    private readonly Stream _inner;
    private readonly SourceCounters _counters;
    private readonly bool _leaveOpen;
    private readonly MediaReadLane _lane;
    private long _bytesRead;

    internal GalleryDiskReadStream(Stream inner, SourceCounters? counters = null, bool leaveOpen = false,
        MediaReadLane lane = MediaReadLane.Unclassified)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _counters = counters ?? LocalCounters;
        _leaveOpen = leaveOpen;
        _lane = lane;
    }

    internal long BytesRead => Interlocked.Read(ref _bytesRead);

    internal static void Count(long bytes, SourceCounters? counters = null, MediaReadLane lane = MediaReadLane.Unclassified)
    {
        if (bytes > 0) Interlocked.Add(ref (counters ?? LocalCounters).DiskRead, bytes);
        MediaReadAttribution.Record(lane, bytes);
    }

    /// <summary>
    /// Wraps <paramref name="stream"/> with <c>leaveOpen: true</c> only when it is a <see cref="FileStream"/>;
    /// returns null for already-metered or in-memory streams so callers never double-count or dispose a borrowed stream.
    /// </summary>
    internal static GalleryDiskReadStream? TryWrapFile(Stream stream, SourceCounters? counters = null,
        MediaReadLane lane = MediaReadLane.Unclassified) =>
        stream is FileStream ? new GalleryDiskReadStream(stream, counters, leaveOpen: true, lane) : null;

    internal static byte[]? ReadBoundedBytes(string path, int maximumBytes, SourceCounters? counters = null)
    {
        try
        {
            using FileStream file = RegularProfileFile.OpenRead(path);
            return ReadBoundedBytes(file, maximumBytes, counters);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static byte[] ReadBoundedBytes(FileStream file, int maximumBytes, SourceCounters? counters)
    {
        long length = file.Length;
        if (length > maximumBytes) throw new ProfileDocumentTooLargeException();
        byte[] bytes = GC.AllocateUninitializedArray<byte>(checked((int)length));
        int read = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        Count(read, counters);
        if (read < bytes.Length) throw new EndOfStreamException();
        int extra = file.ReadByte();
        if (extra != -1) Count(1, counters);
        if (extra != -1 || file.Length != length)
            throw new InvalidDataException("The profile document changed while it was being read.");
        return bytes;
    }

    internal static string ReadBoundedText(FileStream file, int maximumBytes) =>
        DecodeText(ReadBoundedBytes(file, maximumBytes, counters: null));

    internal static string? ReadBoundedText(string path, int maximumBytes, SourceCounters? counters = null)
    {
        byte[]? bytes = ReadBoundedBytes(path, maximumBytes, counters);
        return bytes is null ? null : DecodeText(bytes);
    }

    private static string DecodeText(byte[] bytes)
    {
        using MemoryStream input = new(bytes, writable: false);
        using StreamReader reader = new(input, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    internal static string ReadAllText(string path)
    {
        using FileStream file = File.OpenRead(path);
        using StreamReader reader = new(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        try { return reader.ReadToEnd(); }
        finally { Count(file.Position); }
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override bool CanTimeout => _inner.CanTimeout;
    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override int ReadTimeout
    {
        get => _inner.ReadTimeout;
        set => _inner.ReadTimeout = value;
    }

    private int Record(int read)
    {
        if (read > 0)
        {
            Interlocked.Add(ref _bytesRead, read);
            Interlocked.Add(ref _counters.DiskRead, read);
            MediaReadAttribution.Record(_lane, read);
        }
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Record(_inner.Read(buffer, offset, count));

    public override int Read(Span<byte> buffer) => Record(_inner.Read(buffer));

    public override int ReadByte()
    {
        int value = _inner.ReadByte();
        if (value != -1) Record(1);
        return value;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Record(await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Record(await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void Flush() => _inner.Flush();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_leaveOpen) _inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_leaveOpen) await _inner.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
