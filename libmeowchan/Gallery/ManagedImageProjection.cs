using MeowChan.Lifecycle;

namespace MeowChan.Gallery;

/// <summary>Metadata for filtering profile-owned images. The managed store resolves their bytes by id and revision.</summary>
internal static class ManagedImageProjection
{
    internal const string Source = "meowchan-managed";

    internal static MediaLibraryEntry Of(ManagedMediaEntry image)
    {
        string id = image.Id.ToString("N");
        return new MediaLibraryEntry(new ResourceId(Source, "images", id), string.Empty, image.Revision,
            image.ImportedAt, null, null, null, null, null, null, null, null, image.Sha256, image.OriginalLength,
            null, "original", image.DisplayName, SavedMediaKind.Image,
            MediaLibraryPresence.Present, false, false) { ManagedImageId = image.Id };
    }
}
