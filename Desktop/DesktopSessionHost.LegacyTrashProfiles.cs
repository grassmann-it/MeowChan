using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MeowChan.FolderSources;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal Func<ProfileRegistrySnapshot>? ReadKnownTrashProfiles { get; set; }

    internal static ProfileRegistrySnapshot ReadLocalProfileRegistry() =>
        ProfileRegistry.DefaultFilePath() is { } path ? new ProfileRegistry(path).Read()
            : new ProfileRegistrySnapshot([], ProfileRegistryState.Damaged);

    // Re-read on each authorization. The other profiles' leases and writers are never entered.
    private void RequireExclusiveTrashFolder(string originalPath, CancellationToken token)
    {
        if (ReadKnownTrashProfiles is not { } read) return;
        var profiles = read();
        if (profiles.State is not (ProfileRegistryState.Valid or ProfileRegistryState.Missing))
            throw new LegacyTrashRefusal("mediaTrash.profileListUnreadable");
        var current = ProfileDirectoryIdentity.ResolvePhysicalDirectory(ProfileDirectory);
        string directory = Path.GetDirectoryName(originalPath)!;
        List<ProfileDirectoryIdentity> ancestors = new();
        for (string? path = directory; path != null; path = Path.GetDirectoryName(path))
            ancestors.Add(ProfileDirectoryIdentity.ResolvePhysicalDirectory(path).Identity);

        foreach (var other in profiles.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (ProfileRegistry.SamePath(other.Path, ProfileDirectory)) continue;
            bool shared;
            try
            {
                var physical = ProfileDirectoryIdentity.ResolvePhysicalDirectory(other.Path);
                if (current.Identity.SameDirectory(physical.Identity)) continue;
                string downloads = global::MeowChan.Config.ReadForeignTrashDownloadPath(physical.Path);
                shared = UsesFolder(downloads) || UsesFolder(physical.Path);
                foreach (var source in FolderSourceCatalog.ReadForeignRoots(physical.Path))
                    shared |= UsesFolder(source.Path);
                physical.Identity.EnsureMatches(physical.Path);
            }
            catch (Exception error) when (CleanupEvidenceError(error))
            {
                throw new LegacyTrashRefusal("mediaTrash.profileUnreadable", other.Name);
            }
            if (shared) throw new LegacyTrashRefusal("mediaTrash.profileShared", other.Name);
        }

        bool UsesFolder(string folder)
        {
            if (StorageRelocationReferences.Overlap(directory, folder)) return true;
            try { _ = File.GetAttributes(folder); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                if (new DirectoryInfo(folder).LinkTarget != null) throw new InvalidDataException("A profile root is unresolved.");
                return false;
            }
            var resolved = ProfileDirectoryIdentity.ResolvePhysicalDirectory(folder);
            return StorageRelocationReferences.Overlap(directory, resolved.Path) || ancestors.Exists(id => id.SameDirectory(resolved.Identity));
        }
    }
}

internal sealed class LegacyTrashRefusal(string textKey, string? profile = null) : IOException(textKey)
{
    internal string LocalizedMessage => profile == null ? Localization.Texts.T(textKey) : Localization.Texts.T(textKey, profile);
}
