using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using MeowChan.Diagnostics;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal readonly record struct ReaderHoverVideoInfo(uint Width, uint Height, long DurationMs)
{
    internal long SourcePixels => (long)Width * Height;
    internal long PlaybackBytes => 7L * ReaderHoverVideoFrames.PlaybackWidth * ReaderHoverVideoFrames.PlaybackHeight * 4
        + SourcePixels * VideoPosterDecoder.EstimatedNativeBytesPerPixel;
}

internal static class ReaderHoverVideoFrames
{
    internal const int PlaybackWidth = 640, PlaybackHeight = 480;
    internal const ulong MaximumSequenceSourcePixels = 16_000_000;
    internal const string DecoderThreadsOption = ":avcodec-threads=2";
    internal static async Task<ReaderHoverVideoInfo> ReadInfoAsync(GalleryEntry entry, CancellationToken token)
    {
        using var measure = PerformanceDiagnostics.Measure("reader.hover.video-info", asset: entry.Asset.AssetId);
        using IDisposable? lease = await VideoPosterCache.ReservePreviewInputAsync(prioritized: false, speculative: true, token).ConfigureAwait(false);
        if (lease == null) return default;
        SemaphoreSlim gate = VideoPosterCache.NativeDecodeGate;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (VideoPosterCache.TryGetInfo(entry.Asset, out var stored)) return stored;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            Stream stream = await entry.Manifest.OpenSessionVerifiedReadAsync(entry.Asset.AssetId,
                MediaTileThumbnails.Verified, token).ConfigureAwait(false);
            deadline.CancelAfter(VideoScrubPreviewOptions.DecodeTimeoutDefault);
            // The decoder keeps the stream if native cleanup cannot prove that callbacks returned.
            ReaderHoverVideoInfo info = await VideoPosterDecoder.ReadPreviewInfoAsync(stream, entry.Asset.Path, deadline.Token).ConfigureAwait(false);
            await VerifyAsync(entry, token).ConfigureAwait(false);
            VideoPosterCache.RememberInfo(entry.Asset, info);
            return info;
        }
        finally { gate.Release(); }
    }

    internal static async Task<Bitmap?> ReadFrameAsync(VideoScrubPreviewCache cache, GalleryEntry entry,
        long positionMs, VideoDecodeContext? context, CancellationToken token, bool generate = true, long sourcePixels = 0)
    {
        byte[]? png = await ReadFramePngAsync(cache, entry, positionMs, context, token, generate, sourcePixels).ConfigureAwait(false);
        if (png == null) return null;
        using IDisposable pixelLease = await PixelDecodeAdmission.Shared.AcquireAsync(
            2L * VideoScrubPreviewOptions.ThumbnailMaximumWidth * VideoScrubPreviewOptions.ThumbnailMaximumHeight * 4, token).ConfigureAwait(false);
        using MemoryStream data = new(png, writable: false);
        return new Bitmap(data);
    }

    internal static async Task<byte[]?> ReadFramePngAsync(VideoScrubPreviewCache cache, GalleryEntry entry,
        long positionMs, VideoDecodeContext? context, CancellationToken token, bool generate = true, long sourcePixels = 0)
    {
        if (entry.Asset.Length > Config.MediaDecoderOptions.Current.VideoBytes) return null;
        VideoScrubFrameKey key = VideoScrubFrameKey.ForKeyframe(entry.Asset, positionMs);
        await VerifyAsync(entry, token).ConfigureAwait(false);
        byte[]? png = await cache.ReadAsync(key, token).ConfigureAwait(false);
        if (png == null)
        {
            if (!generate) return null;
            SemaphoreSlim gate = cache.DecodeGate;
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // A concurrent session may have populated the cache while we waited.
                png = await cache.ReadAsync(key, token).ConfigureAwait(false);
                if (png == null)
                {
                    using var measure = PerformanceDiagnostics.Measure("reader.hover.keyframe", asset: entry.Asset.AssetId);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    TimeSpan start = TimeSpan.FromMilliseconds(positionMs);
                    Stream video = await entry.Manifest.OpenSessionVerifiedReadAsync(entry.Asset.AssetId,
                        MediaTileThumbnails.Verified, token).ConfigureAwait(false);
                    deadline.CancelAfter(cache.Options.DecodeTimeout);
                    Task<byte[]> decoding;
                    try
                    {
                        decoding = cache.Decoder.DecodeKeyframeAsync(video, start,
                            VideoScrubPreviewOptions.ThumbnailMaximumWidth, VideoScrubPreviewOptions.ThumbnailMaximumHeight,
                            deadline.Token, context, entry.Asset.Path, sourcePixels);
                    }
                    catch
                    {
                        await video.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }
                    // The decoder owns the verified handle. Await its actual release even on cancellation.
                    png = await decoding.ConfigureAwait(false);
                    deadline.Token.ThrowIfCancellationRequested();
                    if (!VideoScrubPreviewCache.Valid(png)) return null;
                    await VerifyAsync(entry, token).ConfigureAwait(false);
                    try { await cache.StoreAsync(key, png, token).ConfigureAwait(false); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Serilog.Log.Debug(error, "Could not cache a reader hover frame.");
                    }
                }
            }
            finally { gate.Release(); }
        }

        await VerifyAsync(entry, token).ConfigureAwait(false);
        return png;
    }

    private static async Task VerifyAsync(GalleryEntry entry, CancellationToken token)
    {
        await using Stream video = await entry.Manifest.OpenSessionVerifiedReadAsync(entry.Asset.AssetId,
            MediaTileThumbnails.Verified, token).ConfigureAwait(false);
    }
}
