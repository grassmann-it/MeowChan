using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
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
        // The text tally and the actual results can contain the same occurrence. Probe it once per presentation.
        Dictionary<MediaLibraryEntry, string?> orientations = new();
        return (entry, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (entry.Presence != MediaLibraryPresence.Present || MediaLibraryFilterEngine.KindOf(entry) != MediaLibraryKindFilter.Image)
                return false;
            if (!orientations.TryGetValue(entry, out string? orientation))
            {
                orientation = ProbeOrientation(entry, token);
                orientations.Add(entry, orientation);
            }
            return string.Equals(orientation, wanted, StringComparison.Ordinal);
        };
    }

    // Only the background presentation calls this, after projecting the current content boundary.
    private string? ProbeOrientation(MediaLibraryEntry entry, CancellationToken token)
    {
        if (entry.Directory == null || entry.AssetId == null || entry.Sha256 == null || entry.Length == null) return "unknown";
        try
        {
            MediaAssetSnapshot manifest = OpenManifestAsync(entry.Directory, token).GetAwaiter().GetResult();
            if (MediaTileThumbnails.Matching(manifest, entry) is not { } asset) return "unknown";
            token.ThrowIfCancellationRequested();
            using Stream bytes = manifest.OpenSessionVerifiedReadAsync(asset.AssetId, _orientationVerification, token).GetAwaiter().GetResult();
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
