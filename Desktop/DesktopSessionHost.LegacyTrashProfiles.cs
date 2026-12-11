using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.FolderSources;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal readonly record struct TrashProfileWarning(string Name, bool Possible)
{
    internal string LocalizedMessage => Localization.Texts.T(
        Possible ? "mediaTrash.profilePossiblySharedWarning" : "mediaTrash.profileSharedWarning", Name);
}

internal sealed partial class DesktopSessionHost
{
    internal Func<ProfileRegistrySnapshot>? ReadKnownTrashProfiles { get; set; }

    internal static ProfileRegistrySnapshot ReadLocalProfileRegistry() =>
        ProfileRegistry.DefaultFilePath() is { } path ? new ProfileRegistry(path).Read()
            : new ProfileRegistrySnapshot([], ProfileRegistryState.Damaged);

    private IReadOnlyList<TrashProfileWarning> ReadTrashProfileWarnings(string originalPath, string? stageDirectory,
        CancellationToken token) => ReadTrashProfileWarnings(stageDirectory is null
            ? [Path.GetDirectoryName(originalPath)!] : [Path.GetDirectoryName(originalPath)!, stageDirectory], token);

    private IReadOnlyList<TrashProfileWarning> ReadTrashProfileWarnings(IEnumerable<string> directories, CancellationToken token)
    {
        if (ReadKnownTrashProfiles is not { } read) return [];
        var profiles = read();
        if (profiles.State is not (ProfileRegistryState.Valid or ProfileRegistryState.Missing))
            throw new LegacyTrashRefusal("mediaTrash.profileListUnreadable");
        if (profiles.Entries.Count == 0) return [];

        var current = ProfileDirectoryIdentity.ResolvePhysicalDirectory(ProfileDirectory);
        string? predecessor = ReadUpgradePredecessor();
        var targets = directories.Distinct(StorageRelocationPaths.Comparer)
            .Select(path => ProfileDirectoryIdentity.ResolvePhysicalDirectory(path)).ToArray();
        var ancestors = targets.Select(target => new List<ProfileDirectoryIdentity> { target.Identity }).ToArray();
        for (int i = 0; i < targets.Length; i++)
            for (string? parent = Path.GetDirectoryName(targets[i].Path); parent != null; parent = Path.GetDirectoryName(parent))
                ancestors[i].Add(ProfileDirectoryIdentity.ResolvePhysicalDirectory(parent).Identity);

        var mounts = new Lazy<IReadOnlyList<LegacyMediaPosixFile.LinuxMountDirectory>>(() =>
            LegacyMediaPosixFile.ParseLinuxMountDirectories(File.ReadLines("/proc/self/mountinfo")));
        List<TrashProfileWarning> warnings = new();
        foreach (var other in profiles.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (ProfileRegistry.SamePath(other.Path, ProfileDirectory)
                || predecessor != null && ProfileRegistry.SamePath(other.Path, predecessor))
                continue;
            try
            {
                var physical = ProfileDirectoryIdentity.ResolvePhysicalDirectory(other.Path);
                if (current.Identity.SameDirectory(physical.Identity)
                    || predecessor != null && ProfileRegistry.SamePath(physical.Path, predecessor))
                    continue;

                bool shared = false;
                bool uncertain = false;
                Inspect(() => UsesFolder(physical.Path, recursive: true));
                Inspect(() => UsesFolder(global::MeowChan.Config.ReadForeignTrashDownloadPath(physical.Path), recursive: true));
                Inspect(() => FolderSourceCatalog.ReadForeignRoots(physical.Path)
                    .Any(source => UsesFolder(source.Path, source.IncludeSubfolders)));
                Inspect(() => StorageRelocationReferences.ReadForeignArchiveDirectories(physical.Path, token)
                    .Any(directory => UsesFolder(directory, recursive: true)));
                physical.Identity.EnsureMatches(physical.Path);
                if (shared || uncertain) warnings.Add(new(other.Name, Possible: !shared));

                void Inspect(Func<bool> check)
                {
                    if (shared) return;
                    try { shared = check(); }
                    catch (Exception error) when (CleanupEvidenceError(error)) { uncertain = true; }
                }
            }
            catch (Exception error) when (CleanupEvidenceError(error))
            {
                warnings.Add(new(other.Name, Possible: true));
            }
        }
        return warnings;

        bool UsesFolder(string folder, bool recursive)
        {
            if (targets.Any(target => Contains(folder, target.Path, recursive))) return true;
            try { _ = File.GetAttributes(folder); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                if (new DirectoryInfo(folder).LinkTarget != null) throw new InvalidDataException("A profile root is unresolved.");
                return false;
            }
            var resolved = ProfileDirectoryIdentity.ResolvePhysicalDirectory(folder);
            for (int i = 0; i < targets.Length; i++)
                if (Contains(resolved.Path, targets[i].Path, recursive)
                    || (recursive ? ancestors[i].Any(id => id.SameDirectory(resolved.Identity))
                        : targets[i].Identity.SameDirectory(resolved.Identity))
                    || (OperatingSystem.IsLinux() && LegacyMediaPosixFile.LinuxMountSharesDirectory(mounts.Value,
                        resolved.Path, targets[i].Path, recursive)))
                    return true;
            return false;
        }

        static bool Contains(string root, string path, bool recursive) =>
            StorageRelocationPaths.Equal(root, path) || recursive
                && Path.TrimEndingDirectorySeparator(path).StartsWith(Path.EndsInDirectorySeparator(root)
                    ? root : root + Path.DirectorySeparatorChar, ProfileRegistry.PathComparison);
    }

    private string? ReadUpgradePredecessor()
    {
        try
        {
            if (ProfileUpgrade.SnapshotFor(ProfileDirectory) is not { } path
                || ProfileManifest.Read(ProfileDirectory) is not { State: ProfileManifest.Ready } manifest)
                return null;
            var snapshot = ProfileSnapshot.Read(path);
            return snapshot.Version == ProfileSnapshot.UpgradeVersion && snapshot.Profile.ProfileId == manifest.ProfileId
                && snapshot.Profile.Generation == manifest.Generation ? snapshot.SourceDirectory : null;
        }
        catch (Exception error) when (CleanupEvidenceError(error)) { return null; }
    }
}

internal sealed class LegacyTrashRefusal(string textKey, string? profile = null) : IOException(textKey)
{
    internal string LocalizedMessage => profile == null ? Localization.Texts.T(textKey) : Localization.Texts.T(textKey, profile);
}
