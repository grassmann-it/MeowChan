using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Favorites;
using MeowChan.Http;
using MeowChan.Lifecycle;
using MeowChan.Secrets;
using MeowChan.Storage;

namespace MeowChan.Persistence;

// Transformed snapshots retain the source length for legacy generation checks.
internal sealed record ProfileSnapshotFile(string Name, long Length, string Sha256, DateTime? LastWriteUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SourceLength = null);
internal sealed record ProfileExternalMedia(string Root, ProfileSnapshotFile[] Files, string[]? Directories = null,
    string[]? SelectedNames = null, string? PhysicalRoot = null);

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
    // Tests can simulate case-insensitive lookups on a case-sensitive volume.
    internal Func<string, ProfileDirectoryIdentity?>? CaptureEntryIdentity { get; init; }
    // Tests can exercise cross-volume restore without mounting filesystems.
    internal Func<string, string?>? ReadDownloadVolume { get; init; }
    internal Action<string>? BeforeBackupDirectoryFlushForTests { get; init; }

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

    internal string Hash(string path, FileStream input)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Transfer(path, input, hash, null);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal string Copy(string source, string destination, long length, byte[]? sanitized = null)
    {
        using FileStream input = RegularProfileFile.OpenRead(source);
        if (input.Length != length) throw new InvalidDataException("A profile file changed length during the snapshot.");
        using FileStream output = new(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        if (sanitized is null) Transfer(source, input, null, output);
        else
        {
            Report(source);
            output.Write(sanitized);
        }
        if (output.Length != (sanitized?.LongLength ?? length))
            throw new InvalidDataException("A profile file changed length during the snapshot.");
        output.Flush(flushToDisk: true);
        output.Position = 0;
        return Hash(destination, output);
    }

    private void Transfer(string path, FileStream input, IncrementalHash? hash, FileStream? output)
    {
        SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
        BandwidthLimiter? readLimit = IntegrityReadMeter.ReadLimit;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        long total = 0;
        try
        {
            Report(path);
            int count;
            while ((count = input.Read(buffer)) != 0)
            {
                Interlocked.Add(ref counters.DiskRead, count);
                total += count;
                readLimit?.ThrottleAsync(count, Token).GetAwaiter().GetResult();
                hash?.AppendData(buffer, 0, count);
                output?.Write(buffer, 0, count);
                Report(path, input.Position);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            IntegrityReadMeter.Add(total);
        }
    }
}

internal sealed record ProfileSnapshot(int Version, string SourceDirectory, DateTimeOffset CreatedUtc,
    ProfileManifest Profile, string[] Directories, ProfileSnapshotFile[] Files, ProfileExternalMedia? ExternalMedia = null,
    string? LegacyDownloads = null, ProfileExternalMedia[]? ManagedMedia = null, int MediaRelocationVersion = 0,
    Dictionary<string, string>? SettingsDownloadRoots = null, Dictionary<string, JsonNode?>? SettingsDownloadValues = null,
    string[]? ExcludedMediaLinks = null, Dictionary<string, string>? ExcludedMediaReferences = null,
    Dictionary<string, string>? MediaRootAliases = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LegacyWindowsWriterSid = null)
{
    private readonly record struct InventoryFile(string Name, long Length, DateTime LastWriteUtc);
    internal const string FileName = "snapshot.json";
    internal const string DataName = "data";
    internal const string GalleryFileMetadataName = "gallery-file-metadata.json";
    internal const int GalleryFileMetadataMaximumBytes = 8 * 1024 * 1024;
    internal const int UpgradeVersion = 2;
    internal const int ManualVersion = 1;
    private const string MediaName = "media";
    private static readonly char[] InvalidNameCharacters = Path.GetInvalidFileNameChars();
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
    internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false };

    internal static ProfileSnapshot CaptureManual(ProfileLease source, string destination, ProfileManifest profile,
        string legacyDownloads, Func<string, long>? availableBytes, ProfileCopyOperation operation)
    {
        return source.RunExclusive(() =>
        {
            source.EnsureDirectoryIdentity();
            // Manual snapshots omit the physical-profile journal. Do not freeze
            // a partially published switch before the host can replay it.
            if (new StorageRelocationJournal(source).Read()?.Current is { Switching: true })
                throw new InvalidDataException("The scheduled backup must wait for relocation recovery.");
            using IDisposable databases = source.DrainDatabaseSessions();
            var cleanupMetadata = ArchiveCleanupJournal.CheckManualBackup(source.ProfileDirectory, operation.Token);
            ManagedMediaDatabase.PrepareProfileCopy(source.ProfileDirectory, recover: true);
            LegacyTrashStore.PrepareProfileCopy(source.ProfileDirectory);
            new StorageRelocationOwnership(source).RevokeForProfileCopy();
            string root = source.ProfileDirectory;
            Dictionary<string, JsonElement> settingsValues = new(StringComparer.Ordinal);
            var excluded = ProfileMediaRelocation.ProfileMediaDirectories(root, legacyDownloads, settingsValues, operation.Token);
            var tree = Inventory(root, operation, excludeRequestMetadata: true, excludedDirectories: excluded,
                excludeAccounts: true, excludeTabResidue: true, excludeRelocationOwnership: true, cleanupMetadata: cleanupMetadata);
            if ((availableBytes ?? FreeSpace)(destination) / 2 < tree.Files.Sum(file => file.Length))
                throw new IOException("There is insufficient space for the profile snapshot and its trial restore.");

            ProfileSnapshotFile[] copied = CaptureProfileTree(root, Path.Combine(destination, DataName), tree, excluded, settingsValues,
                legacyDownloads, operation, excludeRequestMetadata: true, cleanupMetadata: cleanupMetadata);
            source.EnsureDirectoryIdentity();
            return new ProfileSnapshot(ManualVersion, root, DateTimeOffset.UtcNow, profile, tree.Directories, copied);
        });
    }

    internal static ProfileSnapshot CaptureUpgrade(ProfileLease source, string destination, ProfileManifest profile,
        string legacyDownloads, Func<string, long>? availableBytes, ProfileCopyOperation operation) =>
        source.RunExclusive(() => CaptureUpgrade(source.ProfileDirectory, source.EnsureDirectoryIdentity, destination,
            profile, legacyDownloads, availableBytes, operation));

    internal static ProfileSnapshot CaptureUpgrade(string root, Action verifySource, string destination, ProfileManifest profile,
        string legacyDownloads, Func<string, long>? availableBytes, ProfileCopyOperation operation)
    {
        using IDisposable drain = ProfileDatabaseGate.ForDirectory(root).Drain();
        verifySource();
        ManagedMediaDatabase.PrepareProfileCopy(root, recover: false);
        LegacyTrashStore.PrepareProfileCopy(root);
        // The upgrade source is never changed: a write-ahead log left in it is refused, not folded in.
        ProfileSqliteMaintenance.PrepareProfileCopy(root, recover: false, preserveRollbackJournal: true);
        // A current owner with a missing manifest is not a legacy source.
        // Copying its references without revocation could leave them releasable.
        if (StorageRelocationOwnership.ReadOwnerEpoch(root) is not null)
            throw new InvalidDataException("The profile still owns private relocation media; use a current-profile backup instead.");
        // Keep legacy profile payload even when it shares a name with a current backup request.
        Dictionary<string, JsonElement> settingsValues = new(StringComparer.Ordinal);
        var excluded = ProfileMediaRelocation.ProfileMediaDirectories(root, legacyDownloads, settingsValues, operation.Token);
        var tree = Inventory(root, operation, excludedDirectories: excluded, excludeAccounts: true, excludeTabResidue: true);
        long bytes = tree.Files.Sum(file => file.Length);
        long free = (availableBytes ?? FreeSpace)(destination);
        if (free / 2 < bytes)
            throw new ProfileCopySpaceException("There is insufficient space for the profile snapshot and its working copy.",
                checked(bytes * 2), free);

        ProfileSnapshotFile[] copied = CaptureProfileTree(root, Path.Combine(destination, DataName), tree, excluded, settingsValues,
            legacyDownloads, operation);
        string? legacyWriterSid = OperatingSystem.IsWindows()
            ? CaptureLegacyWriterSid(root, tree.Directories, copied, operation.Token) : null;
        verifySource();
        return new ProfileSnapshot(UpgradeVersion, root, DateTimeOffset.UtcNow, profile, tree.Directories, copied,
            LegacyDownloads: legacyDownloads, ManagedMedia: [], LegacyWindowsWriterSid: legacyWriterSid);
    }

    [SupportedOSPlatform("windows")]
    private static string CaptureLegacyWriterSid(string source, string[] directories, ProfileSnapshotFile[] files, CancellationToken token) =>
        WindowsProfileCopyAccess.CaptureLegacyWriterSid(source, directories.Concat(files.Select(file => file.Name)), token);

    private static ProfileSnapshotFile[] CaptureProfileTree(string root, string destination,
        (string[] Directories, List<InventoryFile> Files) tree, HashSet<string> excludedDirectories,
        Dictionary<string, JsonElement> settingsValues, string legacyDownloads, ProfileCopyOperation operation,
        bool excludeRequestMetadata = false, IReadOnlySet<string>? cleanupMetadata = null)
    {
        VerifyExclusions();
        Directory.CreateDirectory(destination);
        foreach (string directory in tree.Directories)
        {
            operation.Token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Child(destination, directory));
        }
        var replacements = BooruTabSnapshot.PrepareSnapshotFiles(root, tree.Files.Select(file => file.Name), operation);
        if (tree.Files.Exists(file => file.Name == BooruWatcherPauseFile.FileName))
        {
            if (BooruWatcherPauseFile.PrepareSnapshotFile(Path.Combine(root, BooruCatalogStore.FileName)) is { } pauses)
                replacements.Add(BooruWatcherPauseFile.FileName,
                    new(pauses.Source.LongLength, Convert.ToHexString(SHA256.HashData(pauses.Source)), pauses.Portable));
            else
            {
                // An older restore can leave a portable journal in the working profile. Export only
                // deadlines proven by its live catalog, while retaining the source inventory checks.
                string source = Path.Combine(root, BooruWatcherPauseFile.FileName);
                using FileStream input = RegularProfileFile.OpenRead(source);
                replacements.Add(BooruWatcherPauseFile.FileName,
                    new(input.Length, operation.Hash(source, input), BooruWatcherPauseFile.EmptySnapshotFile()));
            }
        }

        // The source is still verified against its original checksums.
        var copied = new ProfileSnapshotFile[tree.Files.Count];
        var originals = new ProfileSnapshotFile[tree.Files.Count];
        for (int index = 0; index < copied.Length; index++)
        {
            var (name, length, lastWriteUtc) = tree.Files[index];
            replacements.TryGetValue(name, out var replacement);
            if (replacement is not null && replacement.SourceLength != length)
                throw new InvalidDataException("The Booru document changed during the snapshot.");
            byte[]? sanitized = replacement?.Bytes;
            string hash = operation.Copy(Child(root, name), Child(destination, name), length, sanitized);
            originals[index] = new(name, length, replacement?.SourceHash ?? hash, lastWriteUtc);
            copied[index] = sanitized is null ? originals[index] : new(name, sanitized.LongLength, hash, lastWriteUtc, length);
        }
        VerifyDownloadPathUnchanged(settingsValues, ProfileMediaRelocation.ReadDownloadValues(destination));
        VerifyFiles(root, originals, operation);
        VerifyExclusions();
        VerifyInventory(root, tree.Directories, originals, operation, excludeRequestMetadata, excludedDirectories,
            excludeAccounts: true, excludeTabResidue: true, excludeRelocationOwnership: excludeRequestMetadata, cleanupMetadata: cleanupMetadata);
        return copied;

        void VerifyExclusions()
        {
            Dictionary<string, JsonElement> currentValues = new(StringComparer.Ordinal);
            var currentDirectories = ProfileMediaRelocation.ProfileMediaDirectories(root, legacyDownloads, currentValues, operation.Token);
            VerifyDownloadPathUnchanged(settingsValues, currentValues);
            if (!excludedDirectories.SetEquals(currentDirectories))
                throw new InvalidDataException("The configured profile media directories changed during the snapshot.");
        }
    }

    private static void VerifyDownloadPathUnchanged(Dictionary<string, JsonElement> captured, Dictionary<string, JsonElement> current)
    {
        foreach (string name in captured.Keys.Union(current.Keys, StringComparer.Ordinal))
            if (!captured.TryGetValue(name, out JsonElement before) || !current.TryGetValue(name, out JsonElement after)
                || !JsonElement.DeepEquals(before, after))
                throw new InvalidDataException($"DownloadPath in '{name}' changed during the profile snapshot.");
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
        finally
        {
            long read = file.Position;
            if (read > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
        }
        if (snapshot is null || snapshot.Version is not (ManualVersion or UpgradeVersion) || string.IsNullOrWhiteSpace(snapshot.SourceDirectory)
            || !Path.IsPathFullyQualified(snapshot.SourceDirectory)
            || snapshot.Profile is null || snapshot.Profile.ProfileId == Guid.Empty || snapshot.Profile.Generation == Guid.Empty
            || snapshot.Directories is null || snapshot.Files is null
            || !ValidFiles(snapshot.Files)
            || snapshot.ExternalMedia is { } external && !ValidMedia(external)
            || snapshot.Version == UpgradeVersion && (snapshot.LegacyDownloads is { } legacyDownloads
                    && !Path.IsPathFullyQualified(legacyDownloads)
                || snapshot.ManagedMedia is { Length: > 0 } && snapshot.LegacyDownloads is null
                || snapshot.SettingsDownloadRoots?.Values.Any(root => string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) == true
                || snapshot.ManagedMedia?.Any(media => !ValidMedia(media) || media.Directories is null) == true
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
            && (entry.SourceLength is null or >= 0) && entry.Sha256 is { Length: 64 } && entry.Sha256.All(Uri.IsHexDigit));

    private static bool ValidMedia(ProfileExternalMedia? media) => media is not null
        && !string.IsNullOrWhiteSpace(media.Root) && Path.IsPathFullyQualified(media.Root) && ValidFiles(media.Files)
        && (media.PhysicalRoot is null || media.SelectedNames is null && Path.IsPathFullyQualified(media.PhysicalRoot));

    internal void Restore(string snapshotDirectory, string destination, Action<string, long>? progress = null,
        Func<string, long>? availableBytes = null, CancellationToken token = default, bool forLegacy113 = false)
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
        long free = (availableBytes ?? FreeSpace)(Path.GetDirectoryName(target)!);
        if (free < bytes)
            throw new ProfileCopySpaceException("There is insufficient space to restore the profile snapshot.", bytes, free);
        if (Version == ManualVersion || ExternalMedia is not null) VerifyExternalMedia(snapshotDirectory, operation);
        // Older upgrades could store all relocated media inside data/ with an empty managed-media list.
        RestoreData(snapshotDirectory, target, operation, rebindPaths: Version == UpgradeVersion
            && (MediaRelocationVersion >= 1 || ExternalMedia is not null || ManagedMedia is { Length: > 0 }), forLegacy113: forLegacy113);
    }

    internal void RestoreData(string snapshotDirectory, string target, ProfileCopyOperation operation, bool rebindPaths = false,
        string? privateStagingParent = null, bool forLegacy113 = false)
    {
        if (forLegacy113 && Files.Any(file => BooruPendingContentStore.IsPublishedFence(file.Name)))
            throw new InvalidDataException("This snapshot contains unconfirmed Booru observations. Restore it with the current version; version 1.1.3 cannot enforce the pending fence.");
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException("The profile restore requires a fresh directory.");
        string staging = target + ".pending-" + Guid.NewGuid().ToString("N");
        try
        {
            if (forLegacy113 && OperatingSystem.IsWindows())
            {
                // Snapshot storage intentionally lacks WRITE_DAC. Use the access captured
                // from the original profile, or verify the source for older snapshots.
                string sid = LegacyWindowsWriterSid
                    ?? CaptureLegacyWriterSid(SourceDirectory, Directories, Files, operation.Token);
                WindowsProfileCopyAccess.CreateLegacyWriterDirectory(staging, sid);
            }
            else CreatePrivateDirectory(staging, snapshotDirectory, privateStagingParent, operation.CopyAccess);
            CopyTree(Path.Combine(snapshotDirectory, DataName), staging, Directories, Files, operation, normalizeTabState: true);
            string stagedCatalog = Path.Combine(staging, BooruCatalogStore.FileName);
            // CopyTree has verified the payload hash. Only a capture that transformed this entry
            // can authorize rebinding a portable journal. Older captures copied it as unknown data.
            BooruWatcherPauseFile.Generation? pauses = Files.Any(file =>
                file.Name == BooruWatcherPauseFile.FileName && file.SourceLength.HasValue)
                    ? BooruWatcherPauseFile.ReadPortable(stagedCatalog) : null;
            ManagedMediaDatabase.PrepareProfileCopy(staging, recover: false);
            LegacyTrashStore.PrepareProfileCopy(staging);
            // Snapshots hold single files; a log copied from elsewhere is folded in before anything opens the copy.
            ProfileSqliteMaintenance.PrepareProfileCopy(staging, recover: true);
            WorkStateStore.PrepareProfileCopy(staging);
            if (rebindPaths) ProfileMediaRelocation.Apply(this, snapshotDirectory, staging, target, operation, restoring: true);
            if (pauses is not null) BooruWatcherPauseFile.BindRestored(stagedCatalog, pauses, operation.Token);
            if (forLegacy113 && OperatingSystem.IsWindows()) WindowsProfileCopyAccess.VerifyLegacyWriterReplacement(staging);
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

    private static void CopyTree(string source, string destination, string[] directories, ProfileSnapshotFile[] files,
        ProfileCopyOperation operation, bool normalizeTabState = false)
    {
        VerifyInventory(source, directories, files, operation);
        var replacements = normalizeTabState ? BooruTabSnapshot.PrepareSnapshotFiles(source, files.Select(file => file.Name), operation) : null;
        Directory.CreateDirectory(destination);
        if (FreeSpace(destination) < files.Aggregate(0L, (sum, file) => checked(sum
                + (replacements?.GetValueOrDefault(file.Name)?.Bytes.LongLength ?? file.Length))))
            throw new IOException("There is insufficient space to restore the profile snapshot.");
        foreach (string directory in directories)
        {
            operation.Token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Child(destination, directory));
        }
        List<ProfileSnapshotFile> copied = new(files.Length);
        foreach (ProfileSnapshotFile file in files)
        {
            operation.Token.ThrowIfCancellationRequested();
            string path = Child(source, file.Name);
            if (normalizeTabState && IsLocalProfileResidue(file.Name))
            {
                operation.Verify(path, file);
                continue;
            }
            var replacement = replacements?.GetValueOrDefault(file.Name);
            if (replacement is not null && (file.Length != replacement.SourceLength || file.Sha256 != replacement.SourceHash))
                throw new InvalidDataException($"The profile snapshot checksum failed for '{file.Name}'.");
            string hash = operation.Copy(path, Child(destination, file.Name), file.Length, replacement?.Bytes);
            if (replacement is null && hash != file.Sha256)
                throw new InvalidDataException($"The profile snapshot checksum failed for '{file.Name}'.");
            copied.Add(replacement is null ? file : file with { Length = replacement.Bytes.LongLength, Sha256 = hash });
        }
        VerifyInventory(destination, directories, copied.ToArray(), operation);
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

    internal bool LegacyInventoryMatches(string directory, ProfileCopyOperation operation)
    {
        // A snapshot created before X06 may have recorded files with these names as payload.
        var excluded = ProfileMediaRelocation.ProfileMediaDirectories(directory, LegacyDownloads, token: operation.Token);
        var inventory = Inventory(directory, operation,
            excludeRequestMetadata: !Files.Any(file => ProfileSnapshotRequest.IsRequestMetadata(file.Name)),
            excludedDirectories: excluded,
            excludeAccounts: !Files.Any(file => BooruSecretReference.IsLocalProfileFile(file.Name)),
            excludeTabResidue: !Files.Any(file => IsLocalProfileResidue(file.Name)));
        // Earlier snapshots could include media directories in the profile payload itself.
        var captureEntry = operation.CaptureEntryIdentity ?? ProfileDirectoryIdentity.TryCaptureEntry;
        var identities = CaptureMediaDirectoryIdentities(excluded, captureEntry);
        HashSet<string> previouslyIncludedMedia = new(PathComparer);
        foreach (string name in Directories)
        {
            string path = SafeChildPath(directory, name);
            if (!ProfileMediaRelocation.IncludesPath(previouslyIncludedMedia, path)
                && IsExcludedMediaDirectory(directory, path, excluded, identities, captureEntry))
                previouslyIncludedMedia.Add(path);
        }
        string[] directories = Directories.Where(name =>
            !ProfileMediaRelocation.IncludesPath(previouslyIncludedMedia, SafeChildPath(directory, name))).ToArray();
        ProfileSnapshotFile[] files = Files.Where(file =>
            !ProfileMediaRelocation.IncludesPath(previouslyIncludedMedia, SafeChildPath(directory, file.Name))).ToArray();
        // Older snapshots recorded only their completion time. For those, a newer timestamp is
        // evidence of a change. New snapshots can also detect a restored or backdated timestamp.
        return directories.SequenceEqual(inventory.Directories) && files.Length == inventory.Files.Count
            && files.Zip(inventory.Files).All(pair => pair.First.Name == pair.Second.Name
                && (pair.First.SourceLength ?? pair.First.Length) == pair.Second.Length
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
        ProfileCopyOperation operation, bool excludeRequestMetadata = false, HashSet<string>? excludedDirectories = null,
        bool excludeAccounts = false, bool excludeTabResidue = false, bool excludeRelocationOwnership = false,
        IReadOnlySet<string>? cleanupMetadata = null)
    {
        var inventory = Inventory(directory, operation, excludeRequestMetadata, excludedDirectories, excludeAccounts,
            excludeTabResidue, excludeRelocationOwnership, cleanupMetadata);
        if (!directories.SequenceEqual(inventory.Directories)
            || !files.Select(file => (file.Name, file.Length)).SequenceEqual(inventory.Files.Select(file => (file.Name, file.Length))))
            throw new InvalidDataException("The profile snapshot inventory changed during verification.");
    }

    internal void VerifyExternalMedia(string snapshotDirectory, ProfileCopyOperation operation = default)
    {
        if (ExternalMedia is { } old) VerifyFiles(old.Root, old.Files, operation);
        if (ManagedMedia is not { Length: > 0 } managed) return;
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
        foreach (ProfileExternalMedia media in ManagedMedia ?? [])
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

    private static bool IsLocalProfileResidue(string name) =>
        BooruTabSnapshot.IsLocalResidue(name) || BooruSearchMemoryStore.IsLocalSnapshotResidue(name)
        || FavoriteOriginalExporter.IsProfileStagingFile(Path.GetFileName(name))
        || FavoriteExportPendingJournal.IsLocalResidue(name)
        || name.Equals(".video-hardware-active", StringComparison.OrdinalIgnoreCase)
        || BooruPendingContentStore.IsLocalMarkerResidue(name)
        || name.Equals(BooruWatcherCheckReportStore.TemporaryFileName, StringComparison.OrdinalIgnoreCase)
        || name.Equals("." + SavedArchiveSearchStore.MediaCollectionsFileName + ".tmp", StringComparison.OrdinalIgnoreCase)
        || name.Equals("." + BooruWatcherPauseFile.FileName + ".tmp", StringComparison.OrdinalIgnoreCase)
        || name.Equals("." + Gallery.MediaAlbumStore.FileName + ".tmp", StringComparison.OrdinalIgnoreCase)
        || name.Equals("." + GalleryFileMetadataName + ".tmp", StringComparison.OrdinalIgnoreCase);

    private static (string[] Directories, List<InventoryFile> Files) Inventory(string root, ProfileCopyOperation operation,
        bool excludeRequestMetadata = false, HashSet<string>? excludedDirectories = null, bool excludeAccounts = false,
        bool excludeTabResidue = false, bool excludeRelocationOwnership = false, IReadOnlySet<string>? cleanupMetadata = null)
    {
        List<string> directories = new();
        List<InventoryFile> files = new();
        foreach (var (entry, attributes) in EnumerateTree(root, operation, excludedDirectories))
        {
            string name = Path.GetRelativePath(root, entry);
            if ((attributes & FileAttributes.Directory) != 0)
                directories.Add(name);
            else if (!(excludeRequestMetadata && ProfileSnapshotRequest.IsRequestMetadata(name)) && cleanupMetadata?.Contains(name) != true)
            {
                try
                {
                    using FileStream stream = RegularProfileFile.OpenRead(entry);
                    if (excludeAccounts && BooruSecretReference.IsLocalProfileFile(name)) continue;
                    if (excludeTabResidue && IsLocalProfileResidue(name)) continue;
                    if (excludeTabResidue && StorageRelocationJournal.IsLocalMetadata(name, stream)) continue;
                    if (excludeTabResidue && ManagedMediaDatabase.IsStagingFile(name, entry, stream)) continue;
                    if (excludeRelocationOwnership && StorageRelocationOwnership.IsLocalMetadata(name)) continue;
                    files.Add(new(name, stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle)));
                }
                catch (Exception error) when (excludeTabResidue
                    && (IsLocalProfileResidue(name) || BooruTabSnapshot.IsOptionalTabFile(name))
                    && error is IOException or UnauthorizedAccessException && error is not ProfileLinkedEntryException)
                {
                    continue;
                }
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

    internal static void CheckProfileTree(string root, string legacyDownloads, CancellationToken token,
        Func<string, ProfileDirectoryIdentity?>? captureEntryIdentity = null)
    {
        var excluded = ProfileMediaRelocation.ProfileMediaDirectories(root, legacyDownloads, token: token);
        var operation = new ProfileCopyOperation(null, null, token) { CaptureEntryIdentity = captureEntryIdentity };
        foreach (var _ in EnumerateTree(root, operation, excluded)) { }
    }

    private static bool IsUpgradeDownloadsDirectory(string root, string entry, Func<string, ProfileDirectoryIdentity?> captureEntry)
    {
        if (!PathComparer.Equals(root, Path.GetDirectoryName(entry))) return false;
        const string reservedName = "upgrade-downloads";
        const string reservedPrefix = reservedName + "-";
        string name = Path.GetFileName(entry);
        if (PathComparer.Equals(name, reservedName) || name.StartsWith(reservedPrefix,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return true;

        return (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            && (name.Equals(reservedName, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(reservedPrefix, StringComparison.OrdinalIgnoreCase))
            && captureEntry(entry) is { } identity
            && captureEntry(Path.Combine(root, name.ToLowerInvariant())) is { } lowercase
            && identity.SameDirectory(lowercase);
    }

    private static HashSet<(ulong Device, ulong Inode)> CaptureMediaDirectoryIdentities(HashSet<string>? directories,
        Func<string, ProfileDirectoryIdentity?> captureEntry)
    {
        var identities = new HashSet<(ulong Device, ulong Inode)>();
        foreach (string path in directories ?? [])
            if (Path.GetDirectoryName(path) is { } parent && FindLinkedEntry(parent) is null
                && captureEntry(path) is { } identity)
                identities.Add(identity.Key);
        return identities;
    }

    private static bool IsExcludedMediaDirectory(string root, string path, HashSet<string> directories,
        HashSet<(ulong Device, ulong Inode)> identities, Func<string, ProfileDirectoryIdentity?> captureEntry) =>
        directories.Contains(path) || IsUpgradeDownloadsDirectory(root, path, captureEntry)
        || identities.Count > 0 && captureEntry(path) is { } identity && identities.Contains(identity.Key);

    private static IEnumerable<(string Path, FileAttributes Attributes)> EnumerateTree(string root, ProfileCopyOperation operation,
        HashSet<string>? excludedDirectories)
    {
        var captureEntry = operation.CaptureEntryIdentity ?? ProfileDirectoryIdentity.TryCaptureEntry;
        var identities = CaptureMediaDirectoryIdentities(excludedDirectories, captureEntry);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            operation.Token.ThrowIfCancellationRequested();
            CheckProfileEntry(directory);
            foreach (string entry in RegularProfileFile.EnumerateEntryPaths(directory))
            {
                operation.Token.ThrowIfCancellationRequested();
                FileAttributes attributes = RegularProfileFile.GetEntryAttributes(entry);
                if (excludedDirectories is not null && (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
                    && IsExcludedMediaDirectory(root, entry, excludedDirectories, identities, captureEntry))
                    continue;
                if (operation.Progress is not null)
                {
                    operation.Report(entry);
                    CheckProfileEntry(directory);
                    attributes = RegularProfileFile.GetEntryAttributes(entry);
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new ProfileLinkedEntryException(entry);
                if (directory == root && Path.GetFileName(entry) is ".meowchan-profile.lock" or ".ochan-profile.lock") continue;
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                yield return (entry, attributes);
            }
        }
    }

    // Inspect parents first, so looking up a descendant never requires resolving a known link.
    internal static string? FindLinkedEntry(string path)
    {
        var entries = new Stack<string>();
        for (string? entry = path; entry is not null; entry = Path.GetDirectoryName(entry))
            entries.Push(entry);
        while (entries.TryPop(out string? entry))
        {
            try
            {
                // A missing entry ends the walk without an exception (P53-PERF-V8 / P-020: absent sidecars).
                if (!RegularProfileFile.TryGetEntryAttributes(entry, out FileAttributes attributes)) return null;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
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
