using System;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>
/// BD-07: how bottom dock tab content loads its previews. Thumbnails of rows and strip tiles run through the existing
/// decode queue (shared preview cache, shared inflight decodes and the page's <see cref="ThumbnailDecodeGate"/>), are
/// cancelled when their row is recycled or the tab is switched, and visible entries are served before speculative work.
/// Only the open post is decoded large; every other entry stays at thumbnail size ("groß dekodiert wird nur der
/// offene Post").
/// </summary>
internal static class BottomDockThumbnails
{
    /// <summary>Visible previews wait in the image queue; speculative work runs only when nothing visible waits.</summary>
    internal static ThumbnailDecodePriority Priority(bool visible) =>
        visible ? ThumbnailDecodePriority.Image : ThumbnailDecodePriority.Prefetch;

    /// <summary>Groß dekodiert wird nur der offene Post.</summary>
    internal static bool AllowsLargeDecode(bool isOpenPost) => isOpenPost;

    /// <summary>
    /// Loads one preview through the existing decode queue. <paramref name="decode"/> receives whether this entry may
    /// decode large and the shared decode's token (cancelled when the last waiting view leaves) and must use that
    /// token; a cancelled load never publishes. Without a key nothing is shared or kept.
    /// </summary>
    internal static Task<T?> LoadAsync<T>(MediaThumbnailCache<T> cache, ThumbnailInflight<T> inflight,
        ThumbnailDecodeGate? gate, bool visible, bool isOpenPost, string? key,
        Func<bool, CancellationToken, Task<T?>> decode, CancellationToken token) where T : class, IDisposable
    {
        ArgumentNullException.ThrowIfNull(decode);
        return MediaTileThumbnails.KeepGatedAsync(cache, inflight, gate, Priority(visible), key,
            decodeToken => decode(AllowsLargeDecode(isOpenPost), decodeToken), token);
    }
}
