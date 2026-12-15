using System;
using System.Collections.Generic;
using System.IO;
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
    internal readonly record struct RootProjection(FolderSourceRoot Root, ResourceId Thread, string RootDirectory);

    internal static Dictionary<Guid, RootProjection> ProjectRoots(FolderSourceCatalogSnapshot catalog)
    {
        Dictionary<Guid, RootProjection> projected = new(catalog.Roots.Count);
        for (int index = 0; index < catalog.Roots.Count; index++)
        {
            FolderSourceRoot root = catalog.Roots[index];
            projected[root.Id] = ProjectRoot(catalog.VirtualRoot, root);
        }
        return projected;
    }

    internal static RootProjection ProjectRoot(string virtualRoot, FolderSourceRoot root)
    {
        string rootId = FolderSourceIdentity.Format(root.Id);
        return new(root, new ResourceId(FolderSourceIdentity.Source, rootId, rootId), Path.Combine(virtualRoot, rootId));
    }

    internal static IReadOnlyList<MediaLibraryEntry> EntriesOf(FolderSourceCatalogSnapshot catalog, CancellationToken cancellationToken = default,
        LegacyTrashReservations? reservations = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        FolderSourceItemList items = catalog.ItemList;
        if (items.Count == 0) return Array.Empty<MediaLibraryEntry>();
        Dictionary<Guid, RootProjection> roots = ProjectRoots(catalog);
        List<MediaLibraryEntry> entries = new(items.Count);
        Guid lastRootId = Guid.Empty;
        RootProjection lastRoot = default;
        bool hasLastRoot = false;
        for (int index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FolderSourceItem item = items[index];
            if (!hasLastRoot || item.RootId != lastRootId)
            {
                if (!roots.TryGetValue(item.RootId, out lastRoot)) { hasLastRoot = false; continue; }
                lastRootId = item.RootId;
                hasLastRoot = true;
            }
            string name = item.Name;
            if (reservations?.ContainsName(name) == true
                && reservations.Contains(FolderSourceIdentity.AbsolutePath(lastRoot.Root.Path, item.RelativePath))) continue;
            entries.Add(EntryOf(in lastRoot, item, name));
        }
        return entries.AsReadOnly();
    }

    internal static IEnumerable<MediaLibraryEntry> StreamEntries(FolderSourceCatalogSnapshot catalog, CancellationToken token,
        LegacyTrashReservations? reservations)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Dictionary<Guid, RootProjection> roots = ProjectRoots(catalog);
        Guid lastRootId = Guid.Empty;
        RootProjection lastRoot = default;
        bool hasLastRoot = false;
        foreach (FolderSourceItem item in catalog.Items)
        {
            token.ThrowIfCancellationRequested();
            if (!hasLastRoot || item.RootId != lastRootId)
            {
                if (!roots.TryGetValue(item.RootId, out lastRoot)) { hasLastRoot = false; continue; }
                lastRootId = item.RootId;
                hasLastRoot = true;
            }
            string name = item.Name;
            if (reservations?.ContainsName(name) == true
                && reservations.Contains(FolderSourceIdentity.AbsolutePath(lastRoot.Root.Path, item.RelativePath))) continue;
            yield return EntryOf(in lastRoot, item, name);
        }
    }

    internal static MediaLibraryEntry EntryOf(string virtualRoot, FolderSourceRoot root, FolderSourceItem item)
    {
        RootProjection projected = ProjectRoot(virtualRoot, root);
        return EntryOf(in projected, item, item.Name);
    }

    internal static MediaLibraryEntry EntryOf(in RootProjection root, FolderSourceItem item, string name)
    {
        string itemId = FolderSourceIdentity.Format(item.Id);
        if (item.State == FolderSourceItemState.Missing)
            return new MediaLibraryEntry(root.Thread, root.Root.Name, 0, item.FirstSeenUtc, item.Modified, null, null, null, null, null,
                null, null, null, null, itemId, FolderSourceIdentity.Variant, name, item.Kind,
                MediaLibraryPresence.Missing, true, false) { FolderItemId = itemId };
        string directory = Path.Combine(root.RootDirectory, itemId);
        string assetId = FolderSourceIdentity.AssetIdFromFormatted(itemId);
        string localSlot = FolderSourceIdentity.RequestedFileNameFromFormatted(itemId, item.RelativePath);
        return new MediaLibraryEntry(root.Thread, root.Root.Name, 0, item.FirstSeenUtc, item.Modified, null, null, null, null, null,
            directory, assetId, item.Sha256, item.Length, itemId, FolderSourceIdentity.Variant, name, item.Kind,
            MediaLibraryPresence.Present, Unassigned: true, Historical: false,
            // A folder file is a loose local file: its virtual slot is its tag locator.
            LocalSlot: localSlot) { FolderItemId = itemId };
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
            Dictionary<Guid, FolderSourceProjection.RootProjection>? roots = null;
            Guid lastRootId = Guid.Empty;
            FolderSourceProjection.RootProjection lastRoot = default;
            bool hasLastRoot = false;
            int projected = 0;
            for (int index = 0; index < items.Count; index++)
            {
                if ((index & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                FolderSourceItem item = items[index];
                MediaLibraryEntry? entry;
                if (earlier != null && (earlier.SharesSegment(items, index) || ReferenceEquals(earlier[index], item))) entry = _entries[index];
                else
                {
                    roots ??= FolderSourceProjection.ProjectRoots(catalog);
                    if (!hasLastRoot || item.RootId != lastRootId)
                    {
                        hasLastRoot = roots.TryGetValue(item.RootId, out lastRoot);
                        lastRootId = item.RootId;
                    }
                    entry = hasLastRoot ? FolderSourceProjection.EntryOf(in lastRoot, item, item.Name) : null;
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
