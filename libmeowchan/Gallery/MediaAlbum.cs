using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Storage;

namespace MeowChan.Gallery;

/// <summary>A saved byte identity or the observed version of an unhashed folder-source item.</summary>
internal readonly record struct MediaAlbumMemberKey(string? Sha256, long Length, Guid? FolderItem, long? ModifiedUtcTicks)
{
    internal static MediaAlbumMemberKey? Of(MediaLibraryTile tile) => Of(tile.Entry);

    internal static MediaAlbumMemberKey? Of(MediaLibraryEntry entry)
    {
        if (entry.Presence != MediaLibraryPresence.Present || entry.Length is not >= 0) return null;
        return BytesOf(entry) ?? FolderVersionOf(entry);
    }

    internal static MediaAlbumMemberKey? BytesOf(MediaLibraryEntry entry) =>
        BytesOf(entry.Sha256, entry.Length);

    internal static MediaAlbumMemberKey? BytesOf(string? sha256, long? size) =>
        size is long length && length >= 0 && MediaIntegrityValidation.IsSha256(sha256)
            ? new(sha256!.ToLowerInvariant(), length, null, null)
            : null;

    // The catalog can update an unhashed file in place, so its ID alone is insufficient.
    internal static MediaAlbumMemberKey? FolderVersionOf(MediaLibraryEntry entry) =>
        entry.Length is long length && length >= 0 && entry.LastCapturedAt is { } modified
        && Guid.TryParseExact(entry.FolderItemId, "N", out Guid item) && item != Guid.Empty
            ? new(null, length, item, modified.UtcTicks)
            : null;

    internal bool IsValid() => Length >= 0 && (Sha256 is { } hash
        ? FolderItem == null && ModifiedUtcTicks == null
            && MediaIntegrityValidation.IsSha256(hash) && hash == hash.ToLowerInvariant()
        : FolderItem is { } item && item != Guid.Empty && ModifiedUtcTicks is long ticks && ticks >= 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks);
}

internal sealed record SavedMediaAlbum(Guid Id, string Name, IReadOnlyList<MediaAlbumMemberKey> Members);
internal sealed record MediaAlbumResolvedMember(MediaAlbumMemberKey Key, MediaLibraryTile? Tile);

internal static class MediaAlbumResolver
{
    /// <summary>
    /// Resolves members in insertion order against the current allowed index. Byte identities keep all matching
    /// occurrences in the library's thread order. A folder locator remains specific to its original occurrence even
    /// when the library later learns its digest. Unresolved members retain their place and their removable key.
    /// </summary>
    internal static IReadOnlyList<MediaAlbumResolvedMember> Resolve(SavedMediaAlbum album,
        IEnumerable<MediaLibraryEntry> entries, Func<MediaLibraryEntry, bool>? isFavorite = null, CancellationToken token = default)
    {
        if (album.Members.Count == 0) return [];
        Dictionary<MediaAlbumMemberKey, List<MediaLibraryEntry>> matches = new(album.Members.Count);
        foreach (MediaAlbumMemberKey key in album.Members) matches.Add(key, []);
        bool usesFolderVersions = album.Members.Any(key => key.FolderItem.HasValue);
        foreach (MediaLibraryEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Presence != MediaLibraryPresence.Present) continue;
            Add(MediaAlbumMemberKey.BytesOf(entry), entry);
            if (usesFolderVersions) Add(MediaAlbumMemberKey.FolderVersionOf(entry), entry);
        }
        bool favoritesReadable = isFavorite != null;
        List<MediaAlbumResolvedMember> result = new(album.Members.Count);
        foreach (MediaAlbumMemberKey key in album.Members)
        {
            token.ThrowIfCancellationRequested();
            List<MediaLibraryEntry> found = matches[key];
            if (found.Count == 0)
            {
                result.Add(new(key, null));
                continue;
            }
            IReadOnlyList<MediaLibraryEntry> ordered = MediaLibraryView.Select(
                found.Distinct(), MediaLibrarySort.ByThread, includeMissing: false);
            MediaLibraryTile tile = new(ordered[0], ordered, MediaLibraryGrouping.FavoriteOf(ordered, isFavorite, ref favoritesReadable));
            result.Add(new(key, tile));
        }
        return result.AsReadOnly();

        void Add(MediaAlbumMemberKey? key, MediaLibraryEntry entry)
        {
            if (key is { } candidate && matches.TryGetValue(candidate, out List<MediaLibraryEntry>? found)) found.Add(entry);
        }
    }
}
