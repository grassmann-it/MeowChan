namespace MeowChan.Gallery;

/// <summary>An exact local occurrence, not just a byte key. Several occurrences can share a hash.</summary>
internal readonly record struct PhotoHashOccurrence(ResourceId Thread, string? Directory, string? AssetId, string? Sha,
    long? Length, string? Post, int? Position, string? Revision)
{
    internal static PhotoHashOccurrence Of(MediaLibraryEntry entry) => new(entry.Thread, entry.Directory, entry.AssetId,
        entry.Sha256?.ToLowerInvariant(), entry.Length, entry.PostId, entry.Position, entry.AttachmentRevisionKey);

    internal static PhotoHashOccurrence Of(GalleryEntry entry) => new(entry.Key.Thread, entry.Manifest.Directory, entry.Asset.AssetId,
        entry.Asset.Sha256.ToLowerInvariant(), entry.Asset.Length, entry.Post?.PostId, entry.Attachment?.Position,
        entry.AttachmentResolution?.Binding?.Reference.RevisionKey);
}
