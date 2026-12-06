using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Storage;

namespace MeowChan.Persistence;

internal sealed record ArchiveCleanupFile(string Path, long Length, string Sha256, bool Manifest,
    RegularProfileFileIdentity? Identity = null);

// Files are ordered with the manifest last. Started includes the one deletion that may
// have been interrupted. All earlier entries must be absent and all later ones present.
internal sealed record ArchiveCleanupJournal(int Version, string Binding, string ProfileIdentity, string DirectoryIdentity,
    string? VolumeIdentity, ArchiveCleanupFile[] Files, int Started, int? ManifestVersion, MediaAssetReference[] Assets,
    IReadOnlyDictionary<string, MediaAttachmentBinding> Bindings, MediaSupersession[] Supersedes)
{
    private const string Prefix = "archive-cleanup-";
    private const string Suffix = ".json";
    private const int MaximumBytes = 64 * 1024 * 1024;
    private static readonly StringComparer Paths = ProfileSnapshot.PathComparer;
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };
    private ArchiveCleanupFile Manifest => Files[^1];
    private string DirectoryPath => Path.GetDirectoryName(Manifest.Path)!;
    internal ArchiveCleanupFile PendingFile => Files[Started - 1];
    internal const string StageEntryName = "entry";

    // Older journals have no stage. A retry of an old step adds one before moving its original.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? StageId { get; init; }
    internal string? StageName => StageId is { } id ? ".meowchan-cleanup-" + id.ToString("N") : null;

    internal static string Bind(ArchiveThreadSummary summary, IEnumerable<string> directories) =>
        Fingerprint(new { summary, Directories = directories.Order(Paths) });

    private static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string PathFor(string profile, string directory)
    {
        string key = OperatingSystem.IsWindows() ? directory.ToUpperInvariant() : directory;
        return Path.Combine(profile, Prefix + Fingerprint(key) + Suffix);
    }

    internal static bool IsFileName(string name) => name.Length == Prefix.Length + 64 + Suffix.Length
        && name.StartsWith(Prefix, StringComparison.Ordinal) && name.EndsWith(Suffix, StringComparison.Ordinal)
        && name.Substring(Prefix.Length, 64).All(Uri.IsHexDigit);

    internal static bool IsManifest(string name) => name is ".meowchan-manifest.json" or ".ochan-manifest.json";

    internal static ArchiveCleanupJournal? Read(string profile, string directory, string binding) =>
        ReadFile(profile, PathFor(profile, directory), directory, binding);

    private static ArchiveCleanupJournal? ReadFile(string profile, string path, string? directory = null, string? binding = null)
    {
        byte[]? bytes = RegularProfileFile.ReadBoundedBytes(path, MaximumBytes);
        if (bytes == null) return null;
        if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
        string text;
        using (MemoryStream input = new(bytes, writable: false))
        using (StreamReader reader = new(input, Encoding.UTF8))
            text = reader.ReadToEnd();
        ArchiveCleanupJournal? journal;
        try { journal = JsonSerializer.Deserialize<ArchiveCleanupJournal>(text, Json); }
        catch (JsonException error) { throw new InvalidDataException("The cleanup journal is invalid.", error); }
        if (journal is { Files.Length: > 0 } && directory == null)
            directory = Path.GetDirectoryName(journal.Files[0]?.Path);
        if (journal is not { Version: 2, Files.Length: > 0, Assets: not null, Bindings: not null, Supersedes: not null }
            || directory == null || !Path.IsPathFullyQualified(directory) || !Paths.Equals(PathFor(profile, directory), path)
            || binding != null && journal.Binding != binding
            || journal.ProfileIdentity != ProfileDirectoryIdentity.Capture(profile).RelocationToken
            || journal.Started < 1 || journal.Started > journal.Files.Length
            || journal.StageId == Guid.Empty || OperatingSystem.IsWindows() && journal.StageId != null
            || journal.Files.Any(file => file?.Path is not { } filePath || !Path.IsPathFullyQualified(filePath)
                || !Paths.Equals(Path.GetDirectoryName(filePath), directory)
                || file.Identity is not { } identity || identity.Size != file.Length
                || file.Sha256 is not { Length: 64 } || !file.Sha256.All(Uri.IsHexDigit))
            || journal.Files.Select(file => file.Path).Distinct(Paths).Count() != journal.Files.Length
            || journal.Files.Count(file => file.Manifest) != 1 || !journal.Manifest.Manifest
            || !IsManifest(Path.GetFileName(journal.Manifest.Path))
            || journal.Assets.Any(asset => asset?.Path == null || !journal.Files.Any(file => !file.Manifest
                && file.Path == asset.Path && file.Length == asset.Length
                && file.Sha256.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase)))
            || journal.Files.Take(journal.Files.Length - 1).Any(file => !journal.Assets.Any(asset => asset.Path == file.Path)))
            throw new InvalidDataException("The cleanup journal does not match the archived thread and files.");
        // Rebase kernel device numbers only after proving both the filesystem and
        // directory. Downstream inventory, hash verification and private staging can
        // then use their normal exact comparisons (including inode and timestamps).
        if (ProfileDirectoryIdentity.UsesBootLocalDeviceNumber && journal.VolumeIdentity != null
            && ProfileDirectoryIdentity.TryCapture(directory) is { } current
            && current.RelocationToken != journal.DirectoryIdentity
            && journal.MatchesDirectory(current, DownloadVolumeIdentity.Read(directory, requireExistingDirectory: true)))
        {
            long previousDevice = unchecked((long)Convert.ToUInt64(journal.DirectoryIdentity[..16], 16));
            if (journal.Files.Any(file => file.Identity!.Value.Device != previousDevice))
                throw new InvalidDataException("A cleanup file belongs to another device.");
            journal = journal with {
                DirectoryIdentity = current.RelocationToken,
                Files = journal.Files.Select(file => file with {
                    Identity = file.Identity!.Value with { Device = unchecked((long)current.Key.Device) }
                }).ToArray()
            };
        }
        return journal;
    }

    internal bool MatchesDirectory(ProfileDirectoryIdentity current, string? currentVolume) =>
        (currentVolume == null || VolumeIdentity == null || currentVolume == VolumeIdentity)
        && current.MatchesRelocationToken(DirectoryIdentity,
            currentVolume != null && currentVolume == VolumeIdentity);

    internal HashSet<string> CheckProgress(string directory, IReadOnlySet<string> entries, bool staged)
    {
        ProfileDirectoryIdentity current = ProfileDirectoryIdentity.Capture(directory);
        string? currentVolume = DownloadVolumeIdentity.Read(directory, requireExistingDirectory: true);
        if (!MatchesDirectory(current, currentVolume))
            throw new InvalidDataException("The media directory changed since cleanup began.");

        HashSet<string> removed = new(Paths);
        for (int index = 0; index < Files.Length; index++)
        {
            ArchiveCleanupFile file = Files[index];
            bool exists = entries.Contains(Path.GetFileName(file.Path));
            if (staged && index == Started - 1)
            {
                if (exists) throw new InvalidDataException("A media path was occupied again during cleanup.");
                continue;
            }
            if (exists && (index < Started - 1 || RegularProfileFile.TryGetIdentity(file.Path) != file.Identity)
                || !exists && index >= Started)
                throw new InvalidDataException("A media file changed outside the recorded cleanup steps.");
            if (!exists) removed.Add(file.Path);
        }
        return removed;
    }

    internal MediaAssetSnapshot ReadManifest(MediaAssetSnapshot current, IReadOnlySet<string> removed, bool staged)
    {
        if (removed.Contains(Manifest.Path) || staged && PendingFile.Manifest)
        {
            if (current.Status != MediaManifestStatus.Missing)
                throw new InvalidDataException("A new manifest appeared during cleanup.");
            // Retain manifest facts for work and album protections through the catalog commit.
            return new(current.Directory, MediaManifestStatus.Available, ManifestVersion,
                Manifest.Sha256, Assets, attachmentBindings: Bindings, supersedes: Supersedes);
        }
        if (current.Generation != Manifest.Sha256 || current.ManifestVersion != ManifestVersion
            || current.Count != Assets.Length || !Assets.All(asset => asset == current.FindById(asset.AssetId)))
            throw new InvalidDataException("The media manifest changed since cleanup began.");
        return current;
    }

    internal ArchiveCleanupJournal StartDeletion(ArchiveCleanupFile file)
    {
        int index = Array.IndexOf(Files, file);
        if (index < 0 || index < Started - 1 || index > Started)
            throw new InvalidDataException("The selected file does not match the next cleanup step.");
        return this with { Started = index + 1, StageId = OperatingSystem.IsWindows() ? null : StageId ?? Guid.NewGuid() };
    }

    internal void Write(string profile, string directory, Action checkAuthority, CancellationToken token,
        Action? beforeDirectoryFlushForTests)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("The cleanup journal is too large.");
        AtomicJsonFile.ReplaceUnderLease(PathFor(profile, directory), bytes, checkAuthority, token,
            flushDirectory: true, beforeDirectoryFlushForTests);
    }

    internal static void Remove(string profile, string directory, string binding)
    {
        string path = PathFor(profile, directory);
        var identity = RegularProfileFile.TryGetIdentity(path);
        if (identity != null && Read(profile, directory, binding) is { } journal && journal.Started == journal.Files.Length)
            RemoveFile(profile, path, identity.Value);
    }

    internal static void RetireBeforeFirstDeletion(string profile, string directory, string binding)
    {
        string path = PathFor(profile, directory);
        var identity = RegularProfileFile.TryGetIdentity(path);
        if (identity == null || Read(profile, directory, binding) is not { Started: 1 } journal) return;
        bool noInterruptedStage = journal.StageName == null || !Directory.Exists(Path.Combine(journal.DirectoryPath, journal.StageName));
        if (noInterruptedStage && journal.Files.Skip(1).All(file => RegularProfileFile.TryGetIdentity(file.Path) == file.Identity))
            RemoveFile(profile, path, identity.Value);
    }

    internal static void RemoveCompletedWithoutOwner(string profile, IReadOnlySet<string> ownedDirectories, CancellationToken token)
    {
        foreach (string path in JournalPaths(profile))
        {
            token.ThrowIfCancellationRequested();
            TryRemoveOrphan(profile, path, ownedDirectories);
        }
    }

    internal static void RemoveBeforeRegistration(string profile, string directory, Func<IReadOnlySet<string>> readOwned)
    {
        string path = PathFor(profile, directory);
        if (File.Exists(path)) TryRemoveOrphan(profile, path, readOwned());
    }

    internal static bool HasJournals(string profile) => JournalPaths(profile).Any();

    private static void TryRemoveOrphan(string profile, string path, IReadOnlySet<string> ownedDirectories)
    {
        try
        {
            var identity = RegularProfileFile.TryGetIdentity(path);
            if (identity != null && ReadFile(profile, path) is { } journal && journal.IsCompletedOrphan(ownedDirectories))
                RemoveFile(profile, path, identity.Value);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { /* An unproven journal is retained. */ }
    }

    private bool IsCompletedOrphan(IReadOnlySet<string> ownedDirectories)
    {
        string directory = DirectoryPath;
        return Started == Files.Length && !ownedDirectories.Contains(directory)
            && ProfileDirectoryIdentity.TryCapture(directory) is { } current
            && MatchesDirectory(current, DownloadVolumeIdentity.Read(directory, requireExistingDirectory: true))
            && (StageName == null || !Directory.EnumerateFileSystemEntries(directory).Any(entry => Path.GetFileName(entry) == StageName))
            && Files.All(file => RegularProfileFile.TryGetIdentity(file.Path) != file.Identity);
    }

    private static void RemoveFile(string profile, string path, RegularProfileFileIdentity identity)
    {
        using var directory = OperatingSystem.IsWindows() ? null : ProfileDirectoryIdentity.Capture(profile).OpenMatchingDirectory(profile);
        if (RegularProfileFile.TryGetIdentity(path) != identity) return;
        File.Delete(path);
        if (directory != null) ProfileDirectoryIdentity.FlushPosixDirectory(directory);
    }

    internal static HashSet<string> CheckManualBackup(string profile, CancellationToken token)
    {
        HashSet<string> local = new(Paths);
        IReadOnlySet<string>? owned = null;
        foreach (string path in JournalPaths(profile))
        {
            token.ThrowIfCancellationRequested();
            if (ReadFile(profile, path) is not { } journal) continue;
            if (journal.Files.Take(journal.Started).Any(file => RegularProfileFile.TryGetIdentity(file.Path) != file.Identity)
                && (owned ??= ArchiveCatalog.ReadCleanupOwnedDirectories(profile, token)).Contains(journal.DirectoryPath))
                throw new InvalidDataException("The scheduled backup must wait for archive cleanup to finish.");
            local.Add(Path.GetFileName(path));
        }
        return local;
    }

    private static IEnumerable<string> JournalPaths(string profile) =>
        Directory.EnumerateFiles(profile, Prefix + "*" + Suffix).Where(path => IsFileName(Path.GetFileName(path)));
}
