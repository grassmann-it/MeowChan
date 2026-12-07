using System;
using System.Linq;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

internal sealed record PreviewMemorySnapshot(
    PreviewPixelBudget.Usage[] Owners,
    long UniquePreviewBytes,
    (int Entries, long Active, long Warm, long EvictedActive, int Leases) Thumbnails,
    (int Entries, long Active, long Warm, long EvictedActive, int Leases) InspectorPosters,
    (int Entries, long Active, long Warm, long EvictedActive, int Leases) Gallery,
    long DecodeBytes, long OriginalInputBytes, long PosterInputBytes, long PosterDecodeBytes, long PosterNativeBufferBytes,
    (int Waiting, int InFlight) BooruDecodes)
{
    internal static PreviewMemorySnapshot Capture() => new(
        Enum.GetValues<PreviewOwner>().Select(PreviewPixelBudget.Shared.Snapshot).ToArray(),
        PreviewPixelBudget.Shared.PreviewBytes,
        MediaTileThumbnails.Cache.Usage, InspectorVideoPosters.Cache.Usage, GalleryImageCache.Shared.Usage,
        PixelDecodeAdmission.Shared.BytesInUse, GalleryImageDecoder.BackgroundOriginals.BytesInUse,
        VideoPosterCache.PreviewInputs.BytesInUse, VideoPosterDecoder.DecodeBytes, VideoPosterDecoder.NativeBufferBytes, BooruPreviewWork.Usage);
}
