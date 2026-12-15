using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Downloader;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Desktop;

// The journal keeps a recoverable selector because its original name is absent during restore.
// ImportItemId and BooruPostId are internal properties that ordinary JSON serialization omits.
internal sealed record LegacyTrashOwner(MediaLibraryEntry Entry, string? ImportItemId, string? BooruPostId,
    string ManifestGeneration, long ImportRevision)
{
    internal MediaLibraryEntry Occurrence => Entry with { ImportItemId = ImportItemId, BooruPostId = BooruPostId };
}

internal sealed record LegacyTrashSelection(string Root, string Path, string OwnerRevision,
    IReadOnlyList<string> References, bool IsShared)
{
    internal string? ManifestGeneration { get; init; }
    internal LocalMediaObservation? LocalTagObservation { get; init; }

    internal static bool CanOffer(MediaLibraryEntry entry) => CanOffer(entry, allowUnassignedArchive: false);

    internal static bool CanOffer(MediaLibraryEntry entry, bool allowUnassignedArchive) => entry.Presence == MediaLibraryPresence.Present
        && entry.Directory is { Length: > 0 } directory && System.IO.Path.IsPathFullyQualified(directory)
        && !VirtualMediaManifests.OwnsDirectory(directory) && entry.FolderItemId == null
        && entry.AssetId is { Length: > 0 } && entry.Sha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit)
        && entry.Length >= 0 && !ArchivePreviewMedia.IsPreviewVariant(entry.Variant) && (entry.IsCatalogMedium
            ? entry.BooruIdentity != null || ManualImportIdentity.IsImportThread(entry.Thread)
                && ManualImportIdentity.TryParseId(entry.ImportItemId, out _)
            : entry.ThreadRevision > 0 && (entry.Unassigned
                ? allowUnassignedArchive && entry.PostId == null && entry.Position == null && entry.LocalSlot != null
                : entry.PostId != null && entry.Position >= 0));

    internal static async Task<LegacyTrashSelection> ResolveAsync(MediaLibraryEntry entry, RelocationReferences registry,
        ManualImportCatalogSnapshot imports, string profile, Func<ResourceId, CancellationToken, Task<ArchivedThreadView?>> readThread,
        Func<string, CancellationToken, Task<MediaAssetSnapshot>> readManifest, CancellationToken token, string? returnPath = null,
        bool allowUnassignedArchive = false)
    {
        if (!CanOffer(entry, allowUnassignedArchive)) throw Unavailable();
        string directory = StorageRelocationPaths.Normalize(entry.Directory!);
        var physical = new Dictionary<string, (string Path, ProfileDirectoryIdentity Identity)?>(StorageRelocationPaths.Comparer);
        (string Path, ProfileDirectoryIdentity Identity)? Locate(string path)
        {
            if (physical.TryGetValue(path, out var saved)) return saved;
            try
            {
                _ = File.GetAttributes(path);
                return physical[path] = ProfileDirectoryIdentity.ResolvePhysicalDirectory(path);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            { return physical[path] = null; }
        }
        var actualDirectory = Locate(directory) ?? throw Unavailable();
        // The registered spelling must reach the same directory without a symlink or junction.
        // The native service pins those coordinates again when it opens or moves the original.
        if (!Same(directory, actualDirectory.Path)) throw Unavailable();
        bool SameDirectory(string path) => Same(path, directory) || Locate(path) is { } location
            && actualDirectory.Identity.SameDirectory(location.Identity);

        // A read-only folder can name the same location through another registered root or a bind mount.
        // Compare both the actual paths and directory identities along the selected path.
        foreach (string protectedRoot in registry.ExternalRoots.Concat(registry.ProfileRoots).Append(profile))
        {
            if (StorageRelocationReferences.Overlap(protectedRoot, directory)) throw Unavailable();
            if (Locate(protectedRoot) is not { } other) continue;
            if (StorageRelocationReferences.Overlap(other.Path, actualDirectory.Path)) throw Unavailable();
            for (string? ancestor = directory; ancestor != null; ancestor = System.IO.Path.GetDirectoryName(ancestor))
                if (Locate(ancestor) is { } seen && seen.Identity.SameDirectory(other.Identity)) throw Unavailable();
        }

        BooruCatalogSnapshot booru = new(BooruCatalogSnapshot.ScopedIdentitySchemaVersion, registry.Booru, []);
        GalleryEntry? resolved;
        GalleryEntry[] archiveEntries = [];
        ArchivedThreadView? selectedThread = null;
        long importRevision = 0;
        if (entry.ImportItemId != null)
        {
            if (imports.Revision <= 0) throw Unavailable();
            importRevision = imports.Revision;
            resolved = await ManualImportMediaGallery.ResolveAsync(entry, imports, readManifest, token).ConfigureAwait(false);
        }
        else if (entry.BooruPostId != null)
        {
            resolved = await BooruMediaGallery.ResolveAsync(entry, booru, readManifest, token).ConfigureAwait(false);
        }
        else
        {
            ArchivedThreadView? thread = await readThread(entry.Thread, token).ConfigureAwait(false);
            if (thread == null || thread.Summary.Revision != entry.ThreadRevision
                || !registry.Archives.Any(owner => owner.Id == entry.Thread && Same(owner.Directory, directory))) throw Unavailable();
            selectedThread = thread;
            List<MediaAssetSnapshot> manifests = new();
            foreach (string path in thread.MediaDirectories.Distinct(StorageRelocationPaths.Comparer))
            {
                var manifest = await readManifest(path, token).ConfigureAwait(false);
                if (manifest.Status == MediaManifestStatus.Corrupt) throw Unavailable();
                manifests.Add(manifest);
            }
            archiveEntries = GallerySelection.BuildCancellable(thread, manifests, allSavedVersions: true, includeOtherMedia: true, token: token).Entries.ToArray();
            resolved = archiveEntries.SingleOrDefault(view => MediaMenuIdentity.Matches(entry, view));
            // A legacy digested file with the same name elsewhere cannot supply this occurrence's missing planned path.
            if (!entry.Unassigned && (resolved?.Attachment is not { IsDeleted: false, PlannedPath: { Length: > 0 } planned }
                || !Same(planned, System.IO.Path.Combine(directory, resolved.Asset.RequestedFileName)))) throw Unavailable();
        }
        if (resolved == null || !MediaMenuIdentity.Matches(entry, resolved)
            || resolved.Manifest.Generation is not { Length: 64 } generation || !generation.All(Uri.IsHexDigit)
            || !Same(directory, resolved.Manifest.Directory) || !Same(directory, System.IO.Path.GetDirectoryName(resolved.Asset.Path)))
            throw Unavailable();
        string pathOnDisk = StorageRelocationPaths.Normalize(resolved.Asset.Path);
        bool AtName(string? path, string name) => path != null && System.IO.Path.GetDirectoryName(path) is { } parent
            && string.Equals(System.IO.Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase) && SameDirectory(parent);
        bool SameFileLocation(string? path) => AtName(path, System.IO.Path.GetFileName(pathOnDisk));
        // The native backend attests this staging root together with the original directory and file.
        string? root = System.IO.Path.GetDirectoryName(directory);
        if (root == null || System.IO.Path.GetDirectoryName(root) == null
            || registry.ExternalRoots.Concat(registry.ProfileRoots).Append(profile)
                .Any(other => StorageRelocationPaths.Inside(other, root))) throw Unavailable();

        if (Locate(root) is not { } parking || parking.Identity.Key.Device != actualDirectory.Identity.Key.Device)
            throw Unavailable();
        if (returnPath != null)
        {
            if (!Same(directory, System.IO.Path.GetDirectoryName(returnPath))) throw Unavailable();
            string name = System.IO.Path.GetFileName(returnPath);
            bool ClaimsName(string? path) => AtName(path, name);
            if (registry.Booru.Any(p => ClaimsName(p.LocalPath))
                || registry.Work.Any(w => w.Media.Any(m => ClaimsName(m.DestinationPath) || ClaimsName(m.LegacyPath)))
                || registry.Imports.Any(b => SameDirectory(b.Directory)
                    && b.Items.Any(i => string.Equals(i.RequestedFileName, name, StringComparison.OrdinalIgnoreCase)))) throw Unavailable();
            for (int i = 0; i < resolved.Manifest.Count; i += 500)
                if (resolved.Manifest.GetPage(i, 500).Any(a => ClaimsName(a.Path) || string.Equals(a.RequestedFileName, name, StringComparison.OrdinalIgnoreCase)))
                    throw Unavailable();
            for (int i = 0; selectedThread != null && i < selectedThread.PostCount; i += 500)
                if (selectedThread.GetPosts(i, 500).Any(p => p.Attachments?.Any(a => ClaimsName(a.PlannedPath)) == true))
                    throw Unavailable();
        }

        string? actualVolume = null;
        void RequireRecordedVolume(string? recorded)
        {
            if (recorded == null) return;
            actualVolume ??= DownloadVolumeIdentity.Read(directory, requireExistingDirectory: true);
            if (actualVolume != recorded) throw Unavailable();
        }
        SortedSet<string> refs = new(StringComparer.Ordinal);
        bool shared = false;
        foreach (var post in registry.Booru.Where(p => SameFileLocation(p.LocalPath)))
        {
            RequireRecordedVolume(post.OriginalOutputVolume);
            refs.Add($"{post.Identity.SourceId}/{post.Identity.InstanceId} · #{post.PostId}");
            shared |= post.Identity != entry.BooruIdentity || post.LocalAssetId != entry.AssetId;
        }
        if (entry.BooruIdentity is { } identity && !Same(booru.TryGetPost(identity)?.LocalPath, pathOnDisk)) throw Unavailable();
        foreach (var batch in registry.Imports.Where(b => SameDirectory(b.Directory)))
        {
            RequireRecordedVolume(batch.TargetVolume);
            if (batch.State != ManualImportBatchState.Completed) throw Unavailable();
            foreach (var item in batch.Items.Where(i => i.AssetId == entry.AssetId))
            {
                refs.Add($"{batch.Name} · {ManualImportIdentity.Format(batch.Id)}/{ManualImportIdentity.Format(item.Id)}");
                shared |= batch.Thread != entry.Thread || ManualImportIdentity.Format(item.Id) != entry.ImportItemId;
            }
        }
        foreach (var owner in registry.Archives.Where(o => SameDirectory(o.Directory)))
        {
            refs.Add($"{owner.Id.Source}/{owner.Id.Board}/{owner.Id.Thread}");
            shared |= owner.Id != entry.Thread;
        }
        foreach (GalleryEntry occurrence in archiveEntries.Where(e => Same(e.Asset.Path, pathOnDisk)))
        {
            refs.Add($"{occurrence.Key.Thread.Source}/{occurrence.Key.Thread.Board}/{occurrence.Key.Thread.Thread} · #{occurrence.Post?.PostId} [{occurrence.Attachment?.Position}]");
            shared |= !MediaMenuIdentity.Matches(entry, occurrence);
        }
        foreach (var binding in resolved.Manifest.AttachmentBindings.Values.Where(b => b.AssetId == entry.AssetId))
        {
            var reference = binding.Reference;
            refs.Add($"{reference.Resource.Source}/{reference.Resource.Board}/{reference.Resource.Thread} · #{reference.PostId} [{reference.Position}] · {reference.RevisionKey}");
            shared |= reference.Resource != entry.Thread || reference.PostId != entry.PostId || reference.Position != entry.Position
                || reference.RevisionKey != entry.AttachmentRevisionKey;
        }
        for (int i = 0; i < resolved.Manifest.Count; i += 500)
            foreach (var asset in resolved.Manifest.GetPage(i, 500))
                if (asset.AssetId != entry.AssetId && Same(asset.Path, pathOnDisk))
                {
                    refs.Add(asset.AssetId);
                    shared = true;
                }
        foreach (var work in registry.Work)
        {
            foreach (MediaWork item in work.Media.Where(m => SameFileLocation(m.DestinationPath) || SameFileLocation(m.LegacyPath)
                || m.CommittedAssetId == entry.AssetId && Same(System.IO.Path.GetDirectoryName(m.DestinationPath), directory)
                    && System.IO.Path.GetFileName(m.DestinationPath) == resolved.Asset.RequestedFileName))
            {
                RequireRecordedVolume(item.TargetVolume);
                if (item.ManualAttempt || item.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting || work.Resource.CapturePending)
                    throw Unavailable();
                refs.Add($"{work.Resource.Url} · {item.MediaIdentifier} ({item.Variant})");
                shared |= !entry.IsCatalogMedium && !registry.Archives.Any(o => o.Id == entry.Thread && o.Url == work.Resource.Url)
                    || item.CommittedAssetId != null && item.CommittedAssetId != entry.AssetId
                    || item.AttachmentReferences.Any(r => r.Resource != entry.Thread || r.PostId != entry.PostId
                        || r.Position != entry.Position || r.RevisionKey != entry.AttachmentRevisionKey);
            }
        }
        if (refs.Count == 0) throw Unavailable();
        LegacyTrashOwner ownerRevision = new(entry, entry.ImportItemId, entry.BooruPostId, generation, importRevision);
        LocalMediaObservation.TryCreate(entry.Thread, resolved.Manifest.Directory, resolved.Asset.RequestedFileName,
            resolved.Asset.AssetId, resolved.Asset.Length, resolved.Asset.Sha256, out var localTagObservation);
        return new(root, pathOnDisk, JsonSerializer.Serialize(ownerRevision), refs.ToArray(), shared)
        {
            LocalTagObservation = localTagObservation, ManifestGeneration = generation
        };
    }

    private static bool Same(string? left, string? right) => left != null && right != null
        && StorageRelocationPaths.Equal(StorageRelocationPaths.Normalize(left), StorageRelocationPaths.Normalize(right));

    internal static bool TryReadOwner(LegacyTrashEntry entry, out LegacyTrashOwner? owner)
    {
        owner = null;
        string? raw = entry.OwnerRevision?.TrimStart();
        if (string.IsNullOrEmpty(raw) || raw[0] != '{') return false;
        try
        {
            LegacyTrashOwner? parsed = JsonSerializer.Deserialize<LegacyTrashOwner>(raw);
            if (parsed?.Entry?.Thread is not { Source.Length: > 0, Board.Length: > 0, Thread.Length: > 0 }) return false;
            owner = parsed;
            return true;
        }
        catch (JsonException) { return false; }
    }

    internal static bool IsAllowedByContentBoundary(LegacyTrashEntry entry, MediaContentBoundary? boundary)
    {
        if (boundary == null) return true;
        return TryReadOwner(entry, out LegacyTrashOwner? owner) && IsAllowedByContentBoundary(owner!.Occurrence, boundary);
    }

    internal static bool IsAllowedByContentBoundary(MediaLibraryEntry occurrence, MediaContentBoundary? boundary)
    {
        if (boundary == null) return true;
        if (occurrence.BooruPostId != null)
            return boundary.ReasonFor(occurrence.BooruIdentity.GetValueOrDefault()) == BooruContentReason.Allowed;
        return boundary.Allows(occurrence.Thread);
    }

    internal static (IReadOnlyList<LegacyTrashEntry> Visible, int Hidden) FilterByContentBoundary(
        IReadOnlyList<LegacyTrashEntry> entries, MediaContentBoundary? boundary)
    {
        if (boundary == null || entries.Count == 0) return (entries, 0);
        List<LegacyTrashEntry>? visible = null;
        for (int i = 0; i < entries.Count; i++)
        {
            LegacyTrashEntry entry = entries[i];
            if (!IsAllowedByContentBoundary(entry, boundary))
            {
                if (visible == null)
                {
                    visible = new List<LegacyTrashEntry>(entries.Count - 1);
                    for (int kept = 0; kept < i; kept++) visible.Add(entries[kept]);
                }
            }
            else visible?.Add(entry);
        }
        return visible == null ? (entries, 0) : (visible, entries.Count - visible.Count);
    }

    internal static bool MatchesAttachment(MediaLibraryEntry occurrence, string postId, CapturedAttachment attachment) =>
        !attachment.IsDeleted && occurrence.PostId == postId && occurrence.Position == attachment.Position
        && occurrence.MediaId == attachment.MediaId && occurrence.Variant == attachment.Variant
        && occurrence.AttachmentRevisionKey == attachment.AttachmentRevisionKey
        && (attachment.ExpectedSha256 == null || string.Equals(occurrence.Sha256, attachment.ExpectedSha256, StringComparison.OrdinalIgnoreCase));

    internal static InvalidDataException Unavailable() => new("The selected media occurrence is no longer uniquely authorized.");
}
