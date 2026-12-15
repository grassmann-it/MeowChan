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

    internal string FormatLogLine(long uptimeSeconds, long booruCachedBodyBytes)
    {
        string owners = string.Join(' ', Owners.Select(owner => FormattableString.Invariant(
            $"owner_{owner.Owner}={owner.Bitmaps},{owner.PreviewBytes},{owner.PrimaryBytes},{owner.DirectBytes},{owner.Leases}")));
        return FormattableString.Invariant($"PERF_PREVIEW v=1 uptime_s={uptimeSeconds} unique_preview_bytes={UniquePreviewBytes}")
            + $" thumbnails={FormatCache(Thumbnails)} inspector_posters={FormatCache(InspectorPosters)} gallery={FormatCache(Gallery)}"
            + FormattableString.Invariant($" decode_bytes={DecodeBytes} original_input_bytes={OriginalInputBytes} poster_input_bytes={PosterInputBytes}")
            + FormattableString.Invariant($" native_decode_bytes={PosterDecodeBytes} native_buffer_bytes={PosterNativeBufferBytes}")
            + FormattableString.Invariant($" booru_cached_body_bytes={booruCachedBodyBytes} booru_waiting={BooruDecodes.Waiting} booru_decoding={BooruDecodes.InFlight} ")
            + owners;
    }

    private static string FormatCache((int Entries, long Active, long Warm, long EvictedActive, int Leases) cache) =>
        FormattableString.Invariant($"{cache.Entries},{cache.Active},{cache.Warm},{cache.EvictedActive},{cache.Leases}");
}
