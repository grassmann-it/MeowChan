using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly VerifiedFileMemo _orientationVerification = new();

    private Func<MediaLibraryEntry, CancellationToken, bool>? CaptureOrientationFilter()
    {
        if (Included(MediaFilterField.Orientation) is not { Value: string wanted }) return null;
        // The text tally and the result rows can refer to the same saved asset, even through different occurrences.
        Dictionary<(string Directory, string AssetId, string Sha256, long Length), string?> orientations = new();
        RecentManifestViews manifests = new(_manifests);
        return (entry, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (entry.Presence != MediaLibraryPresence.Present || MediaLibraryFilterEngine.KindOf(entry) != MediaLibraryKindFilter.Image)
                return false;
            if (entry.Directory == null || entry.AssetId == null || entry.Sha256 == null || entry.Length is not long length)
                return wanted == "unknown";
            var assetKey = (entry.Directory, entry.AssetId, entry.Sha256, length);
            if (!orientations.TryGetValue(assetKey, out string? orientation))
            {
                // The filter engine is synchronous and runs on the background presentation's pool thread; the probe
                // itself is asynchronous, so this is its only wait.
                orientation = ProbeOrientationAsync(manifests, entry, assetKey.Directory, token).GetAwaiter().GetResult();
                orientations.Add(assetKey, orientation);
            }
            return string.Equals(orientation, wanted, StringComparison.Ordinal);
        };
    }

    // Only the background presentation calls this, after projecting the current content boundary.
    private async Task<string?> ProbeOrientationAsync(RecentManifestViews manifests, MediaLibraryEntry entry, string directory,
        CancellationToken token)
    {
        try
        {
            MediaAssetSnapshot manifest = await manifests.ReadAsync(directory, token).ConfigureAwait(false);
            if (MediaTileThumbnails.Matching(manifest, entry) is not { } asset) return "unknown";
            token.ThrowIfCancellationRequested();
            await using Stream bytes = await manifest.OpenSessionVerifiedReadAsync(asset.AssetId, _orientationVerification, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return ReadImageOrientation(bytes, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ObjectDisposedException or NotSupportedException)
        {
            return "unknown";
        }
    }

    internal static string? ReadImageOrientation(Stream bytes, CancellationToken token)
    {
        using ReaderPreviewHeaderProbe.HeaderWindowStream header = new(bytes, ReaderPreviewReservation.HeaderReadCeilingBytes);
        if (ApngAnimation.HasAnimationControl(header, token)) return null;
        using SKManagedStream managed = new(header, disposeManagedStream: false);
        using SKCodec? codec = SKCodec.Create(managed);
        if (codec == null) return "unknown";
        if (codec.EncodedFormat == SKEncodedImageFormat.Gif || codec.FrameCount > 1) return null;
        var size = ImageOrientation.DisplaySize(codec);
        if (size.Width <= 0 || size.Height <= 0) return "unknown";
        return size.Width == size.Height ? "square" : size.Width > size.Height ? "landscape" : "portrait";
    }
}
