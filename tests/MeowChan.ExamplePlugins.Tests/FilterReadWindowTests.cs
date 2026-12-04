using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MeowChan.PluginSdk;

namespace MeowChan.ExamplePlugins.Tests;

/// <summary>
/// P-077: sequential container scans read ahead in bounded windows instead of
/// issuing one host call per sub-block length byte, while every transferred byte,
/// the exact end of the asset and access revocation between host calls still count.
/// </summary>
public sealed class FilterReadWindowTests
{
    private const int Window = 16 * 1024;

    [Fact]
    public async Task SequentialGifScanNeedsAtMostOneHostReadPerReadAheadWindow()
    {
        byte[] gif = Gif(frames: 20, subBlocksPerFrame: 40);
        Reader reader = new(gif);
        ImageFilterResult result = await Evaluate(reader, "gif", "animated");
        Assert.Equal(ImageFilterOutcome.Match, result.Outcome);

        // Two exact header reads identify the format; the animation scan then needs
        // one window per 16 KiB, allowing for a window restarted below a block header.
        int windows = (gif.Length + Window - 256 - 1) / (Window - 256);
        Assert.InRange(reader.Reads.Count, windows, 2 + windows);
        Assert.All(reader.Reads, read => Assert.InRange(read.Count, 1, SdkLimits.MaximumImageChunkBytes));
        Assert.True(reader.Reads.Sum(read => (long)read.Count) <= gif.Length + 25L + reader.Reads.Count * 256L);
        // Previously every sub-block cost a separate one-byte read (800 here).
        Assert.True(reader.Reads.Count < 20 * 40 / 10);
        Assert.True(reader.EndReported);
    }

    [Fact]
    public async Task FormatOnlyGifScanStillReadsOnlyTheHeader()
    {
        byte[] gif = Gif(frames: 20, subBlocksPerFrame: 40);
        Reader reader = new(gif);
        Assert.Equal(ImageFilterOutcome.Match, (await Evaluate(reader, "gif", "any")).Outcome);
        Assert.True(reader.Reads.Sum(read => read.Count) < 32);
    }

    [Fact]
    public async Task SubBlockLengthBeyondTheAssetIsAnInvalidContainer()
    {
        // The final 255-byte sub-block then claims more bytes than remain.
        byte[] truncated = Gif(frames: 2, subBlocksPerFrame: 3)[..^200];
        ImageFilterResult result = await Evaluate(new Reader(truncated), "gif", "static");
        Assert.Equal(ImageFilterOutcome.Error, result.Outcome);
        Assert.Equal("invalid_container", result.ReasonCode);
    }

    [Fact]
    public async Task AHostWindowEndingBeforeTheReportedEndIsRejected()
    {
        byte[] gif = Gif(frames: 20, subBlocksPerFrame: 40);
        Reader early = new(gif) { ClaimEndAfterRead = 3 };
        Assert.Equal("invalid_container", (await Evaluate(early, "gif", "animated")).ReasonCode);
        Reader shortWindow = new(gif) { ShortenRead = 3 };
        Assert.Equal("invalid_container", (await Evaluate(shortWindow, "gif", "animated")).ReasonCode);
    }

    [Fact]
    public async Task RevokedAccessBetweenWindowsCannotProduceADecision()
    {
        byte[] gif = Gif(frames: 20, subBlocksPerFrame: 40);
        Reader reader = new(gif) { RevokeAfterReads = 3 };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Evaluate(reader, "gif", "animated"));
        Assert.Equal(3, reader.Reads.Count);
    }

    [Fact]
    public async Task PngAnimationScanSkipsLargeImageDataByOffset()
    {
        byte[] png = Png(new byte[200 * 1024]);
        Reader reader = new(png);
        Assert.Equal(ImageFilterOutcome.Match, (await Evaluate(reader, "png", "static")).Outcome);
        Assert.True(reader.Reads.Sum(read => read.Count) < 256, "IDAT payload must not be transferred.");
        Assert.DoesNotContain(reader.Reads, read => read.Offset > 41 + 8 && read.Offset < png.Length - 12);
    }

    [Fact]
    public async Task JpegMarkerScanReadsSegmentsInWindowsAndSkipsLargeSegments()
    {
        List<byte> jpeg = [255, 216];
        for (int index = 0; index < 30; index++) jpeg.AddRange(new byte[] { 255, 254, 0, 4, 1, 2 }); // Small COM segments.
        jpeg.AddRange(new byte[] { 255, 225, 40000 >> 8, 40000 & 255 }); // Large APP1, skipped by length.
        jpeg.AddRange(new byte[40000 - 2]);
        jpeg.AddRange(new byte[] { 255, 192, 0, 11, 8, 0, 1, 0, 1, 1, 1, 17, 0, 255, 217 });
        byte[] bytes = jpeg.ToArray();
        Reader reader = new(bytes);
        Assert.Equal(ImageFilterOutcome.Match, (await Evaluate(reader, "jpeg", "any")).Outcome);
        // Previously about 90 one- and two-byte reads; now the signature, one window
        // for the small segments and one after the skipped application segment.
        Assert.InRange(reader.Reads.Count, 2, 4);
        Assert.True(reader.Reads.Sum(read => (long)read.Count) < 3 * 4096 + 64);
    }

    private static Task<ImageFilterResult> Evaluate(Reader reader, string format, string animation) =>
        new AnimationFormatFilter().EvaluateAsync(new ImageFilterRequest(AnimationFormatFilter.FilterKey,
            new(new(new("fixture", "b", "1"), "m"), "1", 0, new Uri("https://fixture.invalid/x.bin"), "x.bin", "application/octet-stream"),
            "input", "media", "asset", reader.Data.Length, Convert.ToHexString(SHA256.HashData(reader.Data)), "rule",
            new("1", [new("format", SettingKind.Enum, Text: format), new("animation", SettingKind.Enum, Text: animation)]), "build", "config", "grant"),
            new PluginCallContext(new("1", new("1", []), new Dictionary<string, SettingsSnapshot>()), new NoServices(), reader, new NoServices(), new NoServices()));

    private sealed class Reader(byte[] data) : IImageAssetReader
    {
        public byte[] Data { get; } = data;
        public List<(long Offset, int Count)> Reads { get; } = [];
        public bool EndReported { get; private set; }
        public int RevokeAfterReads { get; init; } = int.MaxValue;
        public int ClaimEndAfterRead { get; init; } = int.MaxValue;
        public int ShortenRead { get; init; } = int.MaxValue;

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, CancellationToken cancellationToken = default)
        {
            Assert.Equal("asset", assetToken);
            Assert.InRange(count, 1, SdkLimits.MaximumImageChunkBytes);
            Assert.InRange(offset, 0, Data.Length - count);
            // The host checks the current grant before releasing each chunk.
            if (Reads.Count >= RevokeAfterReads) throw new UnauthorizedAccessException("Grant revoked.");
            Reads.Add((offset, count));
            bool end = offset + count == Data.Length;
            EndReported |= end;
            int length = Reads.Count == ShortenRead ? count - 1 : count;
            return Task.FromResult(new ImageAssetChunk(offset, Data.AsSpan((int)offset, length).ToArray(), end || Reads.Count == ClaimEndAfterRead));
        }
    }

    private sealed class NoServices : IHostHttp, IPluginResources, IPluginLog
    {
        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default) => throw new InvalidOperationException("No network access.");
        public string? ResolvePath(string logicalName) => throw new InvalidOperationException("No resources.");
        public void Write(PluginLogLevel level, string message) => throw new InvalidOperationException("No content logging.");
    }

    private static byte[] Gif(int frames, int subBlocksPerFrame)
    {
        List<byte> bytes = [.. Encoding.ASCII.GetBytes("GIF89a"), 1, 0, 1, 0, 128, 0, 0, 0, 0, 0, 255, 255, 255];
        for (int frame = 0; frame < frames; frame++)
        {
            bytes.AddRange(new byte[] { 33, 249, 4, 0, 10, 0, 0, 0 }); // Graphic control.
            bytes.AddRange(new byte[] { 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2 });
            for (int block = 0; block < subBlocksPerFrame; block++)
            {
                bytes.Add(255);
                bytes.AddRange(Enumerable.Repeat((byte)(block + frame), 255));
            }
            bytes.Add(0);
        }
        bytes.Add(59);
        return bytes.ToArray();
    }

    private static byte[] Png(byte[] imageData)
    {
        List<byte> bytes = [137, 80, 78, 71, 13, 10, 26, 10];
        bytes.AddRange(Chunk("IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0]));
        bytes.AddRange(Chunk("IDAT", imageData));
        bytes.AddRange(Chunk("IEND", []));
        return bytes.ToArray();
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] bytes = new byte[data.Length + 12];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)data.Length); Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4); data.CopyTo(bytes, 8);
        uint crc = uint.MaxValue;
        foreach (byte value in bytes.AsSpan(4, data.Length + 4))
        {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = crc >> 1 ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        }
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(bytes.Length - 4), ~crc); return bytes;
    }
}
