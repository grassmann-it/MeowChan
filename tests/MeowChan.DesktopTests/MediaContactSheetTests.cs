using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using MeowChan.Desktop;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaContactSheetTests
{
    [Fact]
    public void PngPreservesTileSlotsAspectRatioAndOptionalCaptionSpace()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        BooruComponentDispatcher.Run(() =>
        {
            using Bitmap wide = SolidPreview(40, 20, SKColors.Red);
            using Bitmap tall = SolidPreview(20, 40, SKColors.Blue);
            using RenderTargetBitmap sheet = MediaContactSheet.Render([wide, null, tall], null, CultureInfo.InvariantCulture);
            using RenderTargetBitmap withCaptions = MediaContactSheet.Render([wide, null, tall], [null, null, null], CultureInfo.InvariantCulture);
            Assert.Equal(new PixelSize(344, 264), sheet.PixelSize);
            Assert.Equal(new PixelSize(344, 304), withCaptions.PixelSize);

            using MemoryStream png = new();
            sheet.Save(png, PngBitmapEncoderOptions.Default);
            png.Position = 0;
            using SKBitmap decoded = SKBitmap.Decode(png);
            Assert.Equal(SKColors.Red, decoded.GetPixel(88, 68));
            Assert.Equal(SKColors.Blue, decoded.GetPixel(88, 196));
            // The second tile starts at x=176 and is 160 pixels wide. Sample the center of its missing mark.
            const int secondTileCenter = 256;
            SKColor tileBackground = decoded.GetPixel(secondTileCenter, 40);
            Assert.Equal(tileBackground, decoded.GetPixel(88, 20));
            Assert.NotEqual(tileBackground, decoded.GetPixel(secondTileCenter, 68));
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

    private static Bitmap SolidPreview(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(color);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        using Stream stream = encoded.AsStream();
        return new Bitmap(stream);
    }
}
