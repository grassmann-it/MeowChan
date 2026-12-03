using System.Buffers.Binary;
using System.Security.Cryptography;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class ManagedMediaBmpCodecTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompressedBlobRetainsRasterOrderHeaderAndNonzeroRowPadding(bool topDown)
    {
        byte[] bmp = Bmp(topDown);
        Assert.True(ManagedMediaBmpCodec.Supports(bmp));
        byte[] stored = ManagedMediaBmpCodec.Encode(bmp, default);
        Assert.True(ManagedMediaBmpCodec.MeetsSavings(bmp.Length, stored.Length, 64));
        Assert.Equal(bmp, ManagedMediaBmpCodec.Decode(stored, bmp.Length, default));
    }

    [Fact]
    public void HighEntropyRasterFailsTheLogicalSavingsThreshold()
    {
        byte[] bmp = Bmp(random: true);
        byte[] stored = ManagedMediaBmpCodec.Encode(bmp, default);
        Assert.False(ManagedMediaBmpCodec.MeetsSavings(bmp.Length, stored.Length, 0));
    }

    [Fact]
    public void MultiChunkPublishedResearchVectorReproducesItsKnownOriginalDigest()
    {
        // The measured 513 × 384 gradient, bottom-up BGR with one zero padding byte per row.
        const int width = 513, height = 384;
        const int stride = (width * 3 + 3) & ~3;
        byte[] bmp = Header(width, height, stride, topDown: false);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = 54 + (height - 1 - y) * stride + x * 3;
            bmp[index] = (byte)(255 * (x + y) / (width + height - 2));
            bmp[index + 1] = (byte)(255 * y / (height - 1));
            bmp[index + 2] = (byte)(255 * x / (width - 1));
        }
        byte[] stored = ManagedMediaBmpCodec.Encode(bmp, default);
        byte[] restored = ManagedMediaBmpCodec.Decode(stored, bmp.Length, default);
        Assert.True(ManagedMediaBmpCodec.MeetsSavings(bmp.Length, stored.Length, 64));
        Assert.Equal("0a20a8cff6f9ece31934f8c0f5d4150c7a3f0916defa3cc1ef9c614779fe2bf5",
            Convert.ToHexStringLower(SHA256.HashData(restored)));
    }

    [Theory]
    [InlineData(0, 0x464947)]
    [InlineData(2, 0)]
    [InlineData(10, 128)]
    [InlineData(14, 124)]
    [InlineData(18, int.MaxValue)]
    [InlineData(22, int.MinValue)]
    [InlineData(26, 0x200001)]
    [InlineData(30, 1)]
    [InlineData(34, 1)]
    [InlineData(46, 1)]
    public void RejectsUnsupportedOrInconsistentBmp(int offset, int replacement)
    {
        byte[] bmp = Bmp();
        Put(bmp, offset, replacement);
        Assert.False(ManagedMediaBmpCodec.Supports(bmp));
        Assert.Throws<InvalidDataException>(() => ManagedMediaBmpCodec.Encode(bmp, default));
    }

    [Fact]
    public void ChecksExpandedLengthTrailerAndCancellation()
    {
        byte[] bmp = Bmp();
        byte[] stored = ManagedMediaBmpCodec.Encode(bmp, default);
        Assert.Throws<InvalidDataException>(() => ManagedMediaBmpCodec.Decode(stored, int.MaxValue, default));
        Assert.Throws<InvalidDataException>(() => ManagedMediaBmpCodec.Decode(stored, bmp.Length - 1, default));
        Assert.Throws<InvalidDataException>(() => ManagedMediaBmpCodec.Decode(stored[..^1], bmp.Length, default));
        Assert.Throws<OperationCanceledException>(() => ManagedMediaBmpCodec.Encode(bmp, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => ManagedMediaBmpCodec.Decode(stored, bmp.Length, new CancellationToken(true)));
        stored[^8] ^= 0x80; // Corrupted gzip CRC.
        Assert.Throws<InvalidDataException>(() => ManagedMediaBmpCodec.Decode(stored, bmp.Length, default));
    }

    [Fact]
    public void ChargesActualStoredBytesPlusIncrementalMetadataAtTheFivePercentBoundary()
    {
        Assert.True(ManagedMediaBmpCodec.MeetsSavings(1000, 940, 10));
        Assert.False(ManagedMediaBmpCodec.MeetsSavings(1000, 940, 11));
        Assert.False(ManagedMediaBmpCodec.MeetsSavings(1000, 940, long.MaxValue));
        Assert.False(ManagedMediaBmpCodec.MeetsSavings(1000, 0, 10));
    }

    // Same 24-bit generated fixture as ImportBmpCodecTests in the reversible BMP import prototype.
    internal static byte[] Bmp(bool topDown = false, bool random = false)
    {
        const int width = 129, height = 145;
        const int stride = (width * 3 + 3) & ~3;
        byte[] bytes = Header(width, height, stride, topDown);
        Put(bytes, 38, 3780);
        Put(bytes, 42, 945);
        if (random)
        {
            new Random(2178).NextBytes(bytes.AsSpan(54));
            return bytes;
        }
        for (int y = 0; y < height; y++)
        {
            int row = 54 + (topDown ? y : height - 1 - y) * stride;
            for (int x = 0; x < width; x++)
            {
                bytes[row + 3 * x] = (byte)((x + y) / 8 * 7);
                bytes[row + 3 * x + 1] = (byte)(y / 5 * 9);
                bytes[row + 3 * x + 2] = (byte)(x / 8 * 19);
            }
            bytes[row + stride - 1] = (byte)y;
        }
        return bytes;
    }

    private static byte[] Header(int width, int height, int stride, bool topDown)
    {
        byte[] bytes = new byte[54 + stride * height];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        Put(bytes, 2, bytes.Length);
        Put(bytes, 10, 54);
        Put(bytes, 14, 40);
        Put(bytes, 18, width);
        Put(bytes, 22, topDown ? -height : height);
        bytes[26] = 1;
        bytes[28] = 24;
        Put(bytes, 34, stride * height);
        return bytes;
    }

    private static void Put(byte[] bytes, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
}
