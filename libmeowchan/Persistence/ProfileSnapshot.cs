using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using MeowChan.Archive;

namespace MeowChan.Persistence;

internal sealed record ProfileSnapshotFile(string Name, long Length, string Sha256, DateTime? LastWriteUtc = null);
internal sealed record ProfileExternalMedia(string Root, ProfileSnapshotFile[] Files, string[]? Directories = null,
    string[]? SelectedNames = null, string? PhysicalRoot = null);

internal sealed record ResolvedProfileDownloadRoot(string Path, string Link, ProfileDirectoryIdentity Identity);

internal sealed record ProfileMediaSelection(string Root, string[]? Names = null, ResolvedProfileDownloadRoot? ResolvedRoot = null)
{
    internal string? PhysicalRoot => ResolvedRoot?.Path;
}

internal sealed class ProfileCopySpaceException(string message, long requiredBytes, long availableBytes) : IOException(message)
{
    internal long RequiredBytes { get; } = requiredBytes;
    internal long AvailableBytes { get; } = availableBytes;
}

internal sealed class ProfileRestoreOverlapException()
    : IOException("Restore the snapshot outside the original and working profile directories.");

internal sealed class ProfileLinkedEntryException(string path)
    : IOException($"The profile contains a symbolic link or reparse point at '{path}'.")
{
    internal string Path { get; } = path;
}

internal sealed class ProfileDownloadRootUnavailableException(string path, Exception error)
    : IOException($"The linked download folder '{path}' could not be resolved or accessed.", error)
{
    internal string Path { get; } = path;
}

internal readonly record struct ProfileCopyOperation(Action<string, long>? Progress, IProfileCopyAccess? CopyAccess,
    CancellationToken Token)
{
    internal void Report(string path, long bytes = 0)
    {
        Progress?.Invoke(path, bytes);
        Token.ThrowIfCancellationRequested();
    }

    internal void Verify(string path, ProfileSnapshotFile file)
    {
        FileStream? input = null;
        try
        {
            input = RegularProfileFile.OpenRead(path);
            if (input.Length != file.Length || !string.Equals(Hash(path, input), file.Sha256, StringComparison.Ordinal))
                throw new InvalidDataException($"The profile snapshot checksum failed for '{file.Name}'.");
        }
        finally { input?.Dispose(); }
    }

    private string Hash(string path, FileStream input)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Transfer(path, input, hash, null);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal string Copy(string source, string destination, long length)
    {
        using FileStream input = RegularProfileFile.OpenRead(source);
        if (input.Length != length) throw new InvalidDataException("A profile file changed length during the snapshot.");
        using FileStream output = new(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Transfer(source, input, null, output);
        if (output.Length != length) throw new InvalidDataException("A profile file changed length during the snapshot.");
        output.Flush(flushToDisk: true);
        output.Position = 0;
        return Hash(destination, output);
    }

    private void Transfer(string path, FileStream input, IncrementalHash? hash, FileStream? output)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            Report(path);
            int count;
            while ((count = input.Read(buffer)) != 0)
            {
                hash?.AppendData(buffer, 0, count);
                output?.Write(buffer, 0, count);
                Report(path, input.Position);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}

internal sealed record ProfileSnapshot(int Version, string SourceDirectory, DateTimeOffset CreatedUtc,
    ProfileManifest Profile, string[] Directories, ProfileSnapshotFile[] Files, ProfileExternalMedia? ExternalMedia = null,
    string? LegacyDownloads = null, ProfileExternalMedia[]? ManagedMedia = null, int MediaRelocationVersion = 0,
    Dictionary<string, string>? SettingsDownloadRoots = null, Dictionary<string, JsonNode?>? SettingsDownloadValues = null,
    string[]? ExcludedMediaLinks = null, Dictionary<string, string>? ExcludedMediaReferences = null,
    Dictionary<string, string>? MediaRootAliases = null)
{
    private readonly record struct InventoryFile(string Name, long Length, DateTime LastWriteUtc);
    internal const string FileName = "snapshot.json";
    internal const string DataName = "data";
    internal const int UpgradeVersion = 2;
    internal const int ManualVersion = 1;
    private const string MediaName = "media";
    private static readonly char[] InvalidNameCharacters = Path.GetInvalidFileNameChars();
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
    internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false };

    internal static ProfileSnapshot CaptureManual(ProfileLease source, string destination, ProfileManifest profile,
        Func<string, long>? availableBytes, ProfileCopyOperation operation)
    {
        return source.RunExclusive(() =>
        {
            source.EnsureDirectoryIdentity();
            string root = source.ProfileDirectory;
            var tree = Inventory(root, operation, excludeRequestMetadata: true);
            if ((availableBytes ?? FreeSpace)(destination) / 2 < tree.Files.Sum(file => file.Length))
                throw new IOException("There is insufficient space for the profile snapshot and its trial restore.");

            ProfileSnapshotFile[] copied = CaptureTree(root, Path.Combine(destination, DataName), tree, operation);
            VerifyInventory(root, tree.Directories, copied, operation, excludeRequestMetadata: true);
            source.EnsureDirectoryIdentity();
            return new ProfileSnapshot(ManualVersion, root, DateTimeOffset.UtcNow, profile, tree.Directories, copied);
        });
    }

    internal static ProfileSnapshot CaptureUpgrade(ProfileLease source, string destination, ProfileManifest profile,
        string legacyDownloads, Func<string, long>? availableBytes, ProfileCopyOperation operation,
        Dictionary<string, ResolvedProfileDownloadRoot>? resolvedDownloadRoots = null, Func<string, string>? mediaReferenceLookup = null)
    {
        return source.RunExclusive(() =>
        {
            source.EnsureDirectoryIdentity();
            string root = source.ProfileDirectory;
            // Like 1.1.3 and the base: an upgrade keeps every regular profile file, including a stray backup-request name.
            var profileTree = Inventory(root, operation);
            var (selections, settingsDownloadRoots, settingsDownloadValues, references, aliases) =
                ProfileMediaRelocation.ManagedRoots(root, legacyDownloads, resolvedDownloadRoots, mediaReferenceLookup, operation.Token);
            foreach (var selection in selections)
                if (selection.PhysicalRoot is { } physical && OverlapsDirectory(physical, destination))
                    throw new InvalidDataException($"The linked download folder '{selection.Root}' resolves to '{physical}', which overlaps the snapshot directory.");
            var mediaTrees = selections.Select(selection => InventoryMedia(selection, operation)).ToArray();
            var excluded = new HashSet<string>(PathComparer);
            long bytes = profileTree.Files.Sum(file => file.Length);
            foreach (var tree in mediaTrees) bytes = checked(bytes + tree.Files.Sum(file => file.Length));
            long free = (availableBytes ?? FreeSpace)(destination);
            if (free / 2 < bytes)
                throw new ProfileCopySpaceException("There is insufficient space for the profile snapshot and its working copy.",
                    checked(bytes * 2), free);

            ProfileSnapshotFile[] copied = CaptureTree(root, Path.Combine(destination, DataName), profileTree, operation);
            var media = new ProfileExternalMedia[selections.Length];
            for (int index = 0; index < selections.Length; index++)
            {
                var tree = mediaTrees[index];
                var selection = selections[index];
                var files = CaptureTree(selection.PhysicalRoot ?? selection.Root, MediaTree(destination, index),
                    (tree.Directories, tree.Files), operation);
                media[index] = new(selection.Root, files, tree.Directories, selection.Names, selection.PhysicalRoot);
                var current = InventoryMedia(selection, operation);
                if (!tree.Directories.SequenceEqual(current.Directories) || !tree.Files.SequenceEqual(current.Files)
                    || !tree.Links.SetEquals(current.Links))
                    throw new InvalidDataException("The media inventory changed during the snapshot.");
                excluded.UnionWith(tree.Links);
            }
            VerifyInventory(root, profileTree.Directories, copied, operation);
            var excludedReferences = excluded.Count == 0 ? null : CaptureExcludedMediaReferences(references, excluded,
                selections, aliases, mediaReferenceLookup, operation.Token);
            source.EnsureDirectoryIdentity();
            return new ProfileSnapshot(UpgradeVersion, root, DateTimeOffset.UtcNow, profile, profileTree.Directories,
                copied, LegacyDownloads: legacyDownloads, ManagedMedia: media, MediaRelocationVersion: 1,
                SettingsDownloadRoots: settingsDownloadRoots, SettingsDownloadValues: settingsDownloadValues,
                ExcludedMediaLinks: excluded.Count == 0 ? null : excluded.Order(StringComparer.Ordinal).ToArray(),
                ExcludedMediaReferences: excludedReferences, MediaRootAliases: aliases.Count == 0 ? null : aliases);
        });
    }

    private static Dictionary<string, string> CaptureExcludedMediaReferences(IEnumerable<string> references, HashSet<string> excluded,
        ProfileMediaSelection[] selections, Dictionary<string, string> aliases, Func<string, string>? lookup, CancellationToken token)
    {
        var followedRoots = selections.Where(selection => selection.PhysicalRoot is not null)
            .ToDictionary(selection => selection.Root, selection => selection.PhysicalRoot!, PathComparer);
        var linkIdentities = new Dictionary<(long Device, long Inode), string>();
        foreach (string link in excluded)
        {
            token.ThrowIfCancellationRequested();
            if (RegularProfileFile.GetUnixLinkIdentity(link) is { } identity) linkIdentities.TryAdd(identity, link);
        }

        var result = new Dictionary<string, string>(PathComparer);
        foreach (string reference in references)
        {
            token.ThrowIfCancellationRequested();
            string? physicalRoot = null;
            string canonical = ProfileMediaRelocation.ApplyRootAliases(aliases, reference);
            string? logicalRoot = canonical;
            for (; logicalRoot is not null; logicalRoot = Path.GetDirectoryName(logicalRoot))
                if (followedRoots.TryGetValue(logicalRoot, out physicalRoot)) break;
            string candidate = physicalRoot is null ? canonical
                : Path.GetFullPath(Path.GetRelativePath(logicalRoot!, canonical), physicalRoot);
            if (FindLinkedEntry(candidate, lookup) is not { } link) continue;
            // On a case-insensitive Unix volume, the indexed spelling can differ from the directory scan.
            // Match the link entry itself. Looking up anything below it could access an offline target.
            if (RegularProfileFile.GetUnixLinkIdentity(lookup?.Invoke(link) ?? link) is { } id
                && linkIdentities.TryGetValue(id, out string? known))
                result.TryAdd(reference, known);
            else if (excluded.TryGetValue(link, out known)) result.TryAdd(reference, known);
        }
        return result;
    }

    private static (string[] Directories, List<InventoryFile> Files, HashSet<string> Links) InventoryMedia(
        ProfileMediaSelection selection, ProfileCopyOperation operation)
    {
        var links = new HashSet<string>(PathComparer);
        string root = selection.PhysicalRoot ?? selection.Root;
        if (selection.ResolvedRoot is { } resolved)
            RequirePhysicalDownloadRoot(selection.Root, resolved);
        else if (FindLinkedEntry(root) is { } linkedRoot)
        {
            links.Add(linkedRoot);
            return ([], [], links);
        }
        else if (!MediaRootExists(root)) return ([], [], links);
        if (selection.Names is null)
        {
            var tree = Inventory(root, operation, mediaLinks: links);
            return (tree.Directories, tree.Files, links);
        }
        List<InventoryFile> files = [];
        foreach (string name in selection.Names)
        {
            string path = SafeChildPath(selection.Root, name);
            operation.Report(path);
            if (FindLinkedEntry(path) is { } linked)
            {
                links.Add(linked);
                continue;
            }
            try
            {
                using FileStream stream = RegularProfileFile.OpenRead(path);
                files.Add(new(name, stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle)));
            }
            catch (FileNotFoundException) { } // A planned download or optional manifest can be absent.
        }
        return ([], files, links);
    }

    internal static ResolvedProfileDownloadRoot? ResolveDownloadRoot(string root, string source)
    {
        ResolvedProfileDownloadRoot resolved;
        try
        {
            if (FindLinkedEntry(root) is not { } link) return null;
            (string physical, ProfileDirectoryIdentity identity) = ProfileDirectoryIdentity.ResolvePhysicalDirectory(root);
            resolved = new(physical, link, identity);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            throw new ProfileDownloadRootUnavailableException(root, error);
        }

        RequirePhysicalDownloadRoot(root, resolved);
        if (Path.GetDirectoryName(resolved.Path) is null || OverlapsDirectory(resolved.Path, source))
            throw new InvalidDataException($"The linked download folder '{root}' resolves to '{resolved.Path}', which overlaps the source profile or is a filesystem root.");
        return resolved;
    }

    internal static bool IsDownloadRootAlias(string path, ResolvedProfileDownloadRoot root, Func<string, string>? lookup)
    {
        try
        {
            if (FindLinkedEntry(path, lookup) is not { } link
                || RegularProfileFile.GetUnixLinkIdentity(lookup?.Invoke(link) ?? link) is not { } alias
                || RegularProfileFile.GetUnixLinkIdentity(root.Link) != alias)
                return false;
            return root.Identity.SameDirectory(ProfileDirectoryIdentity.Capture((lookup?.Invoke(path) ?? path) + "/."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ProfileDownloadRootUnavailableException(path, error);
        }
    }

    private static void RequirePhysicalDownloadRoot(string root, ResolvedProfileDownloadRoot resolved)
    {
        try
        {
            if (FindLinkedEntry(resolved.Path) is not null)
                throw new InvalidDataException($"The physical download directory '{resolved.Path}' contains a link.");
            resolved.Identity.EnsureMatches(resolved.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ProfileDownloadRootUnavailableException(root, error);
        }
    }

    private static ProfileSnapshotFile[] CaptureTree(string root, string destination,
        (string[] Directories, List<InventoryFile> Files) tree, ProfileCopyOperation operation)
    {
        Directory.CreateDirectory(destination);
        foreach (string directory in tree.Directories)
        {
            operation.Token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Child(destination, directory));
        }
        var copied = new ProfileSnapshotFile[tree.Files.Count];
        for (int index = 0; index < copied.Length; index++)
        {
            var (name, length, lastWriteUtc) = tree.Files[index];
            string hash = operation.Copy(Child(root, name), Child(destination, name), length);
            copied[index] = new(name, length, hash, lastWriteUtc);
        }
        VerifyFiles(root, copied, operation);
        return copied;
    }

    private static bool MediaRootExists(string path)
    {
        FileAttributes attributes;
        try { attributes = RegularProfileFile.GetEntryAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if ((attributes & FileAttributes.Directory) == 0)
            throw new InvalidDataException("A managed media root is a file.");
        return true;
    }

    private static string MediaTree(string snapshotDirectory, int index) =>
        Path.Combine(snapshotDirectory, MediaName, index.ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal void Write(string directory) => PublishJson(Path.Combine(directory, FileName), this, Json);

    internal static ProfileSnapshot Read(string directory)
    {
        ArchiveExportMetadataFile.RejectLinks(directory);
        using FileStream file = RegularProfileFile.OpenRead(Path.Combine(directory, FileName));
        ProfileSnapshot? snapshot;
        try { snapshot = JsonSerializer.Deserialize<ProfileSnapshot>(file, Json); }
        catch (JsonException error) { throw new InvalidDataException("The profile snapshot index is damaged.", error); }
        if (snapshot is null || snapshot.Version is not (ManualVersion or UpgradeVersion) || string.IsNullOrWhiteSpace(snapshot.SourceDirectory)
            || !Path.IsPathFullyQualified(snapshot.SourceDirectory)
            || snapshot.Profile is null || snapshot.Profile.ProfileId == Guid.Empty || snapshot.Profile.Generation == Guid.Empty
            || snapshot.Directories is null || snapshot.Files is null
            || !ValidFiles(snapshot.Files)
            || snapshot.ExternalMedia is { } external && !ValidMedia(external)
            || snapshot.Version == UpgradeVersion && (snapshot.ExternalMedia is not null
                || snapshot.LegacyDownloads is null || !Path.IsPathFullyQualified(snapshot.LegacyDownloads)
                || snapshot.SettingsDownloadRoots?.Values.Any(root => string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) == true
                || snapshot.ManagedMedia is null || snapshot.ManagedMedia.Any(media => !ValidMedia(media) || media.Directories is null)
                || snapshot.MediaRootAliases?.Any(entry => !Path.IsPathFullyQualified(entry.Key)
                    || string.IsNullOrWhiteSpace(entry.Value) || !Path.IsPathFullyQualified(entry.Value)) == true
                || snapshot.ExcludedMediaLinks?.Any(path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) == true
                || snapshot.ExcludedMediaReferences?.Any(entry => !Path.IsPathFullyQualified(entry.Key)
                    || string.IsNullOrWhiteSpace(entry.Value) || !Path.IsPathFullyQualified(entry.Value)) == true))
            throw new InvalidDataException("The profile snapshot index is invalid.");
        return snapshot;
    }

    private static bool ValidFiles(ProfileSnapshotFile[]? files) =>
        files is not null && files.All(entry => entry is not null && entry.Length >= 0
            && entry.Sha256 is { Length: 64 } && entry.Sha256.All(Uri.IsHexDigit));

    private static bool ValidMedia(ProfileExternalMedia? media) => media is not null
        && !string.IsNullOrWhiteSpace(media.Root) && Path.IsPathFullyQualified(media.Root) && ValidFiles(media.Files)
        && (media.PhysicalRoot is null || media.SelectedNames is null && Path.IsPathFullyQualified(media.PhysicalRoot));

    internal void Restore(string snapshotDirectory, string destination, Action<string, long>? progress = null, CancellationToken token = default)
    {
        string target = ProfileLease.NormalizeDirectory(destination);
        ArchiveExportMetadataFile.RejectLinks(target);
        string? generation = Path.GetDirectoryName(ProfileLease.NormalizeDirectory(snapshotDirectory));
        if (Overlaps(SourceDirectory, target) || generation is not null && Overlaps(generation, target)
            || ManagedMedia?.Any(media => media.SelectedNames is null ? Overlaps(media.Root, target)
                || media.PhysicalRoot is { } physical && Overlaps(physical, target)
                : media.SelectedNames.Any(name => Overlaps(SafeChildPath(media.Root, name), target))) == true)
            throw new ProfileRestoreOverlapException();
        ProfileCopyOperation operation = new(progress, null, token);
        long bytes = Files.Sum(file => file.Length);
        foreach (var media in ManagedMedia ?? []) bytes = checked(bytes + media.Files.Sum(file => file.Length));
        long free = FreeSpace(Path.GetDirectoryName(target)!);
        if (free < bytes)
            throw new ProfileCopySpaceException("There is insufficient space to restore the profile snapshot.", bytes, free);
        if (Version == ManualVersion) VerifyExternalMedia(snapshotDirectory, operation);
        RestoreData(snapshotDirectory, target, operation, rebindPaths: Version == UpgradeVersion);
    }

    internal void RestoreData(string snapshotDirectory, string target, ProfileCopyOperation operation, bool rebindPaths = false,
        string? privateStagingParent = null)
    {
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException("The profile restore requires a fresh directory.");
        string staging = target + ".pending-" + Guid.NewGuid().ToString("N");
        try
        {
            CreatePrivateDirectory(staging, snapshotDirectory, privateStagingParent, operation.CopyAccess);
            CopyTree(Path.Combine(snapshotDirectory, DataName), staging, Directories, Files, operation);
            if (rebindPaths) ProfileMediaRelocation.Apply(this, snapshotDirectory, staging, target, operation, restoring: true);
            operation.Token.ThrowIfCancellationRequested();
            Directory.Move(staging, target);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    internal void CopyMedia(string snapshotDirectory, int index, string destination, ProfileCopyOperation operation)
    {
        ProfileExternalMedia media = ManagedMedia![index];
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new InvalidDataException("The staged profile already contains the designated media directory.");
        CopyTree(MediaTree(snapshotDirectory, index), destination, media.Directories!, media.Files, operation);
    }

    private static void CopyTree(string source, string destination, string[] directories, ProfileSnapshotFile[] files, ProfileCopyOperation operation)
    {
        VerifyInventory(source, directories, files, operation);
        Directory.CreateDirectory(destination);
        if (FreeSpace(destination) < files.Aggregate(0L, (sum, file) => checked(sum + file.Length)))
            throw new IOException("There is insufficient space to restore the profile snapshot.");
        foreach (string directory in directories)
        {
            operation.Token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Child(destination, directory));
        }
        foreach (ProfileSnapshotFile file in files)
        {
            operation.Token.ThrowIfCancellationRequested();
            string hash = operation.Copy(Child(source, file.Name), Child(destination, file.Name), file.Length);
            if (!string.Equals(hash, file.Sha256, StringComparison.Ordinal))
                throw new InvalidDataException($"The profile snapshot checksum failed for '{file.Name}'.");
        }
        VerifyInventory(destination, directories, files, operation);
    }

    private static bool Overlaps(string first, string second)
    {
        static bool Contains(string parent, string child)
        {
            string relative = Path.GetRelativePath(parent, child);
            return !Path.IsPathRooted(relative) && relative != ".."
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        return Contains(first, second) || Contains(second, first);
    }

    private static bool OverlapsDirectory(string first, string second)
    {
        static bool HasDirectory(string path, string directory)
        {
            if (ProfileDirectoryIdentity.TryCapture(directory) is not { } identity) return false;
            for (string? parent = path; parent is not null; parent = Path.GetDirectoryName(parent))
                if (identity.Matches(parent)) return true;
            return false;
        }
        return Overlaps(first, second) || HasDirectory(first, second) || HasDirectory(second, first);
    }

    internal bool LegacyInventoryMatches(string directory, ProfileCopyOperation operation)
    {
        // A snapshot created before X06 may have recorded files with these names as payload.
        var inventory = Inventory(directory, operation,
            excludeRequestMetadata: !Files.Any(file => ProfileSnapshotRequest.IsRequestMetadata(file.Name)));
        // Older snapshots recorded only their completion time. For those, a newer timestamp is
        // evidence of a change. New snapshots can also detect a restored or backdated timestamp.
        return Directories.SequenceEqual(inventory.Directories) && Files.Length == inventory.Files.Count
            && Files.Zip(inventory.Files).All(pair => pair.First.Name == pair.Second.Name && pair.First.Length == pair.Second.Length
                && (pair.First.LastWriteUtc is { } saved ? saved == pair.Second.LastWriteUtc : pair.Second.LastWriteUtc <= CreatedUtc.UtcDateTime));
    }

    internal void VerifyData(string directory, ProfileCopyOperation operation = default) =>
        VerifyTree(Path.Combine(directory, DataName), Directories, Files, operation);

    private static void VerifyTree(string directory, string[] directories, ProfileSnapshotFile[] files, ProfileCopyOperation operation)
    {
        VerifyInventory(directory, directories, files, operation);
        VerifyFiles(directory, files, operation);
    }

    private static void VerifyInventory(string directory, string[] directories, ProfileSnapshotFile[] files,
        ProfileCopyOperation operation, bool excludeRequestMetadata = false)
    {
        var inventory = Inventory(directory, operation, excludeRequestMetadata);
        if (!directories.SequenceEqual(inventory.Directories)
            || !files.Select(file => (file.Name, file.Length)).SequenceEqual(inventory.Files.Select(file => (file.Name, file.Length))))
            throw new InvalidDataException("The profile snapshot inventory changed during verification.");
    }

    internal void VerifyExternalMedia(string snapshotDirectory, ProfileCopyOperation operation = default)
    {
        if (ExternalMedia is { } old) VerifyFiles(old.Root, old.Files, operation);
        if (ManagedMedia is not { } managed) return;
        VerifyMediaExclusions();
        for (int index = 0; index < managed.Length; index++)
        {
            ProfileExternalMedia media = managed[index];
            VerifyTree(MediaTree(snapshotDirectory, index), media.Directories!, media.Files, operation);
        }
    }

    internal HashSet<string> VerifyMediaExclusions()
    {
        var excluded = new HashSet<string>(ExcludedMediaLinks ?? [], PathComparer);
        if (ExcludedMediaReferences?.Values.Any(path => !excluded.Contains(path)) == true)
            throw new InvalidDataException("A media path refers to a link outside the excluded inventory.");
        if (excluded.Count == 0) return excluded;
        foreach (ProfileExternalMedia media in ManagedMedia!)
        {
            if (media.Directories!.Concat(media.Files.Select(file => file.Name))
                .Any(name => ProfileMediaRelocation.IncludesPath(excluded, SafeChildPath(media.PhysicalRoot ?? media.Root, name))))
                throw new InvalidDataException("The media inventory contains an excluded link or a descendant.");
        }
        return excluded;
    }

    private static void VerifyFiles(string directory, ProfileSnapshotFile[] files, ProfileCopyOperation operation)
    {
        foreach (ProfileSnapshotFile file in files)
        {
            operation.Token.ThrowIfCancellationRequested();
            operation.Verify(Child(directory, file.Name), file);
        }
    }

    private static (string[] Directories, List<InventoryFile> Files) Inventory(string root, ProfileCopyOperation operation,
        bool excludeRequestMetadata = false, HashSet<string>? mediaLinks = null)
    {
        List<string> directories = new();
        List<InventoryFile> files = new();
        foreach (var (entry, attributes) in EnumerateTree(root, operation, mediaLinks))
        {
            string name = Path.GetRelativePath(root, entry);
            if ((attributes & FileAttributes.Directory) != 0)
                directories.Add(name);
            else if (!(excludeRequestMetadata && ProfileSnapshotRequest.IsRequestMetadata(name)))
            {
                using FileStream stream = RegularProfileFile.OpenRead(entry);
                files.Add(new(name, stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle)));
            }
        }
        directories.Sort(StringComparer.Ordinal);
        files.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
        return (directories.ToArray(), files);
    }

    internal static void CheckProfileEntry(string path)
    {
        if (FindLinkedEntry(path) is { } linked) throw new ProfileLinkedEntryException(linked);
    }

    internal static void CheckProfileTree(string root, CancellationToken token)
    {
        foreach (var _ in EnumerateTree(root, new(null, null, token), mediaLinks: null)) { }
    }

    private static IEnumerable<(string Path, FileAttributes Attributes)> EnumerateTree(string root, ProfileCopyOperation operation,
        HashSet<string>? mediaLinks)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            operation.Token.ThrowIfCancellationRequested();
            CheckProfileEntry(directory);
            foreach (string entry in RegularProfileFile.EnumerateEntryPaths(directory))
            {
                operation.Report(entry);
                if (operation.Progress is not null) CheckProfileEntry(directory);
                FileAttributes attributes = RegularProfileFile.GetEntryAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (mediaLinks is null) throw new ProfileLinkedEntryException(entry);
                    mediaLinks.Add(entry);
                    continue;
                }
                if (directory == root && Path.GetFileName(entry) is ".meowchan-profile.lock" or ".ochan-profile.lock") continue;
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                yield return (entry, attributes);
            }
        }
    }

    // Inspect parents first, so looking up a descendant never requires resolving a known link.
    private static string? FindLinkedEntry(string path, Func<string, string>? lookup = null)
    {
        var entries = new Stack<string>();
        for (string? entry = path; entry is not null; entry = Path.GetDirectoryName(entry))
            entries.Push(entry);
        while (entries.TryPop(out string? entry))
        {
            try
            {
                if ((RegularProfileFile.GetEntryAttributes(lookup?.Invoke(entry) ?? entry) & FileAttributes.ReparsePoint) != 0)
                    return entry;
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        return null;
    }

    internal static string Child(string directory, string name)
    {
        string path = SafeChildPath(directory, name);
        if (FindLinkedEntry(path) is { } linked)
            throw new InvalidDataException($"The profile snapshot path contains a linked entry '{linked}'.");
        return path;
    }

    private static string SafeChildPath(string directory, string name)
    {
        if (string.IsNullOrEmpty(name) || Path.IsPathRooted(name) || name.Split(Separators).Any(
            part => part is "" or "." or ".." || part.IndexOfAny(InvalidNameCharacters) >= 0
                || OperatingSystem.IsWindows() && part[^1] is '.' or ' '))
            throw new InvalidDataException("The profile snapshot index contains an unsafe path.");
        return Path.Combine(directory, name);
    }

    internal static long FreeSpace(string path) => new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace;

    internal static void CreatePrivateDirectory(string path, string source, string? windowsStagingParent = null,
        IProfileCopyAccess? copyAccess = null)
    {
        if (copyAccess is null)
        {
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return;
            }
            copyAccess = WindowsProfileCopyAccess.Instance;
        }
        if (windowsStagingParent is null)
            ProfileCopyAccess.CreateVerified(source, path, copyAccess);
        else
            ProfileCopyAccess.CreateVerifiedChild(source, path, windowsStagingParent, copyAccess);
    }

    internal static void PublishJson<T>(string path, T value, JsonSerializerOptions options)
    {
        string pending = path + ".pending-" + Guid.NewGuid().ToString("N");
        try
        {
            using (FileStream file = new(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, value, options);
                file.Flush(flushToDisk: true);
            }
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }
}
