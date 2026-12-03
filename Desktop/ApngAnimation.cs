using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SkiaSharp;

namespace MeowChan.Desktop;

/// <summary>APNG chunk framing and composition, with individual PNG rectangles decoded by Skia.</summary>
internal sealed class ApngAnimation : IDisposable
{
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly byte[] _source;
    private readonly Frame[] _frames;
    private readonly (int Offset, int Length)[] _imageProperties;
    private readonly int _imagePropertiesSize;
    private int _last = -1;
    private SKBitmap? _restore;

    private enum Disposal : byte { Keep, Background, Previous }
    private readonly record struct Frame(SKRectI Rect, int Delay, Disposal Disposal, bool BlendOver, bool UsesDefault,
        int FirstData = -1, int LastData = -1);

    internal int Width { get; }
    internal int Height { get; }
    internal int Count => _frames.Length;
    internal int Repetitions { get; }
    internal int Duration(int index) => _frames[index].Delay;

    private ApngAnimation(byte[] source, Frame[] frames, (int Offset, int Length)[] properties,
        int width, int height, int repetitions)
    {
        _source = source;
        _frames = frames;
        _imageProperties = properties;
        foreach (var property in properties) _imagePropertiesSize += property.Length;
        Width = width;
        Height = height;
        Repetitions = repetitions;
    }

    // acTL must occur before IDAT. Seek over the payloads to leave ordinary PNGs on the still-image path.
    // Always restore the position because GalleryImageDecoder may use the same verified handle.
    internal static bool HasAnimationControl(Stream source, CancellationToken token = default)
    {
        long start = source.Position;
        try
        {
            Span<byte> header = stackalloc byte[8];
            if (source.Length - start < 8) return false;
            source.ReadExactly(header);
            if (!header.SequenceEqual(Signature)) return false;
            while (source.Length - source.Position >= 12)
            {
                token.ThrowIfCancellationRequested();
                source.ReadExactly(header);
                uint length = U32(header);
                if (length + 4L > source.Length - source.Position) return false;
                ReadOnlySpan<byte> type = header[4..];
                if (type.SequenceEqual("acTL"u8))
                {
                    if (length != 8) return false;
                    source.ReadExactly(header);
                    return U32(header) > 1;
                }
                if (type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8)) return false;
                source.Seek(length + 4L, SeekOrigin.Current);
            }
            return false;
        }
        finally { source.Position = start; }
    }

    internal static ApngAnimation? Parse(byte[] bytes, CancellationToken token)
    {
        if (!bytes.AsSpan().StartsWith(Signature)) return null;
        ReadOnlySpan<byte> source = bytes;
        ReadOnlySpan<byte> ihdr = Chunk(source, 8, out ReadOnlySpan<byte> type, out int offset);
        if (!type.SequenceEqual("IHDR"u8) || ihdr.Length != 13) throw Invalid();
        int width = PositiveInt(ihdr), height = PositiveInt(ihdr[4..]);
        int declared = 0, repetitions = 0;
        uint sequence = 0;
        bool sawDefault = false, defaultEnded = false;
        Frame? current = null;
        List<Frame> frames = new();
        List<(int, int)> properties = new();
        while (offset < source.Length)
        {
            token.ThrowIfCancellationRequested();
            int chunkStart = offset;
            ReadOnlySpan<byte> payload = Chunk(source, offset, out type, out offset);
            if (type.SequenceEqual("IDAT"u8))
            {
                if (declared == 0) return null;
                if (defaultEnded) throw Invalid();
                sawDefault = true;
                if (current is { UsesDefault: true } frame) current = AddData(frame, chunkStart, offset);
                continue;
            }

            defaultEnded = sawDefault;
            if (type.SequenceEqual("acTL"u8))
            {
                if (sawDefault || declared != 0 || payload.Length != 8) throw Invalid();
                declared = PositiveInt(payload);
                uint plays = U32(payload[4..]);
                // A finite count is stored by the shared player as repetitions after the first pass.
                if (declared > GifFrameDecoder.MaximumFrames || (long)width * height > GifFrameDecoder.MaximumPixels ||
                    plays > (uint)int.MaxValue + 1U)
                    return null;
                repetitions = plays == 0 ? -1 : (int)(plays - 1);
            }
            else if (type.SequenceEqual("fcTL"u8))
            {
                if (payload.Length != 26 || U32(payload) != sequence++) throw Invalid();
                FinishFrame();
                // PNG's chunk ordering permits the first fcTL and acTL in either order before IDAT.
                if (declared != 0 && frames.Count >= declared) throw Invalid();
                current = ReadFrame(payload, width, height, usesDefault: !sawDefault, first: frames.Count == 0);
            }
            else if (type.SequenceEqual("fdAT"u8))
            {
                if (current is not { UsesDefault: false } frame || payload.Length < 4 || U32(payload) != sequence++)
                    throw Invalid();
                current = AddData(frame, chunkStart, offset);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                FinishFrame();
                if (!sawDefault || !payload.IsEmpty || offset != source.Length || frames.Count != declared) throw Invalid();
                return frames.Count > 1
                    ? new(bytes, frames.ToArray(), properties.ToArray(), width, height, repetitions)
                    : null;
            }
            else if (!sawDefault && UsesImageProperty(type))
            {
                // These PNG properties apply equally to all frames. Enforce uniqueness to bound the index.
                foreach (var (position, _) in properties)
                    if (source.Slice(position + 4, 4).SequenceEqual(type)) throw Invalid();
                properties.Add((chunkStart, offset - chunkStart));
            }
            else if ((type[0] & 0x20) == 0) throw Invalid(); // Unknown critical PNG chunk.
        }
        throw Invalid();

        void FinishFrame()
        {
            if (current is not { } frame) return;
            if (frame.FirstData < 0) throw Invalid();
            frames.Add(frame);
        }
    }

    private static bool UsesImageProperty(ReadOnlySpan<byte> type) =>
        type.SequenceEqual("PLTE"u8) || type.SequenceEqual("tRNS"u8) || type.SequenceEqual("sBIT"u8) ||
        type.SequenceEqual("sRGB"u8) || type.SequenceEqual("iCCP"u8) || type.SequenceEqual("cHRM"u8) ||
        type.SequenceEqual("gAMA"u8) || type.SequenceEqual("cICP"u8);

    private static Frame AddData(Frame frame, int start, int end) =>
        frame with { FirstData = frame.FirstData < 0 ? start : frame.FirstData, LastData = end };

    private static Frame ReadFrame(ReadOnlySpan<byte> payload, int width, int height, bool usesDefault, bool first)
    {
        int w = PositiveInt(payload[4..]), h = PositiveInt(payload[8..]);
        uint x = U32(payload[12..]), y = U32(payload[16..]);
        if (x + (long)w > width || y + (long)h > height || payload[24] > 2 || payload[25] > 1 ||
            (usesDefault && (x != 0 || y != 0 || w != width || h != height)))
            throw Invalid();

        int delayNum = BinaryPrimitives.ReadUInt16BigEndian(payload[20..]);
        int delayDen = BinaryPrimitives.ReadUInt16BigEndian(payload[22..]);
        if (delayDen == 0) delayDen = 100;
        // A zero or very short encoded delay uses the same 10 ms floor for every pass.
        int delay = Math.Max(10, (delayNum * 1000 + delayDen / 2) / delayDen);
        var disposal = (Disposal)payload[24];
        if (first && disposal == Disposal.Previous) disposal = Disposal.Background;
        return new(SKRectI.Create((int)x, (int)y, w, h), delay, disposal, payload[25] != 0, usesDefault);
    }

    private static ReadOnlySpan<byte> Chunk(ReadOnlySpan<byte> source, int offset, out ReadOnlySpan<byte> type, out int end)
    {
        if (source.Length - offset < 12) throw Invalid();
        uint length = U32(source[offset..]);
        if (length > source.Length - offset - 12) throw Invalid();
        end = offset + 12 + (int)length;
        if (PreviewPngIntegrity.Crc32(source[(offset + 4)..(end - 4)]) != U32(source[(end - 4)..]))
            throw Invalid();
        type = source.Slice(offset + 4, 4);
        return source.Slice(offset + 8, (int)length);
    }

    private static uint U32(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt32BigEndian(value);
    private static int PositiveInt(ReadOnlySpan<byte> value)
    {
        uint number = U32(value);
        return number is > 0 and <= int.MaxValue ? (int)number : throw Invalid();
    }

    private static ApngFrameDataException Invalid() => new();

    internal void Render(int index, SKBitmap output, CancellationToken token)
    {
        if (index == _last) return;
        try
        {
            using SKCanvas canvas = new(output);
            using SKPaint paint = new();
            if (_last >= index || _last < 0)
            {
                Reset();
                canvas.Clear(SKColors.Transparent);
            }
            while (_last < index)
            {
                token.ThrowIfCancellationRequested();
                paint.BlendMode = SKBlendMode.Src;
                if (_last >= 0)
                {
                    Frame previous = _frames[_last];
                    if (previous.Disposal == Disposal.Background)
                    {
                        paint.BlendMode = SKBlendMode.Clear;
                        canvas.DrawRect((SKRect)previous.Rect, paint);
                    }
                    else if (previous.Disposal == Disposal.Previous)
                    {
                        canvas.DrawBitmap(_restore!, previous.Rect.Left, previous.Rect.Top, paint);
                        _restore!.Dispose();
                        _restore = null;
                    }
                }

                Frame frame = _frames[++_last];
                SKBitmap? pixels = null;
                try
                {
                    pixels = Decode(frame, output.Info, token);
                    if (frame.Disposal == Disposal.Previous)
                    {
                        _restore = Allocate(output.Info.WithSize(frame.Rect.Width, frame.Rect.Height));
                        using SKCanvas restoreCanvas = new(_restore);
                        paint.BlendMode = SKBlendMode.Src;
                        restoreCanvas.DrawBitmap(output, -frame.Rect.Left, -frame.Rect.Top, paint);
                    }
                    paint.BlendMode = frame.BlendOver ? SKBlendMode.SrcOver : SKBlendMode.Src;
                    canvas.DrawBitmap(pixels, frame.Rect.Left, frame.Rect.Top, paint);
                }
                finally { pixels?.Dispose(); }
            }
        }
        catch
        {
            Reset();
            throw;
        }
    }

    internal void Reset()
    {
        _last = -1;
        Dispose();
    }

    public void Dispose()
    {
        _restore?.Dispose();
        _restore = null;
    }

    private SKBitmap Decode(Frame frame, SKImageInfo output, CancellationToken token)
    {
        // The size of this temporary is bounded by the original encoded source. Rewrite only the
        // frame dimensions and translate the local frame data to ordinary PNG IDAT chunks.
        int capacity = checked(45 + _imagePropertiesSize + frame.LastData - frame.FirstData);
        using MemoryStream png = new(capacity);
        png.Write(Signature);
        Span<byte> ihdr = stackalloc byte[13];
        _source.AsSpan(16, 13).CopyTo(ihdr);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)frame.Rect.Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..], (uint)frame.Rect.Height);
        WriteChunk(png, "IHDR"u8, ihdr);
        foreach (var (offset, length) in _imageProperties) png.Write(_source, offset, length);
        for (int offset = frame.FirstData; offset < frame.LastData;)
        {
            token.ThrowIfCancellationRequested();
            int length = (int)U32(_source.AsSpan(offset));
            ReadOnlySpan<byte> type = _source.AsSpan(offset + 4, 4);
            if (frame.UsesDefault && type.SequenceEqual("IDAT"u8))
                png.Write(_source, offset, length + 12);
            else if (!frame.UsesDefault && type.SequenceEqual("fdAT"u8))
                WriteChunk(png, "IDAT"u8, _source.AsSpan(offset + 12, length - 4));
            offset += length + 12;
        }
        WriteChunk(png, "IEND"u8, []);
        png.Position = 0;
        SKBitmap? bitmap = null;
        try
        {
            using (SKManagedStream managed = new(png, disposeManagedStream: false))
            using (SKCodec codec = SKCodec.Create(managed) ?? throw Invalid())
            {
                bitmap = Allocate(output.WithSize(frame.Rect.Width, frame.Rect.Height));
                if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) throw Invalid();
            }
            SKBitmap decoded = bitmap;
            bitmap = null;
            return decoded;
        }
        finally { bitmap?.Dispose(); }
    }

    private static SKBitmap Allocate(SKImageInfo info)
    {
        SKBitmap bitmap = new(info);
        if (bitmap.GetPixels() != IntPtr.Zero) return bitmap;
        bitmap.Dispose();
        throw new InvalidDataException("Animation canvas allocation failed.");
    }

    private static void WriteChunk(MemoryStream png, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)payload.Length);
        png.Write(number);
        int start = (int)png.Position;
        png.Write(type);
        png.Write(payload);
        uint crc = PreviewPngIntegrity.Crc32(png.GetBuffer().AsSpan(start, payload.Length + 4));
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        png.Write(number);
    }
}

internal sealed class ApngFrameDataException() : IOException("Invalid APNG frame data.") { }
