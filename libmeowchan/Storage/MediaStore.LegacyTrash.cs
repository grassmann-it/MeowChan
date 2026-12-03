using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    private readonly LegacyTrashDownloadIndex _trashIndex = new();

    internal string? ReservedDownloadPath(string? profileDirectory, DownloadItem item) =>
        ReservedDownloadPath(profileDirectory, item, allowNewDirectory: true, out _);

    private string? ReservedDownloadPath(string? profileDirectory, DownloadItem item, bool allowNewDirectory, out string? newDirectoryVolume)
    {
        newDirectoryVolume = null;
        if (profileDirectory == null) return null;
        string target = Path.GetFullPath(item.DestinationPath);
        string directory = Path.GetDirectoryName(target)!;
        string? legacy = string.IsNullOrWhiteSpace(item.LegacyPath) ? null : Path.GetFullPath(item.LegacyPath);
        if (legacy != null && !LegacyTrashReservations.Paths.Equals(directory, Path.GetDirectoryName(legacy)))
        {
            string sourceDirectory = Path.GetDirectoryName(legacy)!;
            if (!Directory.Exists(sourceDirectory))
            {
                string? held = ReservedInMissingDirectory(profileDirectory, sourceDirectory, Path.GetFileName(legacy), null,
                    includeConflicts: false, allowNewDirectory: true, expectedVolume: null, out _);
                if (!Directory.Exists(sourceDirectory))
                {
                    if (held != null) return held;
                    legacy = null; // No old-layout source to adopt. Never create its directory.
                }
            }
            if (legacy != null && LegacyTrashMediaAccess.IsReserved(profileDirectory, legacy)) return legacy;
            legacy = null;
        }
        if (!Directory.Exists(directory))
        {
            string? held = ReservedInMissingDirectory(profileDirectory, directory, Path.GetFileName(target),
                legacy == null ? null : Path.GetFileName(legacy), includeConflicts: true, allowNewDirectory,
                item.ExpectedTargetVolume ?? item.ConfirmedChanRoot?.Volume, out newDirectoryVolume);
            if (!Directory.Exists(directory)) return held;
            // Another writer established the directory during admission. Check its actual identity.
            newDirectoryVolume = null;
        }
        var reserved = LegacyTrashService.ReadReservedPaths(profileDirectory, directory);
        if (reserved.Contains(target)) return target;
        if (legacy != null && reserved.Contains(legacy)) return legacy;
        return reserved.Count == 0 ? null : _trashIndex.Find(directory, reserved, item);
    }

    private string? ReservedInMissingDirectory(string profile, string directory, string name, string? legacyName,
        bool includeConflicts, bool allowNewDirectory, string? expectedVolume, out string? newVolume)
    {
        newVolume = null;
        string prefix = Path.GetFileNameWithoutExtension(name) + ".";
        string extension = Path.GetExtension(name);
        foreach (var held in LegacyTrashStore.ReadDownloadCandidates(profile, name, legacyName, includeConflicts))
        {
            if (!LegacyTrashReservations.Paths.Equals(held.Name, name) && !LegacyTrashReservations.Paths.Equals(held.Name, legacyName)
                && (!includeConflicts || ConflictDigest(held.Name, prefix, extension, matchJournalName: true) == null)) continue;
            if (allowNewDirectory) newVolume ??= ReadNewDirectoryVolume(directory, expectedVolume);
            if (newVolume == null || LegacyTrashReservations.Paths.Equals(directory, held.AbsoluteDirectory)
                || held.DirectoryIdentity.Length == 0 || LegacyTrashReservations.TryDirectoryToken(held.AbsoluteDirectory) != held.DirectoryIdentity)
                return Path.Combine(directory, held.Name);
        }
        return null;
    }

    private string? ReadNewDirectoryVolume(string directory, string? expectedVolume)
    {
        try
        {
            // Finds a reachable ancestor only across absent components. Files in the way,
            // inaccessible components and dangling links cannot identify a new target.
            string? parent = DownloadVolumeIdentity.FindExistingDirectory(directory);
            if (parent == null || LegacyTrashReservations.Paths.Equals(parent, directory)
                || LegacyTrashReservations.TryDirectoryToken(parent) == null) return null;
            string? actual = _readTargetVolume(parent);
            return expectedVolume == null || actual == expectedVolume ? actual : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    // Queue admission and TryRestore are observational. Only a writer may create the directory,
    // then compare its actual identity again before requesting bytes or writing a temporary file.
    internal void PrepareDownloadDirectory(DownloadItem item, CancellationToken token, bool createForCommit = false)
    {
        string? profile = item.ContentProfileLease?.ProfileDirectory;
        if (ReservedDownloadPath(profile, item, allowNewDirectory: true, out string? newVolume) is { } held)
            throw new LegacyTrashMediaUnavailableException(held);
        if (newVolume == null && !createForCommit) return;
        token.ThrowIfCancellationRequested();
        string directory = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath))!;
        if (newVolume != null) item = item.WithTargetVolume(newVolume);
        RequireTargetVolume(directory, item);
        Directory.CreateDirectory(directory);
        if (newVolume == null) return;
        RequireTargetVolume(directory, item);
        if (ReservedDownloadPath(profile, item, allowNewDirectory: false, out _) is { } arrived)
            throw new LegacyTrashMediaUnavailableException(arrived);
    }

    // Some observations carry both an already bound revision and a new one. Do not fetch the
    // missing revision's original over a parked binding. Use the manifest already held by the writer.
    private static void RequireAvailableBindings(MediaManifest manifest, DownloadItem item, string directory)
    {
        if (item.ContentProfileLease is not { } lease || item.AttachmentReferences.Count == 0) return;
        var reserved = LegacyTrashService.ReadReservedPaths(lease.ProfileDirectory, directory);
        if (reserved.Count == 0) return;
        foreach (var reference in item.AttachmentReferences)
            if (manifest.AttachmentBindings.TryGetValue(reference.RevisionKey, out var binding)
                && manifest.Assets.TryGetValue(binding.AssetId, out var asset)
                && TryGetEntryPath(directory, asset.Entry.FileName, out string? path) && reserved.Contains(path!))
                throw new LegacyTrashMediaUnavailableException(path!);
    }
}

// A different filename in a busy archive directory normally has no connection to the park. Keep
// only the assets and revision keys for reserved paths. The queue and its worker share one index.
internal sealed class LegacyTrashDownloadIndex(Func<string, MediaAssetSnapshot>? read = null)
{
    private const int MaximumDirectories = 8;
    private readonly List<Slot> _slots = new(MaximumDirectories);
    private readonly Func<string, MediaAssetSnapshot> _read = read ??
        (directory => MediaAssetReader.OpenAsync(directory, CancellationToken.None).GetAwaiter().GetResult());

    private sealed record Slot(string Directory, RegularProfileFileIdentity Identity, IReadOnlySet<string> Paths,
        Lazy<Selection> Selection);

    private sealed record Selection(ILookup<string, MediaAssetReference> RequestedNames,
        Dictionary<string, string> Revisions)
    {
        internal string? Find(DownloadItem item)
        {
            foreach (var reference in item.AttachmentReferences)
                if (Revisions.TryGetValue(reference.RevisionKey, out var path)) return path;
            if (item.AttachmentReferences.Count != 0) return null;
            foreach (var asset in RequestedNames[Path.GetFileName(item.DestinationPath)])
                if (MediaStore.MatchesLegacyRestore(item, asset)) return asset.Path;
            return null;
        }
    }

    internal string? Find(string directory, IReadOnlySet<string> reserved, DownloadItem item)
    {
        // The current filename always wins over a legacy manifest. An unknown file identity,
        // a missing manifest or an unsupported filesystem cannot prove cache reuse.
        RegularProfileFileIdentity? identity = ManifestIdentity(directory);
        if (identity is not { } stable) return Build(directory, reserved).Find(item);
        Slot slot = GetSlot(directory, stable, reserved);
        try
        {
            Selection selection = slot.Selection.Value; // Manifest I/O happens outside the cache lock.
            if (ManifestIdentity(directory) != stable)
            {
                Discard(slot);
                return Build(directory, reserved).Find(item);
            }
            return selection.Find(item);
        }
        catch { Discard(slot); throw; }
    }

    private Slot GetSlot(string directory, RegularProfileFileIdentity identity, IReadOnlySet<string> reserved)
    {
        lock (_slots)
        {
            int index = _slots.FindIndex(candidate => candidate.Directory == directory);
            if (index >= 0)
            {
                Slot existing = _slots[index];
                _slots.RemoveAt(index);
                if (existing.Identity == identity && existing.Paths.SetEquals(reserved))
                {
                    _slots.Add(existing);
                    return existing;
                }
            }
            var slot = new Slot(directory, identity, reserved, new(() => Build(directory, reserved)));
            if (_slots.Count == MaximumDirectories) _slots.RemoveAt(0);
            _slots.Add(slot);
            return slot;
        }
    }

    private static RegularProfileFileIdentity? ManifestIdentity(string directory)
    {
        string current = Path.Combine(directory, MediaStore.ManifestFileName);
        if (RegularProfileFile.TryGetIdentity(current) is { } identity) return identity;
        return File.Exists(current) ? null : RegularProfileFile.TryGetIdentity(Path.Combine(directory, MediaStore.LegacyManifestFileName));
    }

    private void Discard(Slot slot)
    {
        lock (_slots) _slots.Remove(slot);
    }

    private Selection Build(string directory, IReadOnlySet<string> reserved)
    {
        MediaAssetSnapshot manifest = _read(directory);
        Dictionary<string, MediaAssetReference> held = new(StringComparer.Ordinal);
        for (int offset = 0; offset < manifest.Count; offset += 500)
            foreach (var asset in manifest.GetPage(offset, 500))
                if (reserved.Contains(asset.Path)) held.Add(asset.AssetId, asset);

        Dictionary<string, string> revisions = new(StringComparer.Ordinal);
        if (held.Count > 0)
            foreach (var binding in manifest.AttachmentBindings)
                if (held.TryGetValue(binding.Value.AssetId, out var asset)) revisions.Add(binding.Key, asset.Path);
        return new(held.Values.ToLookup(asset => asset.RequestedFileName, StringComparer.Ordinal), revisions);
    }
}
