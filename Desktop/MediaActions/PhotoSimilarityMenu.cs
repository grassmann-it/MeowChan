using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop.MediaActions;

/// <summary>
/// Shared menu identity, icon and original photo/video eligibility rules for "Find similar…" in the Media library
/// and the Gallery. Does not perform hashing or file I/O; runtime availability is decided by the session service.
/// </summary>
internal static class PhotoSimilarityMenu
{
    internal const string ActionId = "phash.menu.findSimilar";
    internal const string Icon = "search";

    internal static (bool Available, string? Reason) Evaluate(MediaLibraryEntry entry, bool several, bool wired)
    {
        if (entry.Presence != MediaLibraryPresence.Present) return (false, MediaMenuReasons.NotSaved);
        if (several) return (false, MediaMenuReasons.SeveralSelected);
        if (entry.Kind is not (SavedMediaKind.Image or SavedMediaKind.Video) || entry.IsPreviewOnly)
            return (false, Texts.T("phash.menu.reason.notPhoto"));
        return wired ? (true, null) : (false, MediaMenuReasons.Unavailable);
    }

    internal static (bool Available, string? Reason) Evaluate(GalleryEntry entry, bool wired)
    {
        if (entry.Kind is not (SavedMediaKind.Image or SavedMediaKind.Video) || entry.Asset.PreviewOnly || ArchivePreviewMedia.IsPreviewVariant(entry.Asset.Variant))
            return (false, Texts.T("phash.menu.reason.notPhoto"));
        return wired ? (true, null) : (false, MediaMenuReasons.Unavailable);
    }
}
