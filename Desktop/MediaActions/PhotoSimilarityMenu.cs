using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop.MediaActions;

/// <summary>
/// Shared catalog command identity, icon and eligibility rules for "Find similar…" across all media surfaces
/// (Media library, Gallery, Reader, Archive, Tagging and Booru). Does not perform hashing or file I/O;
/// runtime availability and authorization are decided by the session service.
/// </summary>
internal static class PhotoSimilarityMenu
{
    internal const string CommandId = "media.similar.find";
    internal const string ActionId = CommandId;
    internal const string Icon = "search";

    // Single media-kind gate for perceptual similarity; expanding to videos with poster frames after
    // integrating z120-phash-video updates every surface through this helper.
    internal static bool IsSupportedKind(SavedMediaKind kind) => kind == SavedMediaKind.Image;

    internal static (bool Available, string? Reason) Evaluate(MediaLibraryEntry entry, bool several, bool wired)
    {
        if (entry.Presence != MediaLibraryPresence.Present) return (false, MediaMenuReasons.NotSaved);
        if (several) return (false, MediaMenuReasons.SeveralSelected);
        if (!IsSupportedKind(entry.Kind) || entry.IsPreviewOnly) return (false, Texts.T("phash.menu.reason.notPhoto"));
        return wired ? (true, null) : (false, MediaMenuReasons.Unavailable);
    }

    internal static (bool Available, string? Reason) Evaluate(GalleryEntry? entry, bool several, bool wired)
    {
        if (entry == null) return (false, MediaMenuReasons.NotSaved);
        if (several) return (false, MediaMenuReasons.SeveralSelected);
        if (!IsSupportedKind(entry.Kind) || entry.Asset.PreviewOnly || ArchivePreviewMedia.IsPreviewVariant(entry.Asset.Variant))
            return (false, Texts.T("phash.menu.reason.notPhoto"));
        return wired ? (true, null) : (false, MediaMenuReasons.Unavailable);
    }

    internal static (bool Available, string? Reason) Evaluate(GalleryEntry entry, bool wired) =>
        Evaluate(entry, several: false, wired);
}
