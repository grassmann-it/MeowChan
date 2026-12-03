using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>A frozen, reviewable inventory of media files belonging to selected archived threads.</summary>
internal sealed class ArchiveFilesPlan
{
    internal ArchiveFilesPlan(string profileDirectory, IReadOnlyList<ArchiveDirectoryPlan> directories)
        => (ProfileDirectory, Directories) = (profileDirectory, directories);
    public string ProfileDirectory { get; }
    public IReadOnlyList<ArchiveDirectoryPlan> Directories { get; }
    public int OwnedFileCount => Directories.Sum(directory => directory.OwnedFileCount);
    public long OwnedBytes => Directories.Sum(directory => directory.OwnedBytes);
    public bool HasBlockers => Directories.Any(directory => directory.Blocker != null);
}

internal sealed class ArchiveDirectoryPlan
{
    internal ArchiveDirectoryPlan(string directory, string? generation, IReadOnlyList<ArchiveOwnedFile> files,
        IReadOnlyList<string> leftovers, string? blocker, IReadOnlyList<string>? assetSha256 = null,
        ArchiveDeletionLocation? location = null)
        => (Directory, Generation, Files, Leftovers, Blocker, AssetSha256, Location) =
            (directory, generation, files, leftovers, blocker, assetSha256 ?? Array.Empty<string>(), location);
    public string Directory { get; }
    internal string? Generation { get; }
    internal IReadOnlyList<ArchiveOwnedFile> Files { get; }
    public IReadOnlyList<string> Leftovers { get; }
    public string? Blocker { get; }
    public IReadOnlyList<string> AssetSha256 { get; }
    internal ArchiveDeletionLocation? Location { get; }
    public int OwnedFileCount => Files.Count;
    public long OwnedBytes => Files.Sum(file => file.Length);
}

internal sealed record ArchiveDeletionLocation(string Anchor, string Identity, string? RootIdentity, bool Missing);

internal sealed record ArchiveDeletionStorage(string ConfiguredRoot, DownloadRootBinding? Root,
    IReadOnlyDictionary<string, string> RegisteredDirectories, IReadOnlySet<string> PreviouslyMaterialized,
    IReadOnlyDictionary<string, HashSet<string>> ExpectedVolumes, IReadOnlySet<string>? PreviouslyWatched = null);

internal sealed record ArchiveOwnedFile(string Name, long Length, DateTime LastWriteUtc);

internal sealed record ArchiveDirectoryResult(string Directory, int DeletedFileCount, long DeletedBytes,
    IReadOnlyList<string> Leftovers, string? Error);

internal sealed class ArchiveFilesResult
{
    internal ArchiveFilesResult(IReadOnlyList<ArchiveDirectoryResult> directories) => Directories = directories;
    public IReadOnlyList<ArchiveDirectoryResult> Directories { get; }
    public int DeletedFileCount => Directories.Sum(directory => directory.DeletedFileCount);
    public long DeletedBytes => Directories.Sum(directory => directory.DeletedBytes);
    public bool HasErrors => Directories.Any(directory => directory.Error != null);
}

/// <summary>Deletes only manifest-owned media and exact MeowChan housekeeping names; never descends into a directory.</summary>
internal static class ArchiveDeletionFiles
{
    private const string CurrentManifest = ".meowchan-manifest.json";
    private const string LegacyManifest = ".ochan-manifest.json";
    private const string LeaseName = ".meowchan-store.lock";
    private const string LegacyLeaseName = ".ochan-store.lock";
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static async Task<ArchiveFilesPlan> PrepareAsync(IEnumerable<string> mediaDirectories,
        string profileDirectory, CancellationToken cancellationToken = default, ArchiveDeletionStorage? storage = null)
    {
        ArgumentNullException.ThrowIfNull(mediaDirectories);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        string profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileDirectory));
        HashSet<string> seen = new(PathComparer);
        List<ArchiveDirectoryPlan> plans = new();
        var reservations = LegacyTrashStore.ReadDirectoryReservations(profile);
        foreach (string input in mediaDirectories.Distinct(PathComparer))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory;
            try { directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input)); }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                plans.Add(new ArchiveDirectoryPlan(input, null, Array.Empty<ArchiveOwnedFile>(),
                    Array.Empty<string>(), exception.Message));
                continue;
            }
            if (seen.Add(directory))
                plans.Add(await PrepareDirectoryAsync(directory, profile, cancellationToken, storage, reservations).ConfigureAwait(false));
        }
        return new ArchiveFilesPlan(profile, new ReadOnlyCollection<ArchiveDirectoryPlan>(plans));
    }

    public static async Task<ArchiveFilesResult> DeleteAsync(ArchiveFilesPlan plan,
        CancellationToken cancellationToken = default, ArchiveDeletionStorage? storage = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        List<ArchiveDirectoryResult> results = new();
        foreach (ArchiveDirectoryPlan directoryPlan in plan.Directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = directoryPlan.Directory;
            if (directoryPlan.Blocker != null)
            {
                results.Add(new(directory, 0, 0, directoryPlan.Leftovers, directoryPlan.Blocker));
                continue;
            }
            try
            {
                VerifyLocation(directoryPlan, plan.ProfileDirectory, storage);
                using FileStream? lease = await AcquireLeaseAsync(directoryPlan, cancellationToken).ConfigureAwait(false);
                ArchiveDirectoryPlan fresh = await PrepareDirectoryAsync(directory, plan.ProfileDirectory,
                    cancellationToken, storage).ConfigureAwait(false);
                if (fresh.Blocker != null || fresh.Generation != directoryPlan.Generation ||
                    fresh.Location != directoryPlan.Location || !fresh.Files.SequenceEqual(directoryPlan.Files))
                {
                    results.Add(new(directory, 0, 0, fresh.Leftovers,
                        fresh.Blocker ?? "The media manifest or owned files changed after confirmation."));
                    continue;
                }
                int count = 0;
                long bytes = 0;
                string? error = null;
                // Publishable media goes first. Keep the manifest if any of those deletions fails.
                foreach (ArchiveOwnedFile file in directoryPlan.Files.Where(file => !IsHousekeeping(file.Name)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        VerifyLocation(directoryPlan, plan.ProfileDirectory, storage);
                        DeleteChecked(directory, file);
                        count++; bytes += file.Length;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                    { error = exception.Message; break; }
                }
                if (error == null)
                {
                    foreach (ArchiveOwnedFile file in directoryPlan.Files.Where(file => IsHousekeeping(file.Name)))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            VerifyLocation(directoryPlan, plan.ProfileDirectory, storage);
                            DeleteChecked(directory, file);
                            count++; bytes += file.Length;
                        }
                        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                        { error = exception.Message; break; }
                    }
                }
                // The live lease file must remain until its handle closes. It may leave a tiny
                // directory behind; it is never removed while another process may be waiting.
                results.Add(new(directory, count, bytes, fresh.Leftovers, error));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidDataException or ArgumentException)
            {
                results.Add(new(directory, 0, 0, directoryPlan.Leftovers, exception.Message));
            }
        }
        return new ArchiveFilesResult(new ReadOnlyCollection<ArchiveDirectoryResult>(results));
    }

    private static async Task<ArchiveDirectoryPlan> PrepareDirectoryAsync(string directory, string profile,
        CancellationToken cancellationToken, ArchiveDeletionStorage? storage, LegacyTrashDirectoryReservations? reservations = null)
    {
        try
        {
            reservations ??= LegacyTrashStore.ReadDirectoryReservations(profile);
            if (reservations.ContainsActive(directory))
                return new(directory, null, [], [], Localization.Texts.T("archive.delete.recycleReservation"));
            ArchiveDeletionLocation location = ReadLocation(directory, profile, storage);
            if (location.Missing)
                return new(directory, null, [], [], null, location: location);
            string[] paths = Directory.EnumerateFileSystemEntries(directory).ToArray();
            foreach (string path in paths)
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return new(directory, null, Array.Empty<ArchiveOwnedFile>(), Array.Empty<string>(),
                        "A media directory entry is a symbolic link or reparse point.");
            MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory, cancellationToken).ConfigureAwait(false);
            string[] names = paths.Select(Path.GetFileName).ToArray()!;
            bool hasCurrent = names.Contains(CurrentManifest, PathComparer);
            bool hasLegacy = names.Contains(LegacyManifest, PathComparer);
            if (hasCurrent && hasLegacy)
                return new(directory, null, Array.Empty<ArchiveOwnedFile>(), names, "Both media manifest formats are present.");
            if (snapshot.Status != MediaManifestStatus.Available)
            {
                string? blocker = paths.Any(path => !IsLease(Path.GetFileName(path)))
                    ? "The media manifest is missing or invalid; directory ownership cannot be verified." : null;
                return new(directory, null, Array.Empty<ArchiveOwnedFile>(), names, blocker, location: location);
            }
            HashSet<string> owned = new(PathComparer);
            HashSet<string> hashes = new(StringComparer.Ordinal);
            for (int offset = 0; offset < snapshot.Count; offset += 500)
                foreach (MediaAssetReference asset in snapshot.GetPage(offset, 500))
                {
                    owned.Add(Path.GetFileName(asset.Path));
                    if (asset.Sha256.Length == 64 && asset.Sha256.All(char.IsAsciiHexDigit))
                        hashes.Add(asset.Sha256.ToLowerInvariant());
                }
            owned.Add(hasCurrent ? CurrentManifest : LegacyManifest);
            foreach (string name in names)
                if (IsKnownTemporary(name)) owned.Add(name);
            var purgedNames = reservations.PurgedNames(directory);
            List<ArchiveOwnedFile> files = new();
            List<string> leftovers = new();
            foreach (string path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = Path.GetFileName(path);
                if (IsLease(name)) continue;
                if (!owned.Contains(name) || purgedNames.Contains(name) || Directory.Exists(path))
                { leftovers.Add(name); continue; }
                FileInfo info = new(path);
                files.Add(new(name, info.Length, info.LastWriteTimeUtc));
            }
            return new(directory, snapshot.Generation, new ReadOnlyCollection<ArchiveOwnedFile>(files),
                new ReadOnlyCollection<string>(leftovers), null,
                new ReadOnlyCollection<string>(hashes.OrderBy(hash => hash, StringComparer.Ordinal).ToArray()), location);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException)
        { return new(directory, null, Array.Empty<ArchiveOwnedFile>(), Array.Empty<string>(), exception.Message); }
    }

    private static void DeleteChecked(string directory, ArchiveOwnedFile file)
    {
        string path = Path.Combine(directory, file.Name);
        FileInfo current = new(path);
        if (!current.Exists || (current.Attributes & FileAttributes.ReparsePoint) != 0 ||
            current.Length != file.Length || current.LastWriteTimeUtc != file.LastWriteUtc)
            throw new InvalidDataException($"The media file '{file.Name}' changed after confirmation.");
        File.Delete(path);
    }

    internal static void VerifyLocation(ArchiveDirectoryPlan plan, string profile, ArchiveDeletionStorage? storage)
    {
        if (plan.Blocker != null) throw new InvalidDataException(plan.Blocker);
        if (plan.Location == null || plan.Location != ReadLocation(plan.Directory, profile, storage))
            throw StorageUnavailable();
    }

    private static ArchiveDeletionLocation ReadLocation(string directory, string profile, ArchiveDeletionStorage? storage)
    {
        string full = Path.GetFullPath(directory);
        string root = Path.GetPathRoot(full)!;
        if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), PathComparison)
            || string.Equals(full, profile, PathComparison)
            || profile.StartsWith(full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, PathComparison))
            throw new InvalidDataException("A media directory cannot be a filesystem root, profile, or profile ancestor.");
        // Check parents before their children, so a detached or dangling mount
        // alias never turns into apparent absence on a reachable parent volume.
        var components = new Stack<string>();
        for (string? cursor = full; cursor != null; cursor = Path.GetDirectoryName(cursor)) components.Push(cursor);
        string? anchor = null;
        while (components.TryPop(out string? cursor))
        {
            FileAttributes attributes;
            try { attributes = RegularProfileFile.GetEntryAttributes(cursor); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { break; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new InvalidDataException("A media directory path contains a file, symbolic link or reparse point.");
            anchor = cursor;
        }
        if (anchor == null) throw StorageUnavailable();
        bool missing = !PathComparer.Equals(anchor, full);
        ProfileDirectoryIdentity identity = ProfileDirectoryIdentity.Capture(anchor);
        string? configuredRoot = storage != null && AtOrBelow(full, storage.ConfiguredRoot) ? storage.ConfiguredRoot : null;
        DownloadRootBinding? binding = storage?.Root is { } stored && AtOrBelow(full, stored.Path) ? stored : null;
        string? rootIdentity = null;
        if (configuredRoot != null)
        {
            if (!AtOrBelow(anchor, configuredRoot)) throw StorageUnavailable();
            rootIdentity = ProfileDirectoryIdentity.Capture(configuredRoot).RelocationToken;
        }
        bool knownTargetVolume = false;
        bool confirmedRootVolume = false;
        if (binding != null && DownloadVolumeIdentity.Read(binding.Path, requireExistingDirectory: true) != binding.Volume)
            throw StorageUnavailable();
        if (storage?.ExpectedVolumes.TryGetValue(full, out HashSet<string>? expected) == true)
        {
            if (expected.Count != 1 || !expected.Contains(DownloadVolumeIdentity.Read(anchor, requireExistingDirectory: true) ?? ""))
                throw StorageUnavailable();
            knownTargetVolume = true;
        }
        else if (binding != null)
        {
            if (DownloadVolumeIdentity.Read(anchor, requireExistingDirectory: true) != binding.Volume)
                throw StorageUnavailable();
            confirmedRootVolume = true;
        }

        string? registered = null;
        bool hasRegistration = storage?.RegisteredDirectories.TryGetValue(full, out registered) == true;
        if (hasRegistration && (missing || string.IsNullOrEmpty(registered)
            || !identity.MatchesRelocationToken(registered, knownTargetVolume || confirmedRootVolume)))
            throw StorageUnavailable();
        bool previouslyMaterialized = storage?.PreviouslyMaterialized.Contains(full) == true;
        bool previouslyWatched = storage?.PreviouslyWatched?.Contains(full) == true;
        bool hasStorageEvidence = confirmedRootVolume && !previouslyMaterialized && !previouslyWatched
            || knownTargetVolume || hasRegistration
            || AtOrBelow(anchor, profile)
            && identity.Key.Device == ProfileDirectoryIdentity.Capture(profile).Key.Device;
        if (!hasStorageEvidence || missing && previouslyMaterialized)
            throw StorageUnavailable();
        return new(anchor, identity.RelocationToken, rootIdentity, missing);
    }

    private static bool AtOrBelow(string path, string parent) => PathComparer.Equals(path, parent)
        || path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar, PathComparison);

    private static InvalidDataException StorageUnavailable() => new(
        "The original media storage is unavailable or changed. Reconnect the original storage and review the deletion again.");

    private static bool IsLease(string name) => name == LeaseName || name == LegacyLeaseName;
    private static bool IsHousekeeping(string name) => name is CurrentManifest or LegacyManifest || IsKnownTemporary(name);
    private static bool IsKnownTemporary(string name)
        => HasGuidTemporary(name, ".meowchan-media-") || HasGuidTemporary(name, ".meowchan-manifest-");
    private static bool HasGuidTemporary(string name, string prefix)
        => name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".part", StringComparison.Ordinal)
            && Guid.TryParseExact(name.AsSpan(prefix.Length, name.Length - prefix.Length - 5), "N", out _);

    private static async Task<FileStream?> AcquireLeaseAsync(ArchiveDirectoryPlan plan, CancellationToken token)
    {
        if (plan.Location!.Missing) return null;
        string path = Path.Combine(plan.Directory, LeaseName);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The media lease path is a symbolic link.");
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when (elapsed.Elapsed < TimeSpan.FromSeconds(30) &&
                (exception.HResult == unchecked((int)0x80070020) ||
                 OperatingSystem.IsLinux() && exception.HResult == 11 ||
                 OperatingSystem.IsMacOS() && exception.HResult == 35))
            { await Task.Delay(50, token).ConfigureAwait(false); }
        }
    }
}
