using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using MeowChan.Desktop;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaContactSheetTests
{
    [Fact]
    public void PngPreservesTileSlotsAspectRatioAndRendersOptionalFilename()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        BooruComponentDispatcher.Run(() =>
        {
            using Bitmap wide = SolidPreview(40, 20, SKColors.Red);
            using Bitmap tall = SolidPreview(20, 40, SKColors.Blue);
            using RenderTargetBitmap sheet = MediaContactSheet.Render([wide, null, tall], null, CultureInfo.InvariantCulture);
            using RenderTargetBitmap blankCaptions = MediaContactSheet.Render([wide, null, tall], [null, null, null], CultureInfo.InvariantCulture);
            using RenderTargetBitmap withCaptions = MediaContactSheet.Render([wide, null, tall], ["alpine-light.png", null, null], CultureInfo.InvariantCulture);
            Assert.Equal(new PixelSize(344, 264), sheet.PixelSize);
            Assert.Equal(new PixelSize(344, 304), withCaptions.PixelSize);
            Assert.Equal(blankCaptions.PixelSize, withCaptions.PixelSize);

            using SKBitmap decoded = DecodePng(sheet);
            Assert.Equal(SKColors.Red, decoded.GetPixel(88, 68));
            Assert.Equal(SKColors.Blue, decoded.GetPixel(88, 196));
            // The second tile starts at x=176 and is 160 pixels wide. Sample the center of its missing mark.
            const int secondTileCenter = 256;
            SKColor tileBackground = decoded.GetPixel(secondTileCenter, 40);
            Assert.Equal(tileBackground, decoded.GetPixel(88, 20));
            Assert.NotEqual(tileBackground, decoded.GetPixel(secondTileCenter, 68));

            using SKBitmap blank = DecodePng(blankCaptions);
            using SKBitmap labeled = DecodePng(withCaptions);
            int captionPixels = 0;
            // The first caption sits directly below the 120-pixel preview in the tile at (8, 8).
            for (int y = 128; y < 148; y++)
                for (int x = 12; x < 164; x++)
                    if (labeled.GetPixel(x, y) != blank.GetPixel(x, y)) captionPixels++;
            Assert.True(captionPixels > 0, "The exported PNG did not render the requested filename.");
        });
    }

    [Fact]
    public void PublicationPreservesAnExistingFileAndCancellationLeavesNoOutput()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        BooruComponentDispatcher.Run(() =>
        {
            using RenderTargetBitmap sheet = MediaContactSheet.Render([null], null, CultureInfo.InvariantCulture);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("meowchan-contact-sheet-");
            try
            {
                string path = Path.Combine(directory.FullName, "sheet.png");
                Assert.Throws<OperationCanceledException>(() => MediaContactSheet.TrySave(sheet, path, new CancellationToken(true)));
                Assert.Empty(directory.GetFiles());
                Assert.True(MediaContactSheet.TrySave(sheet, path, CancellationToken.None));
                Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, File.ReadAllBytes(path)[..8]);

                File.WriteAllText(path, "existing file");
                Assert.False(MediaContactSheet.TrySave(sheet, path, CancellationToken.None));
                Assert.Equal("existing file", File.ReadAllText(path));
                Assert.Single(directory.GetFiles());
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public void CaptionUsesOnlyTheLeafAndDoesNotSplitLongGraphemes()
    {
        Assert.Equal("ملف.png", MediaContactSheet.FileName("C:\\private/ملف\u202E.png"));
        Assert.Null(MediaContactSheet.FileName("private/\u202E"));
        Assert.Equal(new string('x', 255), MediaContactSheet.FileName(new string('x', 255) + "e\u0301"));
    }

    [Fact]
    public void SuggestedFileNameIncludesLocalTimestampAndPngExtension()
    {
        DateTimeOffset timestamp = new(2026, 12, 6, 14, 35, 22, TimeSpan.Zero);
        string expected = "contact-sheet-" + timestamp.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".png";
        string actual = MediaContactSheet.SuggestedFileName(timestamp);
        Assert.Equal(expected, actual);
        Assert.EndsWith(".png", actual, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySaveUniqueWritesDistinctNonOverwritingPngsInSameFolder()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        BooruComponentDispatcher.Run(() =>
        {
            using RenderTargetBitmap sheet = MediaContactSheet.Render([null], null, CultureInfo.InvariantCulture);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("meowchan-contact-sheet-unique-");
            try
            {
                string path = Path.Combine(directory.FullName, "sheet.png");
                Assert.Throws<OperationCanceledException>(() => MediaContactSheet.TrySaveUnique(sheet, path, new CancellationToken(true)));
                Assert.Empty(directory.GetFiles());

                string? first = MediaContactSheet.TrySaveUnique(sheet, path, CancellationToken.None);
                Assert.Equal(Path.GetFullPath(path), first);
                byte[] pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
                Assert.Equal(pngSignature, File.ReadAllBytes(first!)[..8]);

                File.WriteAllText(first!, "first export");
                string? second = MediaContactSheet.TrySaveUnique(sheet, path, CancellationToken.None);
                Assert.Equal(Path.Combine(directory.FullName, "sheet-2.png"), second);
                Assert.NotEqual(first, second);
                Assert.Equal("first export", File.ReadAllText(first!));
                Assert.Equal(pngSignature, File.ReadAllBytes(second!)[..8]);

                string? third = MediaContactSheet.TrySaveUnique(sheet, path, CancellationToken.None);
                Assert.Equal(Path.Combine(directory.FullName, "sheet-3.png"), third);
                Assert.Equal(pngSignature, File.ReadAllBytes(third!)[..8]);
                Assert.Equal(3, directory.GetFiles().Length);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public void RenderRespectsConfigurableTileLimitAndBounds()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        BooruComponentDispatcher.Run(() =>
        {
            Bitmap?[] tiles105 = new Bitmap?[105];
            Assert.Throws<ArgumentOutOfRangeException>(() => MediaContactSheet.Render(tiles105, null, CultureInfo.InvariantCulture));
            Assert.Throws<ArgumentOutOfRangeException>(() => MediaContactSheet.Render(Array.Empty<Bitmap?>(), null, CultureInfo.InvariantCulture, maxTiles: 150));

            using RenderTargetBitmap sheet = MediaContactSheet.Render(tiles105, null, CultureInfo.InvariantCulture, maxTiles: 150);
            Assert.True(sheet.PixelSize.Width > 0 && sheet.PixelSize.Height > 0);

            Bitmap?[] tiles501 = new Bitmap?[501];
            Assert.Throws<ArgumentOutOfRangeException>(() => MediaContactSheet.Render(tiles501, null, CultureInfo.InvariantCulture, maxTiles: 600));
        });
    }

    [Fact]
    public void ContactSheetMaxTilesConfigClampsValidatesCopiesAndExports()
    {
        Config defaults = new();
        Assert.Equal(100, defaults.ContactSheetMaxTiles);
        Assert.Equal(100, Config.ContactSheetMaxTilesDefault);
        Assert.Equal(1, Config.ContactSheetMaxTilesMinimum);
        Assert.Equal(500, Config.ContactSheetMaxTilesMaximum);

        Config tooLow = new() { ContactSheetMaxTiles = 0 };
        Assert.Equal(nameof(Config.ContactSheetMaxTiles), Assert.Throws<ArgumentOutOfRangeException>(tooLow.Validate).ParamName);
        Config clampedLow = JsonSerializer.Deserialize(JsonSerializer.Serialize(tooLow, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Assert.Equal(1, clampedLow.ContactSheetMaxTiles);
        clampedLow.Validate();

        Config tooHigh = new() { ContactSheetMaxTiles = 501 };
        Assert.Equal(nameof(Config.ContactSheetMaxTiles), Assert.Throws<ArgumentOutOfRangeException>(tooHigh.Validate).ParamName);
        Config clampedHigh = JsonSerializer.Deserialize(JsonSerializer.Serialize(tooHigh, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Assert.Equal(500, clampedHigh.ContactSheetMaxTiles);
        clampedHigh.Validate();

        Config source = new() { DownloadPath = Path.GetTempPath(), ContactSheetMaxTiles = 150 };
        source.Validate();
        Config cloned = source.Clone();
        Config copied = new();
        copied.CopyFrom(source);
        Config settingsCopied = new();
        settingsCopied.CopySettingsFieldsFrom(source);
        Config exported = JsonSerializer.Deserialize(SettingsTransfer.Export(source, "1.2.0").ToJsonString(), ConfigJsonContext.Default.Config)!;
        foreach (Config candidate in new[] { cloned, copied, settingsCopied, exported })
            Assert.Equal(150, candidate.ContactSheetMaxTiles);
    }

    private static Bitmap SolidPreview(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(color);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        using Stream stream = encoded.AsStream();
        return new Bitmap(stream);
    }

    private static SKBitmap DecodePng(RenderTargetBitmap bitmap)
    {
        using MemoryStream png = new();
        bitmap.Save(png, PngBitmapEncoderOptions.Default);
        png.Position = 0;
        return SKBitmap.Decode(png);
    }
}
