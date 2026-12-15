using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading;
using MeowChan.Transfer;

namespace MeowChan.Storage;

/// <summary>One gzip member containing the complete BMP, including its original header and row padding.</summary>
internal static class ManagedMediaBmpCodec
{
    internal const int MaximumOriginalBytes = 32 * 1024 * 1024;
    private const int MinimumOriginalBytes = 58; // 54-byte header and one 4-byte raster row.
    private const int ChunkBytes = 64 * 1024;

    internal static bool Supports(ReadOnlySpan<byte> original)
    {
        // The original import codec's format contract: an exact 24-bit BI_RGB BITMAPINFOHEADER.
        if (original.Length is < MinimumOriginalBytes or > MaximumOriginalBytes
            || !original[..2].SequenceEqual("BM"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(original[2..]) != original.Length
            || BinaryPrimitives.ReadUInt32LittleEndian(original[6..]) != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(original[10..]) != 54
            || BinaryPrimitives.ReadUInt32LittleEndian(original[14..]) != 40
            || BinaryPrimitives.ReadUInt16LittleEndian(original[26..]) != 1
            || BinaryPrimitives.ReadUInt16LittleEndian(original[28..]) != 24
            || BinaryPrimitives.ReadUInt32LittleEndian(original[30..]) != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(original[46..]) != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(original[50..]) != 0)
            return false;

        int width = BinaryPrimitives.ReadInt32LittleEndian(original[18..]);
        int signedHeight = BinaryPrimitives.ReadInt32LittleEndian(original[22..]);
        const int maximumEdge = 16_383;
        if (width is <= 0 or > maximumEdge || signedHeight is 0 or < -maximumEdge or > maximumEdge)
            return false;
        int height = Math.Abs(signedHeight);
        if ((long)width * height > 10_000_000) return false;
        int stride = (width * 3 + 3) & ~3;
        int rasterBytes = stride * height;
        uint declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(original[34..]);
        return original.Length == 54 + rasterBytes && (declaredSize == 0 || declaredSize == rasterBytes);
    }

    // Logical preview threshold from reversible import compression. The store measures its physical file separately.
    internal static bool MeetsSavings(long originalBytes, long storedBytes, long metadataBytes) =>
        originalBytes is >= MinimumOriginalBytes and <= MaximumOriginalBytes
        && storedBytes > 0 && storedBytes <= originalBytes
        && metadataBytes >= 0 && metadataBytes <= originalBytes
        && (storedBytes + metadataBytes) * 100 <= originalBytes * 95;

    internal static byte[] Encode(byte[] original, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Supports(original)) throw new InvalidDataException("A complete supported 24-bit BMP is required.");
        using MemoryStream payload = new();
        using (GZipStream gzip = new(payload, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            for (int offset = 0; offset < original.Length; offset += ChunkBytes)
            {
                token.ThrowIfCancellationRequested();
                gzip.Write(original.AsSpan(offset, Math.Min(ChunkBytes, original.Length - offset)));
            }
        }
        byte[] stored = payload.ToArray();
        if (!original.AsSpan().SequenceEqual(Decode(stored, original.Length, token)))
            throw new InvalidDataException("The compressed archive image did not reproduce the original BMP.");
        token.ThrowIfCancellationRequested();
        return stored;
    }

    internal static byte[] Decode(byte[] stored, int expectedLength, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Accept an encoder's slightly larger high-entropy candidate for round-trip verification.
        if (expectedLength is < MinimumOriginalBytes or > MaximumOriginalBytes
            || stored.Length < 18 || stored.Length > expectedLength + ChunkBytes
            || stored[0] != 0x1f || stored[1] != 0x8b || stored[2] != 8 || stored[3] != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(stored.AsSpan(stored.Length - 4)) != expectedLength)
            throw new InvalidDataException("Invalid compressed BMP header, length, or trailer.");
        using MemoryStream payload = new(stored, writable: false);
        using GZipStream gzip = new(payload, CompressionMode.Decompress);
        byte[] original = new byte[expectedLength];
        TransferCrc32 crc = new();
        for (int offset = 0; offset < original.Length; offset += ChunkBytes)
        {
            token.ThrowIfCancellationRequested();
            Span<byte> chunk = original.AsSpan(offset, Math.Min(ChunkBytes, original.Length - offset));
            gzip.ReadExactly(chunk);
            crc.Add(chunk);
        }
        if (gzip.ReadByte() != -1 || crc.Value != BinaryPrimitives.ReadUInt32LittleEndian(stored.AsSpan(stored.Length - 8))
            || !Supports(original))
            throw new InvalidDataException("The compressed BMP does not match the recorded payload.");
        token.ThrowIfCancellationRequested();
        return original;
    }
}
