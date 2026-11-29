using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Archive;

namespace MeowChan.Persistence;

internal static class ProfileUpgrade
{
    internal const string SnapshotDirectoryName = "before-upgrade";
    internal const string WorkingDirectoryName = "profile";
    private const string GenerationSuffix = ".1.2.0";

    internal static ProfileLease Open(string path, string legacyDownloads, bool temporary = false,
        Func<string, long>? availableBytes = null, Action? beforePublish = null, Action<string, long>? progress = null,
        Action<Exception>? backupFailed = null, IProfileCopyAccess? copyAccess = null, CancellationToken token = default) =>
        Open(path, legacyDownloads, out _, temporary, availableBytes, beforePublish, progress, backupFailed, copyAccess, token: token);

    internal static ProfileLease Open(string path, string legacyDownloads, out bool legacySourceChanged, bool temporary = false,
        Func<string, long>? availableBytes = null, Action? beforePublish = null, Action<string, long>? progress = null,
        Action<Exception>? backupFailed = null, IProfileCopyAccess? copyAccess = null, Action<string[]>? mediaLinksSkipped = null,
        CancellationToken token = default)
    {
        ProfileCopyOperation operation = new(progress, copyAccess, token);
        token.ThrowIfCancellationRequested();
        string directory = ProfileLease.NormalizeDirectory(path);
        if (Directory.GetParent(directory) is null)
            throw new InvalidDataException("A filesystem root cannot be used as an upgrade source.");

        string generation = directory + GenerationSuffix;
        legacySourceChanged = false;
        // After publication the source is only probed for an informational notice. Acquiring it could
        // create a missing directory or fail on a folder that has been replaced, locked or made read-only.
        if (!temporary && HasPublishedGeneration(directory))
            return OpenWorking(directory, generation, availableBytes, beforePublish, operation, backupFailed, mediaLinksSkipped,
                out legacySourceChanged);

        ProfileSnapshot.CheckProfileEntry(directory);
        string manifestPath = Path.Combine(directory, ProfileManifest.FileName);
        ProfileSnapshot.CheckProfileEntry(manifestPath);
        // Acquiring the lease can create protocol and lock files in the original profile.
        Dictionary<string, ResolvedProfileDownloadRoot>? resolvedDownloadRoots = null;
        if (!temporary && Directory.Exists(directory) && !File.Exists(manifestPath))
        {
            ProfileSnapshot.CheckProfileTree(directory, token);
            resolvedDownloadRoots = ProfileMediaRelocation.ResolveConfiguredDownloadRoots(directory, legacyDownloads);
        }
        ProfileLease? source = null;
        try
        {
            source = ProfileLease.Acquire(directory);
            if (ProfileManifest.Read(directory) is { } existing)
            {
                legacySourceChanged = InspectWorking(source, existing, SnapshotFor(directory), null, operation, mediaLinksSkipped);
                ProfileSnapshotRequest.Process(source, existing, availableBytes, beforePublish, operation, backupFailed);
                ProfileLease current = source;
                source = null;
                return current;
            }

            if (temporary || !Directory.Exists(generation) && (source.WasEmptyAtAcquisition || HasOnlyLeaseMetadata(directory)))
            {
                ProfileLease current = source;
                source = null;
                return current;
            }

            ArchiveExportMetadataFile.RejectLinks(generation);
            if (!Directory.Exists(generation))
                Prepare(source, generation, legacyDownloads, availableBytes, beforePublish, operation, resolvedDownloadRoots);
            return OpenWorking(directory, generation, availableBytes, beforePublish, operation, backupFailed, mediaLinksSkipped,
                out legacySourceChanged);
        }
        finally
        {
            source?.Dispose();
        }
    }

    internal static bool HasPublishedGeneration(string source) => Directory.Exists(source + GenerationSuffix);

    internal static string WorkingDirectoryFor(string source)
    {
        string directory = ProfileLease.NormalizeDirectory(source);
        return HasPublishedGeneration(directory) ? Path.Combine(directory + GenerationSuffix, WorkingDirectoryName) : directory;
    }

    internal static bool NeedsCopyOrRecovery(string source)
    {
        string profile = WorkingDirectoryFor(source);
        ProfileSnapshot.CheckProfileEntry(profile);
        if (!Directory.Exists(profile)) return false;
        if (ProfileSnapshotRequest.HasPending(profile)) return true;
        ProfileSnapshot.CheckProfileEntry(Path.Combine(profile, ProfileManifest.FileName));
        if (ProfileManifest.Read(profile) is { } manifest) return manifest.State == ProfileManifest.Preparing;
        return !HasOnlyLeaseMetadata(profile);
    }

    internal static void Complete(ProfileLease lease, string[] externalRoots)
    {
        lease.RunExclusive(() =>
        {
            ProfileManifest? existing = ProfileManifest.Read(lease.ProfileDirectory);
            ProfileInstanceIdentity identity = ProfileInstanceIdentity.ReadOrCreate(lease);
            var parts = ProfileManifest.Inspect(lease.ProfileDirectory);
            ProfileManifest complete = existing is null
                ? ProfileManifest.New(identity.Id, ProfileManifest.Ready, parts, externalRoots)
                : existing with { State = ProfileManifest.Ready, Parts = parts, ExternalMediaRoots = externalRoots };
            complete.Write(lease.ProfileDirectory);
            return true;
        });
    }

    internal static string? SnapshotFor(string profile)
    {
        if (GenerationFor(profile) is not { } generation) return null;
        string snapshot = Path.Combine(generation, SnapshotDirectoryName);
        return File.Exists(Path.Combine(snapshot, ProfileSnapshot.FileName)) ? snapshot : null;
    }

    internal static string BackupStagingParent(string profile) => Path.GetDirectoryName(GenerationFor(profile) ?? profile)!;

    private static string? GenerationFor(string profile) =>
        string.Equals(Path.GetFileName(profile), WorkingDirectoryName, PathComparison)
        && Directory.GetParent(profile) is { } parent && parent.Name.EndsWith(GenerationSuffix, PathComparison)
            ? parent.FullName : null;

    private static void Prepare(ProfileLease source, string generation, string legacyDownloads,
        Func<string, long>? availableBytes, Action? beforePublish, ProfileCopyOperation operation,
        Dictionary<string, ResolvedProfileDownloadRoot>? resolvedDownloadRoots)
    {
        string staging = generation + ".pending-" + Guid.NewGuid().ToString("N");
        try
        {
            string snapshotPath = Path.Combine(staging, SnapshotDirectoryName);
            string prepared = Path.Combine(staging, WorkingDirectoryName);
            string target = Path.Combine(generation, WorkingDirectoryName);
            string stagingParent = Path.GetDirectoryName(staging)!;
            ProfileSnapshot.CreatePrivateDirectory(staging, source.ProfileDirectory, copyAccess: operation.CopyAccess);
            ProfileSnapshot.CreatePrivateDirectory(snapshotPath, source.ProfileDirectory, stagingParent, operation.CopyAccess);
            Guid id = ProfileInstanceIdentity.TryRead(source.ProfileDirectory)?.Id ?? Guid.NewGuid();
            var initial = ProfileManifest.New(id, ProfileManifest.Preparing, new(), []);
            string defaultDownloads = ProfileLease.NormalizeDirectory(legacyDownloads);
            ProfileSnapshot snapshot = ProfileSnapshot.CaptureUpgrade(source, snapshotPath, initial, defaultDownloads,
                availableBytes, operation, resolvedDownloadRoots);
            snapshot.RestoreData(snapshotPath, prepared, operation, privateStagingParent: stagingParent);
            var originalParts = ProfileManifest.Inspect(prepared, operation.Token);
            var excludedLinks = new HashSet<string>(snapshot.ExcludedMediaLinks ?? [], ProfileSnapshot.PathComparer);
            string[] external = snapshot.ManagedMedia!.Where(media => !ProfileMediaRelocation.IncludesPath(excludedLinks,
                    media.PhysicalRoot ?? media.Root))
                .SelectMany(media => media.SelectedNames is null ? new[] { media.Root }
                    : media.Files.Select(file => Path.Combine(media.Root, file.Name))).ToArray();
            string[] roots = ProfileMediaRelocation.CurrentRoots(prepared, null, external);
            snapshot = snapshot with { Profile = initial with { Parts = originalParts, ExternalMediaRoots = roots } };
            ProfileMediaRelocation.Apply(snapshot, snapshotPath, prepared, target, operation);
            snapshot.Write(snapshotPath);
            using (ProfileLease lease = ProfileLease.Acquire(prepared))
            {
                ProfileInstanceIdentity.ReadOrCreate(lease, id);
                var active = initial with { Parts = originalParts, ExternalMediaRoots = roots };
                active.Write(prepared);
            }
            beforePublish?.Invoke();
            snapshot.VerifyData(snapshotPath, operation);
            snapshot.VerifyExternalMedia(snapshotPath, operation);
            operation.Token.ThrowIfCancellationRequested();
            source.EnsureDirectoryIdentity();
            Directory.Move(staging, generation);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static ProfileLease OpenWorking(string source, string generation, Func<string, long>? availableBytes,
        Action? beforePublish, ProfileCopyOperation operation, Action<Exception>? backupFailed, Action<string[]>? mediaLinksSkipped,
        out bool legacySourceChanged)
    {
        string work = Path.Combine(generation, WorkingDirectoryName);
        ProfileSnapshot.CheckProfileEntry(work);
        ProfileSnapshot.CheckProfileEntry(Path.Combine(work, ProfileManifest.FileName));
        if (!Directory.Exists(work))
            throw new InvalidDataException("The working profile is missing from the upgrade directory.");
        string backup = Path.Combine(generation, SnapshotDirectoryName);
        ProfileLease lease = ProfileLease.Acquire(work);
        try
        {
            ProfileManifest manifest = ProfileManifest.Read(work)
                ?? throw new InvalidDataException("The working profile has no upgrade manifest.");
            legacySourceChanged = InspectWorking(lease, manifest, backup, source, operation, mediaLinksSkipped);
            ProfileSnapshotRequest.Process(lease, manifest, availableBytes, beforePublish, operation, backupFailed);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static bool InspectWorking(ProfileLease lease, ProfileManifest manifest, string? backup, string? source,
        ProfileCopyOperation operation, Action<string[]>? mediaLinksSkipped)
    {
        operation.Token.ThrowIfCancellationRequested();
        RequireIdentity(lease, manifest);
        ProfileManifest.Inspect(lease.ProfileDirectory, operation.Token);
        operation.Token.ThrowIfCancellationRequested();
        if (backup is not null)
        {
            ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
            operation.Token.ThrowIfCancellationRequested();
            VerifyUpgrade(snapshot, manifest, backup, operation);
            operation.Token.ThrowIfCancellationRequested();
            if (manifest.State == ProfileManifest.Preparing && snapshot.ExcludedMediaLinks is { Length: > 0 } links)
                mediaLinksSkipped?.Invoke(links);
            return LegacySourceChanged(snapshot, source ?? snapshot.SourceDirectory, operation);
        }
        if (manifest.State == ProfileManifest.Preparing)
            throw new InvalidDataException("The preparing profile has no pre-upgrade snapshot.");
        return false;
    }

    private static bool LegacySourceChanged(ProfileSnapshot snapshot, string source, ProfileCopyOperation operation)
    {
        if (!string.Equals(snapshot.SourceDirectory, source, PathComparison)) return true;
        try
        {
            ProfileSnapshot.CheckProfileEntry(source);
            if (!Directory.Exists(source)) return true;
            if (ProfileInstanceIdentity.TryRead(source) is { } identity)
                return identity.Id != snapshot.Profile.ProfileId;
            return !snapshot.LegacyInventoryMatches(source, operation);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException)
        {
            return true;
        }
    }

    private static void VerifyUpgrade(ProfileSnapshot snapshot, ProfileManifest manifest, string backup, ProfileCopyOperation operation)
    {
        if (snapshot.Version != ProfileSnapshot.UpgradeVersion
            || snapshot.Profile.ProfileId != manifest.ProfileId || snapshot.Profile.Generation != manifest.Generation)
            throw new InvalidDataException("The pre-upgrade snapshot does not identify a supported working generation.");
        if (manifest.State != ProfileManifest.Preparing) return;
        snapshot.VerifyData(backup, operation);
        snapshot.VerifyExternalMedia(backup, operation);
    }

    private static void RequireIdentity(ProfileLease lease, ProfileManifest manifest)
    {
        if (ProfileInstanceIdentity.TryRead(lease.ProfileDirectory)?.Id != manifest.ProfileId)
            throw new InvalidDataException("The profile identity does not match its manifest.");
    }

    private static bool HasOnlyLeaseMetadata(string directory) =>
        RegularProfileFile.EnumerateEntryPaths(directory).All(path =>
            Path.GetFileName(path) is ".meowchan-profile.lock" or ".meowchan-profile.protocol" or ".ochan-profile.lock");

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
