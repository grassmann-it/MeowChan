using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.FolderSources;
using MeowChan.Storage;

namespace MeowChan.Gallery;

/// <summary>
/// Index entries of the files of read-only folder sources (PLAN-POWER-TAGGEN §2.2), derived from the shadow catalog only:
/// no file is opened. Each active item is one loose, locally taggable entry under its root's borrowed identity, in its virtual
/// media folder; an unhashed item is present without a digest (it can be shown, and is hashed when it is first opened or
/// written to). A missing item is a missing entry, never an invented present one.
/// </summary>
internal static class FolderSourceProjection
{
    internal static IReadOnlyList<MediaLibraryEntry> EntriesOf(FolderSourceCatalogSnapshot catalog, CancellationToken cancellationToken = default,
        LegacyTrashReservations? reservations = null) =>
        Array.AsReadOnly(StreamEntries(catalog, cancellationToken, reservations).ToArray());

    internal static IEnumerable<MediaLibraryEntry> StreamEntries(FolderSourceCatalogSnapshot catalog, CancellationToken token,
        LegacyTrashReservations? reservations)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        foreach (FolderSourceItem item in catalog.Items)
        {
            token.ThrowIfCancellationRequested();
            if (catalog.Root(item.RootId) is not { } root) continue;
            if (reservations?.ContainsName(item.Name) == true
                && reservations.Contains(FolderSourceIdentity.AbsolutePath(root.Path, item.RelativePath))) continue;
            yield return EntryOf(catalog.VirtualRoot, root, item);
        }
    }

    internal static MediaLibraryEntry EntryOf(string virtualRoot, FolderSourceRoot root, FolderSourceItem item)
    {
        string itemId = FolderSourceIdentity.Format(item.Id);
        if (item.State == FolderSourceItemState.Missing)
            return new MediaLibraryEntry(root.Thread, root.Name, 0, item.FirstSeenUtc, item.Modified, null, null, null, null, null,
                null, null, null, null, item.MediaIdentifier, FolderSourceIdentity.Variant, item.Name, item.Kind,
                MediaLibraryPresence.Missing, true, false) { FolderItemId = itemId };
        string directory = Path.Combine(virtualRoot, FolderSourceIdentity.Format(root.Id), itemId);
        return new MediaLibraryEntry(root.Thread, root.Name, 0, item.FirstSeenUtc, item.Modified, null, null, null, null, null,
            directory, item.AssetId, item.Sha256, item.Length, item.MediaIdentifier, FolderSourceIdentity.Variant, item.Name, item.Kind,
            MediaLibraryPresence.Present, Unassigned: true, Historical: false,
            // A folder file is a loose local file: its virtual slot is its tag locator.
            LocalSlot: item.RequestedFileName) { FolderItemId = itemId };
    }
}

/// <summary>
/// Projects folder source files again after a change of the shadow catalog without building every entry anew (P-061): an item the
/// catalog view still holds as the same row (a hash batch shares every segment it did not touch) keeps the entry made for it. Only
/// new or changed rows are projected, so one hashed file patches one entry. The result is always what
/// <see cref="FolderSourceProjection.EntriesOf"/> gives for the same view. Thread safe; one instance per media page.
/// </summary>
internal sealed class FolderSourceProjectionCache
{
    private readonly object _lock = new();
    private FolderSourceCatalogSnapshot? _catalog;
    private MediaLibraryEntry?[] _entries = Array.Empty<MediaLibraryEntry?>();

    /// <summary>Entries the last call made anew (the rest were reused); for tests and the delta measurement.</summary>
    internal int LastProjected { get; private set; }

    internal IReadOnlyList<MediaLibraryEntry> EntriesOf(FolderSourceCatalogSnapshot catalog, CancellationToken cancellationToken = default,
        LegacyTrashReservations? reservations = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        lock (_lock)
        {
            FolderSourceItemList items = catalog.ItemList;
            FolderSourceItemList? earlier = _catalog != null && SameProjectionRoots(_catalog, catalog) && _catalog.ItemList.Count == items.Count
                ? _catalog.ItemList : null;
            MediaLibraryEntry?[] next = new MediaLibraryEntry?[items.Count];
            List<MediaLibraryEntry> entries = new(items.Count);
            int projected = 0;
            for (int index = 0; index < items.Count; index++)
            {
                if ((index & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                FolderSourceItem item = items[index];
                MediaLibraryEntry? entry;
                if (earlier != null && (earlier.SharesSegment(items, index) || ReferenceEquals(earlier[index], item))) entry = _entries[index];
                else
                {
                    entry = catalog.Root(item.RootId) is { } root ? FolderSourceProjection.EntryOf(catalog.VirtualRoot, root, item) : null;
                    projected++;
                }
                next[index] = entry;
                if (entry == null) continue;
                if (reservations?.ContainsName(item.Name) == true && catalog.Root(item.RootId) is { } owner
                    && reservations.Contains(FolderSourceIdentity.AbsolutePath(owner.Path, item.RelativePath))) continue;
                entries.Add(entry);
            }
            (_catalog, _entries, LastProjected) = (catalog, next, projected);
            return entries.AsReadOnly();
        }
    }

    // An entry names its root's thread, display name and virtual folder: those must be the same for an entry to be reused.
    private static bool SameProjectionRoots(FolderSourceCatalogSnapshot earlier, FolderSourceCatalogSnapshot current)
    {
        if (!string.Equals(earlier.VirtualRoot, current.VirtualRoot, StringComparison.Ordinal) || earlier.Roots.Count != current.Roots.Count) return false;
        foreach (FolderSourceRoot root in current.Roots)
            if (earlier.Root(root.Id) is not { } before || !string.Equals(before.Name, root.Name, StringComparison.Ordinal)
                || !string.Equals(before.Path, root.Path, StringComparison.Ordinal)) return false;
        return true;
    }
}

/// <summary>
/// Turns an index entry of a folder source file back into the ordinary gallery entry: the user's file in its virtual manifest,
/// as a loose file without a post. Opening the manifest hashes an unhashed file first; an entry whose catalog row or bytes no
/// longer agree with the index is left out rather than guessed.
/// </summary>
internal static class FolderSourceMediaGallery
{
    internal static async Task<GalleryEntry?> ResolveAsync(MediaLibraryEntry entry,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> openManifest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(openManifest);
        if (entry.FolderItemId == null || entry.Presence != MediaLibraryPresence.Present || entry.Directory == null || entry.AssetId == null
            || !FolderSourceIdentity.IsFolderThread(entry.Thread)) return null;
        MediaAssetSnapshot manifest;
        try { manifest = await openManifest(entry.Directory, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        if (manifest.Status != MediaManifestStatus.Available || manifest.FindById(entry.AssetId) is not { } asset
            || asset.Length != entry.Length || asset.MediaIdentifier != entry.MediaId || asset.RequestedFileName != entry.LocalSlot
            || entry.Sha256 != null && !string.Equals(asset.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return null;
        return new GalleryEntry(new GalleryAssetKey(entry.Thread, manifest.Directory, asset.AssetId), manifest, asset, null, null,
            false, true) { LocalTagEligible = true };
    }

    /// <summary>The entry with the digest its gallery entry proved (an unhashed entry learns it when it is opened).</summary>
    internal static MediaLibraryEntry WithDigest(MediaLibraryEntry entry, GalleryEntry resolved) =>
        entry.FolderItemId != null && entry.Sha256 == null ? entry with { Sha256 = resolved.Asset.Sha256 } : entry;
}
