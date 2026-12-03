using System.Buffers.Binary;
using System.Security.Cryptography;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ApngPlaybackTests
{
    [Theory]
    [InlineData("finite.png", 1)]
    [InlineData("separate-default.apng", -1)]
    public async Task VerifiedDecoderComposesOffsetsBlendAndDisposalAcrossLoopsAndSeeks(string name, int repetitions)
    {
        using TempDirectory temp = new();
        GalleryEntry entry = await WriteAsync(temp, name, await ReadFixtureAsync(name));
        await using GifFrameDecoder? decoder = await GifFrameDecoder.OpenApngAsync(entry, CancellationToken.None);
        Assert.NotNull(decoder);
        Assert.Equal(new GalleryImageInfo(3, 1, "APNG", StillFrame: false), decoder.Info);
        Assert.Equal(repetitions, decoder.RepetitionCount);
        Assert.Equal(new[] { 190, 270, 300, 340, 410 }, decoder.DurationsMs);

        byte[] clear = [0, 0, 0, 0], red = [0, 0, 255, 255], blue = [255, 0, 0, 255], green = [0, 255, 0, 255];
        byte[][] expected =
        [
            [.. red, .. clear, .. clear],
            [.. clear, .. blue, .. clear],
            [.. clear, 255, 128, 128, 255, .. clear],
            [.. clear, .. blue, .. green],
            [.. clear, .. clear, .. clear]
        ];
        // Remove the original after opening. Only the verified, decoder-owned bytes are used for later frames.
        using (File.Open(entry.Asset.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        File.Delete(entry.Asset.Path);
        foreach (int index in new[] { 0, 1, 2, 3, 4, 0, 3, 3, 2, 4 })
        {
            using GifDecodedFrame frame = await decoder.DecodeAsync(index, CancellationToken.None);
            Assert.Equal(expected[index], frame.Pixels.AsSpan(0, 12).ToArray());
        }
    }

    [Fact]
    public async Task ApngSuffixAloneDoesNotCreatePlaybackOrMarkAStillFrame()
    {
        using TempDirectory temp = new();
        byte[] bytes = await ReadFixtureAsync("still.apng");
        GalleryEntry entry = await WriteAsync(temp, "still.apng", bytes);
        Assert.Equal(SavedMediaKind.Image, entry.Kind);
        Assert.Null(await GifFrameDecoder.OpenApngAsync(entry, CancellationToken.None));

        using MemoryStream png = new(bytes);
        Assert.False(GalleryImageDecoder.Inspect(png, inspectApng: true).StillFrame);
    }

    [Theory]
    [InlineData("bad-crc")]
    [InlineData("sequence")]
    [InlineData("frame-limit")]
    [InlineData("canvas-limit")]
    [InlineData("outside-canvas")]
    [InlineData("missing-frame-data")]
    public async Task MalformedAndOutOfBudgetAnimationDoesNotPublishAPlayer(string condition)
    {
        using TempDirectory temp = new();
        byte[] bytes = await ReadFixtureAsync("finite.png");
        switch (condition)
        {
            case "bad-crc":
                bytes[FindChunk(bytes, "fdAT"u8) + 12] ^= 1;
                break;
            case "sequence":
                SetChunkValue(bytes, "fdAT"u8, 0, 99);
                break;
            case "frame-limit":
                SetChunkValue(bytes, "acTL"u8, 0, GifFrameDecoder.MaximumFrames + 1);
                break;
            case "canvas-limit":
                SetChunkValue(bytes, "IHDR"u8, 0, (int)GifFrameDecoder.MaximumPixels + 1);
                break;
            case "outside-canvas":
                SetChunkValue(bytes, "fcTL"u8, 12, 3);
                break;
            case "missing-frame-data":
                int data = FindChunk(bytes, "fdAT"u8);
                bytes = bytes[..(data + 12)];
                break;
        }
        GalleryEntry entry = await WriteAsync(temp, "animation.png", bytes);
        Assert.Null(await GifFrameDecoder.OpenApngAsync(entry, CancellationToken.None));
    }

    [Fact]
    public async Task ValidApngBytesCannotBypassTheOriginalHashCheck()
    {
        using TempDirectory temp = new();
        byte[] bytes = await ReadFixtureAsync("finite.png");
        GalleryEntry entry = await WriteAsync(temp, "animation.png", bytes);
        SetChunkValue(bytes, "acTL"u8, 4, 3);
        await File.WriteAllBytesAsync(entry.Asset.Path, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => GifFrameDecoder.OpenApngAsync(entry, CancellationToken.None));
    }

    [Fact]
    public void GalleryReachesFinitePlaybackAndReturnsToAStillPng() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        GalleryEntry animated = await WriteAsync(temp, "finite.png", await ReadFixtureAsync("finite.png"));
        GalleryEntry still = await WriteAsync(temp, "still.apng", await ReadFixtureAsync("still.apng"));
        await using GalleryViewer viewer = new();
        Window window = new() { Width = 840, Height = 680, Content = viewer };
        try
        {
            window.Show();
            window.Activate();
            ContextGestures.Settle(window);
            viewer.SetInteractionAvailable(true);
            await viewer.ShowAsync(animated, CancellationToken.None);
            GalleryGifPlayback player = Assert.IsType<GalleryGifPlayback>(viewer.GifPlayback);
            player.SetActive(true);
            await BooruTestSupport.WaitAsync(() => player.Evidence.Ended, "the APNG's two encoded passes");
            Assert.Equal(2, player.Evidence.CompletedPasses);
            Assert.Equal(4, player.Evidence.FrameIndex);
            Assert.Null(player.Evidence.Failure);

            await viewer.ShowAsync(still, CancellationToken.None);
            Assert.True(player.Evidence.Disposed);
            Assert.Null(viewer.GifPlayback);
            Assert.NotNull(SidePanelDesignTests.ById<Image>(viewer, "GalleryImage").Source);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void CorruptLaterFrameFallsBackToTheVerifiedDefaultImage() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        byte[] bytes = await ReadFixtureAsync("finite.png");
        SetChunkValue(bytes, "fdAT"u8, 4, 0); // Keep the frame sequence and CRC valid, break its zlib stream.
        GalleryEntry entry = await WriteAsync(temp, "animation.png", bytes);
        await using GalleryViewer viewer = new();
        Window window = new() { Width = 840, Height = 680, Content = viewer };
        try
        {
            window.Show();
            window.Activate();
            ContextGestures.Settle(window);
            viewer.SetInteractionAvailable(true);
            await viewer.ShowAsync(entry, CancellationToken.None);
            viewer.GifPlayback?.SetActive(true);
            await BooruTestSupport.WaitAsync(() => viewer.GifPlayback == null,
                "retirement of the APNG with a corrupt second frame");
            Image image = SidePanelDesignTests.ById<Image>(viewer, "GalleryImage");
            TextBlock quality = SidePanelDesignTests.ById<TextBlock>(viewer, "GalleryQuality");
            await BooruTestSupport.WaitAsync(() => image.Source != null &&
                quality.Text?.Contains(Texts.T("gallery.viewer12"), StringComparison.Ordinal) == true,
                "the verified default image and its still-frame hint");
        }
        finally { window.Close(); }
    });

    private static int FindChunk(byte[] bytes, ReadOnlySpan<byte> type)
    {
        for (int offset = 8; offset < bytes.Length;)
        {
            if (bytes.AsSpan(offset + 4, 4).SequenceEqual(type)) return offset;
            offset += 12 + BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset));
        }
        throw new ArgumentException("Missing fixture chunk.", nameof(type));
    }

    private static void SetChunkValue(byte[] bytes, ReadOnlySpan<byte> type, int payloadOffset, int value)
    {
        int position = FindChunk(bytes, type);
        int length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(position));
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(position + 8 + payloadOffset), value);
        uint crc = PreviewPngIntegrity.Crc32(bytes.AsSpan(position + 4, length + 4));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(position + 8 + length), crc);
    }

    private static async Task<GalleryEntry> WriteAsync(TempDirectory temp, string name, byte[] bytes)
    {
        string path = Path.Combine(temp.Path, name);
        await File.WriteAllBytesAsync(path, bytes);
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        MediaAssetReference asset = new(name, name, "original", name, path, bytes.Length, digest, "", name, true);
        MediaAssetSnapshot snapshot = new(temp.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
        return new(new(new("fixture", "b", "apng"), temp.Path, name), snapshot, asset, null, null, false, false);
    }

    private static Task<byte[]> ReadFixtureAsync(string name)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            string file = Path.Combine(directory.FullName, "tests", "Fixtures", "apng-playback", name);
            if (File.Exists(file)) return File.ReadAllBytesAsync(file);
        }
        throw new FileNotFoundException("APNG playback fixture was not found.", name);
    }
}
