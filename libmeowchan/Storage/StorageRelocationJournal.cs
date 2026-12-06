using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Storage;

internal sealed record RelocationFile(string Name, long Length, string Sha256);
internal sealed record RelocationReleaseEvidence(RegularProfileFileIdentity Source, RegularProfileFileIdentity Target);

internal sealed record RelocationStage(Guid Id, string Source, string SourceIdentity, string TargetIdentity,
    ResourceId[] Threads, string[] WorkUrls, BooruPostKey[] Booru, Guid[] Imports, RelocationFile[] Files,
    string[] RequestedNames, bool Copied = false, bool Switching = false, bool Releasing = false, bool Released = false,
    Guid? SourceOwnership = null, Guid? PublishedOwnership = null, string? GalleryMetadataRecoveryIssue = null,
    Dictionary<string, RelocationReleaseEvidence>? ReleaseEvidence = null, string? CatalogRecoveryIssue = null)
{
    internal long Bytes => Files.Sum(file => file.Length);
    internal string Part(string root) => Path.Combine(root, ".meowchan-relocation-part-" + Id.ToString("N"));
    internal string Target(string root) => Path.Combine(root, "meowchan-relocated-" + Id.ToString("N"));
}

internal sealed record RelocationJournal(int Version, Guid Id, StorageRelocationRequest Request, string ProfileIdentity, string TargetIdentity,
    Dictionary<string, string> SourceIdentities, RelocationSelection Selection, RelocationStage[] Completed, RelocationStage? Current,
    StorageRelocationState State, bool ReleaseRequested, StorageRelocationIssue[] Findings,
    string? TargetVolume = null, string? ProfileVolume = null);

internal sealed class StorageRelocationJournal(ProfileLease lease, Action<string>? beforeDirectoryFlush = null)
{
    internal const string FileName = ".meowchan-storage-relocation-v1.json";
    internal const string LegacyFileName = "storage-relocation.json";

    private const long MaximumJournalBytes = 128L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };
    private readonly string _path = Path.Combine(lease.ProfileDirectory, FileName);

    internal static bool IsLocalMetadata(string name, FileStream stream) =>
        IsCheckpointName(name, FileName)
        || name.StartsWith(FileName + ".pre-volume-", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(name.AsSpan(FileName.Length + ".pre-volume-".Length), "N", out _)
        || IsCheckpointName(name, LegacyFileName) && HasLegacyEnvelope(stream);

    private static bool IsCheckpointName(string name, string fileName) =>
        name.Equals(fileName, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(fileName + ".pending-", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(name.AsSpan(fileName.Length + ".pending-".Length), "N", out _);

    internal RelocationJournal? Read()
    {
        lease.EnsureDirectoryIdentity();
        RelocationJournal? journal = ReadFile(_path, legacy: false)
            ?? ReadFile(Path.Combine(lease.ProfileDirectory, LegacyFileName), legacy: true);
        if (journal?.Current is { Switching: true }) EnsureOwner(journal);
        return journal;
    }

    internal void RequireNoSwitchingDirectory(string directory)
    {
        if (Read() is not { Current: { Switching: true } stage } journal) return;
        string destination = journal.Request.DestinationRoot;
        if (LegacyTrashStore.SameDirectory(stage.Source, directory)
            || LegacyTrashStore.SameDirectory(stage.Part(destination), directory)
            || LegacyTrashStore.SameDirectory(stage.Target(destination), directory))
            throw new IOException("Finish the interrupted storage transfer before parking files in this folder.");
    }

    private static RelocationJournal? ReadFile(string path, bool legacy)
    {
        ProfileSnapshot.CheckProfileEntry(path);
        try
        {
            if (legacy && (RegularProfileFile.GetEntryAttributes(path) & FileAttributes.Directory) != 0) return null;
            using FileStream stream = RegularProfileFile.OpenRead(path);
            if (legacy && !HasLegacyEnvelope(stream)) return null;
            if (stream.Length > MaximumJournalBytes) throw Invalid();
            RelocationJournal journal;
            try { journal = JsonSerializer.Deserialize<RelocationJournal>(stream, Json) ?? throw Invalid(); }
            finally { RegularProfileFile.CountLocalDiskRead(stream.Position); }
            Validate(journal);
            return journal;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException error) { throw new InvalidDataException("The relocation journal is unreadable.", error); }
    }

    private static bool HasLegacyEnvelope(FileStream stream)
    {
        // Previous writers emitted this compact JSON envelope. The old name
        // was also valid user payload, so only decode records with that envelope.
        ReadOnlySpan<byte> prefix = "{\"version\":"u8;
        ReadOnlySpan<byte> idField = ",\"id\":\""u8;
        ReadOnlySpan<byte> request = "\",\"request\":{\"destinationRoot\":"u8;
        const int GuidTextLength = 36;
        Span<byte> header = stackalloc byte[128];
        int length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        RegularProfileFile.CountLocalDiskRead(length);
        stream.Position = 0;
        ReadOnlySpan<byte> data = header[..length];
        int id = data.IndexOf(idField);
        return data.StartsWith(prefix) && id > prefix.Length && id <= prefix.Length + 10
            && data[(id + idField.Length)..].IndexOf(request) == GuidTextLength;
    }

    internal void Write(RelocationJournal journal, ProfileAdmissionToken admission, bool preservePrevious = false)
    {
        lease.RunStoreWrite(admission, () =>
        {
            lease.EnsureDirectoryIdentity();
            Validate(journal);
            ValidateProfile(journal);
            RegularProfileFileIdentity? existing = RegularProfileFile.TryGetIdentity(_path);
            bool replace = ReadFile(_path, legacy: false) is not null;
            if (replace != existing.HasValue) throw Invalid();
            // Bound the publication as well as reopening it. A full profile disk
            // leaves the preceding checkpoint intact.
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal, Json);
            if (bytes.LongLength > MaximumJournalBytes) throw Invalid();
            string temporary = _path + ".pending-" + Guid.NewGuid().ToString("N");
            bool created = false;
            try
            {
                using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                lease.EnsureDirectoryIdentity();
                if (replace && RegularProfileFile.TryGetIdentity(_path) != existing) throw Invalid();
                using var parent = OperatingSystem.IsWindows() ? null :
                    ProfileDirectoryIdentity.Capture(lease.ProfileDirectory).OpenMatchingDirectory(lease.ProfileDirectory);
                if (preservePrevious && replace)
                {
                    string backup = _path + ".pre-volume-" + Guid.NewGuid().ToString("N");
                    if (!OperatingSystem.IsWindows() || !WindowsProfileCopyAccess.TryReplaceWithEquivalentAcl(temporary, _path, backup))
                        File.Replace(temporary, _path, backup);
                }
                else File.Move(temporary, _path, overwrite: replace);
                if (parent != null)
                {
                    lease.EnsureDirectoryIdentity(parent);
                    beforeDirectoryFlush?.Invoke(lease.ProfileDirectory);
                    ProfileDirectoryIdentity.FlushPosixDirectory(parent);
                }
            }
            finally { if (created && IsOwner(journal)) File.Delete(temporary); }
            return true;
        });
    }

    // A checkpoint predating durable volume IDs can acquire them only while the original
    // directories still match their full recorded tokens, including the old device number.
    internal RelocationJournal ConfirmLegacyVolumes(RelocationJournal journal)
    {
        if (journal.ProfileVolume != null && journal.TargetVolume != null || !IsOwner(journal)) return journal;
        string? profileVolume = journal.ProfileVolume ?? VolumeForExactDirectory(lease.ProfileDirectory, journal.ProfileIdentity);
        string? targetVolume = journal.TargetVolume;
        if (targetVolume == null)
        {
            string root = journal.Request.DestinationRoot;
            targetVolume = VolumeForExactDirectory(root, journal.TargetIdentity);
            if (targetVolume == null || !Array.TrueForAll(journal.Completed, PublishedOnVolume)) return journal;
            if (journal.Current is { } current && !PublishedOnVolume(current)
                && (current.Copied || current.Switching || VolumeForExactDirectory(current.Part(root), current.TargetIdentity) != targetVolume))
                return journal;

            bool PublishedOnVolume(RelocationStage stage) =>
                VolumeForExactDirectory(stage.Target(root), stage.TargetIdentity) == targetVolume;
        }
        return journal with { ProfileVolume = profileVolume, TargetVolume = targetVolume };
    }

    private static string? VolumeForExactDirectory(string path, string recorded)
    {
        try
        {
            if (ProfileSnapshot.FindLinkedEntry(path) != null || ProfileDirectoryIdentity.TryCapture(path)?.RelocationToken != recorded)
                return null;
            string? volume = DownloadVolumeIdentity.Read(path, requireExistingDirectory: true);
            return ProfileDirectoryIdentity.TryCapture(path)?.RelocationToken == recorded ? volume : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal void EnsureOwner(RelocationJournal journal)
    {
        lease.EnsureDirectoryIdentity();
        ValidateProfile(journal);
    }

    private void ValidateProfile(RelocationJournal journal)
    {
        if (IsOwner(journal)) return;
        if (ProfileDirectoryIdentity.UsesBootLocalDeviceNumber && journal.ProfileVolume == null && journal.Current is { Switching: true })
        {
            string platform = OperatingSystem.IsMacOS() ? "macOS" : "Linux";
            throw new InvalidDataException("The interrupted storage transfer cannot verify the original profile directory. "
                + $"This older journal has no profile volume ID; a {platform} remount can change the recorded device number. "
                + "Keep the journal and both media copies. Retry on the original mount only if it still has the recorded identity; "
                + "otherwise recover from a verified pre-transfer backup in a separate location or seek assistance.");
        }
        throw new InvalidDataException("The relocation journal belongs to another physical profile directory.");
    }

    internal bool IsOwner(RelocationJournal journal) =>
        (journal.ProfileVolume == null || DownloadVolumeIdentity.Read(lease.ProfileDirectory, true) == journal.ProfileVolume)
        && ProfileDirectoryIdentity.TryCapture(lease.ProfileDirectory)?.MatchesRelocationToken(journal.ProfileIdentity,
            confirmedVolume: journal.ProfileVolume != null) == true;

    private static void Validate(RelocationJournal journal)
    {
        if (journal.Version != 1 || journal.Id == Guid.Empty || journal.Request == null
            || !CanonicalPath(journal.Request.DestinationRoot) || !Enum.IsDefined(journal.Request.Scope)
            || !Enum.IsDefined(journal.State) || !Identity(journal.ProfileIdentity) || !Identity(journal.TargetIdentity)
            || journal.State == StorageRelocationState.Completed && journal.Current != null
            || journal.Completed == null || journal.Findings == null || journal.SourceIdentities == null
            || journal.Selection == null || journal.Selection.Threads == null || journal.Selection.WorkUrls == null
            || journal.Selection.Booru == null || journal.Selection.Imports == null
            || (journal.Selection.Directories == null) != (journal.Selection.PendingBooru == null)
            || journal.Selection.Directories?.Any(path => !CanonicalPath(path)
                || StorageRelocationPaths.Inside(path, journal.Request.DestinationRoot)
                || StorageRelocationPaths.Inside(journal.Request.DestinationRoot, path)) == true
            || journal.SourceIdentities.Any(pair => !CanonicalPath(pair.Key) || !Identity(pair.Value))
            || journal.Findings.Any(item => item == null || !Enum.IsDefined(item.Code)))
            throw Invalid();
        var directories = journal.Selection.Directories?.ToHashSet(StorageRelocationPaths.Comparer);
        HashSet<Guid> stages = new();
        foreach (RelocationStage stage in journal.Completed) ValidateStage(stage, true);
        if (journal.Current is { } current) ValidateStage(current, false);

        void ValidateStage(RelocationStage stage, bool completed)
        {
            if (stage == null || stage.Id == Guid.Empty || !stages.Add(stage.Id) || !CanonicalPath(stage.Source)
                || directories?.Contains(stage.Source) == false
                || !Identity(stage.SourceIdentity) || !Identity(stage.TargetIdentity)
                || StorageRelocationPaths.Inside(stage.Source, journal.Request.DestinationRoot)
                || StorageRelocationPaths.Inside(journal.Request.DestinationRoot, stage.Source)
                || !journal.SourceIdentities.TryGetValue(stage.Source, out string? identity) || identity != stage.SourceIdentity
                || stage.Threads == null || stage.WorkUrls == null || stage.Booru == null || stage.Imports == null
                || stage.Files == null || stage.RequestedNames == null || stage.Files.Length == 0
                || stage.SourceOwnership == Guid.Empty || stage.PublishedOwnership == Guid.Empty
                || stage.Switching && !stage.Copied || stage.Releasing && (!completed || !journal.ReleaseRequested) || stage.Released && !stage.Releasing || completed && !stage.Switching
                || stage.Files.Any(file => file == null || !SafeFileName(file.Name) || file.Length < 0
                    || !MediaIntegrityValidation.IsSha256(file.Sha256))
                || stage.ReleaseEvidence is { } evidence && (!stage.Releasing || evidence.Count != stage.Files.Length
                    || stage.Files.Any(file => !evidence.TryGetValue(file.Name, out var item) || item is null
                        || item.Source.Size != file.Length || item.Target.Size != file.Length))
                || stage.Files.Select(file => file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != stage.Files.Length
                || stage.RequestedNames.Any(name => !SafeFileName(name)))
                throw Invalid();
        }
    }

    internal static bool SafeFileName(string name) => !string.IsNullOrWhiteSpace(name)
        && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !name.Contains('/') && !name.Contains('\\') && !name.Contains(':') && !name.EndsWith('.')
        && !name.EndsWith(' ');

    private static bool CanonicalPath(string path) => path != null && StorageRelocationPaths.Normalize(path) == path;
    private static bool Identity(string value) => value is { Length: 67 }
        && value.Split('-') is { Length: 4 } fields && Array.TrueForAll(fields, field =>
            field.Length == 16 && field.All(Uri.IsHexDigit));
    private static InvalidDataException Invalid() => new("The relocation journal contains an invalid checkpoint.");
}
