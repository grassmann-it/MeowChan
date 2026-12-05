using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace MeowChan.Archive;

/// <summary>Counts the full encoded size for the limit diagnostic. Only a publishable prefix reaches the staging file.</summary>
internal sealed class BooruCatalogOutput(Stream stage, long ceiling, IncrementalHash? hash, CancellationToken token) : Stream
{
    private long _length;
    public override long Length => _length;

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        token.ThrowIfCancellationRequested();
        _length = checked(_length + buffer.Length);
        if (_length > ceiling) return;
        stage.Write(buffer);
        hash?.AppendData(buffer);
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Flush() => stage.Flush();
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Position { get => _length; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
