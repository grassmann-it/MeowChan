using MeowChan.Desktop;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

public sealed class PhotoHashDecoderTests
{
    [Fact]
    public async Task GrayPngMatchesTheV1ReferenceAndTransparentPixelsAreWhite()
    {
        byte[] reference = Png((x, y) => Gray((13 * x * x + 17 * y + 3 * x * y + 51) & 255));
        Assert.Equal(0x3CE05615CB98E5E3UL, await DecodeAsync(reference));
        byte[] transparent = Png((x, y) => x < 16 ? SKColors.Transparent : Gray((x * y) & 255));
        byte[] white = Png((x, y) => x < 16 ? SKColors.White : Gray((x * y) & 255));
        ulong? expected = await DecodeAsync(white);
        Assert.NotNull(expected);
        Assert.Equal(expected, await DecodeAsync(transparent));
    }

    [Fact]
    public async Task ExifChangesTheHashOfTheSameStoredJpegAndDecodeRespectsLimits()
    {
        byte[] upright = ExifOrientationTests.Jpeg(1);
        byte[] rotated = ExifOrientationTests.Jpeg(6);
        ulong? first = await DecodeAsync(upright);
        ulong? second = await DecodeAsync(rotated);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
        Assert.Null(await DecodeAsync(upright, maxPixels: 2000));
        Assert.Null(await DecodeAsync(upright, maxBytes: 4096));
    }

    [Fact]
    public async Task RejectsApngBeforePixelAdmission()
    {
        byte[] png = Png((_, _) => SKColors.Black);
        // The animation probe parses chunk framing, not frame pixels.
        byte[] control = [0, 0, 0, 8, (byte)'a', (byte)'c', (byte)'T', (byte)'L', 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] apng = [.. png.AsSpan(0, 33), .. control, .. png.AsSpan(33)];
        PhotoHashDecodeResult result = await DecodeWithReasonAsync(apng);
        Assert.Null(result.Hash);
        Assert.Equal("apng", result.SkipReason);
    }

    [Fact]
    public async Task DecodeWithReasonReportsSkipCausesWithoutThrowing()
    {
        byte[] gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        PhotoHashDecodeResult gifResult = await DecodeWithReasonAsync(gif);
        Assert.Null(gifResult.Hash);
        Assert.Equal("gif", gifResult.SkipReason);

        byte[] upright = ExifOrientationTests.Jpeg(1);
        PhotoHashDecodeResult pixelsResult = await DecodeWithReasonAsync(upright, maxPixels: 2000);
        Assert.Null(pixelsResult.Hash);
        Assert.NotNull(pixelsResult.SkipReason);
        Assert.StartsWith("megapixels-limit(", pixelsResult.SkipReason, StringComparison.Ordinal);

        PhotoHashDecodeResult bytesResult = await DecodeWithReasonAsync(upright, maxBytes: 4096);
        Assert.Null(bytesResult.Hash);
        Assert.NotNull(bytesResult.SkipReason);
        Assert.StartsWith("decode-buffer-limit(", bytesResult.SkipReason, StringComparison.Ordinal);

        PhotoHashDecodeResult garbageResult = await DecodeWithReasonAsync("not an image"u8.ToArray());
        Assert.Null(garbageResult.Hash);
        Assert.Equal("unsupported-codec", garbageResult.SkipReason);
    }

    private static SKColor Gray(int value) => new((byte)value, (byte)value, (byte)value);

    private static byte[] Png(Func<int, int, SKColor> color)
    {
        using SKBitmap bitmap = new(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++) bitmap.SetPixel(x, y, color(x, y));
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static async Task<ulong?> DecodeAsync(byte[] bytes, long maxPixels = 24_000_000, long maxBytes = 32 * 1048576) =>
        (await DecodeWithReasonAsync(bytes, maxPixels, maxBytes)).Hash;

    private static async Task<PhotoHashDecodeResult> DecodeWithReasonAsync(byte[] bytes, long maxPixels = 24_000_000, long maxBytes = 32 * 1048576)
    {
        using MemoryStream stream = new(bytes);
        using BudgetedMediaReadStream budgeted = new(stream, (_, _) => Task.CompletedTask, CancellationToken.None, nativeCallbacks: true);
        var local = new PixelDecodeAdmission(maxBytes);
        return await PhotoHashDecoder.DecodeWithReasonAsync(budgeted, maxPixels, maxBytes,
            (reservedBytes, token) => local.AcquireAsync(reservedBytes, token), CancellationToken.None);
    }
}
