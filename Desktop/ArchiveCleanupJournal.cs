using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

// Files are ordered with the manifest last. Started includes the one deletion that may
// have been interrupted. All earlier entries must be absent and all later ones present.
internal sealed record ArchiveCleanupJournal(int Version, string Binding, string ProfileIdentity, string DirectoryIdentity,
    ArchiveCleanupFile[] Files, int Started, int? ManifestVersion, MediaAssetReference[] Assets,
    IReadOnlyDictionary<string, MediaAttachmentBinding> Bindings, MediaSupersession[] Supersedes)
{
    private const int MaximumBytes = 64 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };
    private ArchiveCleanupFile Manifest => Files[^1];

    internal static string Bind(ArchiveThreadSummary summary, IEnumerable<string> directories) =>
        ArchiveCleanupFingerprint.Of(new { summary, Directories = directories.Order(ArchiveCleanupMediaInventory.Paths) });

    private static string PathFor(string profile, string directory)
    {
        string key = OperatingSystem.IsWindows() ? directory.ToUpperInvariant() : directory;
        return Path.Combine(profile, "archive-cleanup-" + ArchiveCleanupFingerprint.Of(key) + ".json");
    }

    internal static ArchiveCleanupJournal? Read(string profile, string directory, string binding)
    {
        string? text = RegularProfileFile.ReadBoundedText(PathFor(profile, directory), MaximumBytes);
        if (text == null) return null;
        ArchiveCleanupJournal? journal;
        try { journal = JsonSerializer.Deserialize<ArchiveCleanupJournal>(text, Json); }
        catch (JsonException error) { throw new InvalidDataException("The cleanup journal is invalid.", error); }
        if (journal is not { Version: 1, Files.Length: > 0, Assets: not null, Bindings: not null, Supersedes: not null }
            || journal.Binding != binding || journal.ProfileIdentity != ProfileDirectoryIdentity.Capture(profile).RelocationToken
            || journal.Started < 1 || journal.Started > journal.Files.Length
            || journal.Files.Any(file => file?.Path is not { } path || !Path.IsPathFullyQualified(path)
                || !ArchiveCleanupMediaInventory.Paths.Equals(Path.GetDirectoryName(path), directory)
                || file.Identity is not { } identity || identity.Size != file.Length
                || file.Sha256 is not { Length: 64 } || !file.Sha256.All(Uri.IsHexDigit))
            || journal.Files.Select(file => file.Path).Distinct(ArchiveCleanupMediaInventory.Paths).Count() != journal.Files.Length
            || journal.Files.Count(file => file.Manifest) != 1 || !journal.Manifest.Manifest
            || !ArchiveCleanupExecutionFiles.IsManifest(Path.GetFileName(journal.Manifest.Path))
            || journal.Assets.Any(asset => asset?.Path == null || !journal.Files.Any(file => !file.Manifest
                && file.Path == asset.Path && file.Length == asset.Length
                && file.Sha256.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase)))
            || journal.Files.Take(journal.Files.Length - 1).Any(file => !journal.Assets.Any(asset => asset.Path == file.Path)))
            throw new InvalidDataException("The cleanup journal does not match the archived thread and files.");
        return journal;
    }

    internal HashSet<string> CheckProgress(string directory, IReadOnlySet<string> entries)
    {
        if (DirectoryIdentity != ProfileDirectoryIdentity.Capture(directory).RelocationToken)
            throw new InvalidDataException("The media directory changed since cleanup began.");

        HashSet<string> removed = new(ArchiveCleanupMediaInventory.Paths);
        for (int index = 0; index < Files.Length; index++)
        {
            ArchiveCleanupFile file = Files[index];
            bool exists = entries.Contains(Path.GetFileName(file.Path));
            if (exists && (index < Started - 1 || RegularProfileFile.TryGetIdentity(file.Path) != file.Identity)
                || !exists && index >= Started)
                throw new InvalidDataException("A media file changed outside the recorded cleanup steps.");
            if (!exists) removed.Add(file.Path);
        }
        return removed;
    }

    internal MediaAssetSnapshot ReadManifest(MediaAssetSnapshot current, IReadOnlySet<string> removed)
    {
        if (removed.Contains(Manifest.Path))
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

    internal static ArchiveCleanupJournal Begin(string profile, string binding, ArchiveCleanupDirectoryFiles directory)
    {
        MediaAssetSnapshot manifest = directory.Evidence.Manifest
            ?? throw new InvalidDataException("The cleanup journal requires a verified media manifest.");
        return new(1, binding, ProfileDirectoryIdentity.Capture(profile).RelocationToken,
            directory.DirectoryIdentity!, directory.Files.ToArray(), 0, manifest.ManifestVersion,
            directory.Evidence.Assets.ToArray(), manifest.AttachmentBindings, manifest.Supersedes.ToArray());
    }

    internal ArchiveCleanupJournal StartDeletion(ArchiveCleanupFile file)
    {
        int index = Array.IndexOf(Files, file);
        if (index < 0 || index < Started - 1 || index > Started)
            throw new InvalidDataException("The selected file does not match the next cleanup step.");
        return this with { Started = index + 1 };
    }

    internal void Write(string profile, string directory, Action checkAuthority, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("The cleanup journal is too large.");
        AtomicJsonFile.ReplaceUnderLease(PathFor(profile, directory), bytes, checkAuthority, token);
    }

    internal static void Remove(string profile, string directory, string binding)
    {
        string path = PathFor(profile, directory);
        var identity = RegularProfileFile.TryGetIdentity(path);
        if (identity != null && Read(profile, directory, binding) is { } journal && journal.Started == journal.Files.Length
            && RegularProfileFile.TryGetIdentity(path) == identity)
            File.Delete(path);
    }
}
