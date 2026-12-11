using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MeowChan.Archive;

namespace MeowChan.Persistence;

internal static class ProfileUpgrade
{
    internal const string SnapshotDirectoryName = "before-upgrade";
    internal const string WorkingDirectoryName = "profile";
    private const string GenerationSuffix = ".1.2.0";
    private const string PendingSuffix = ".pending-";
    private const string PendingOwnerFileName = ".meowchan-upgrade-owner-v1";

    internal enum StartupWork { Open, Upgrade, Backup }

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
            return OpenWorking(directory, generation, legacyDownloads, availableBytes, beforePublish, operation, backupFailed, mediaLinksSkipped,
                out legacySourceChanged);

        ProfileSnapshot.CheckProfileEntry(directory);
        string manifestPath = Path.Combine(directory, ProfileManifest.FileName);
        ProfileSnapshot.CheckProfileEntry(manifestPath);
        bool existingWithoutManifest = !temporary && Directory.Exists(directory) && !File.Exists(manifestPath);
        if (existingWithoutManifest)
        {
            // Even a read-only SQLite connection may create -shm beside an orphaned WAL.
            ProfileSqliteMaintenance.PrepareProfileCopy(directory, recover: false, preserveRollbackJournal: true);
            ProfileSnapshot.CheckProfileTree(directory, ProfileLease.NormalizeDirectory(legacyDownloads), token);
        }
        // Never acquire a writable lease for a legacy source, even if its lock
        // and protocol files are missing. Only the working copy is adopted.
        if (existingWithoutManifest && !HasOnlyLeaseMetadata(directory))
        {
            ProfileDirectoryIdentity identity = ProfileDirectoryIdentity.Capture(directory);
            using (ProfileLease.LockUpgradeSource(directory))
            using (ProfileLease.LockUpgradeSource(directory, legacy: true))
            {
                identity.EnsureMatches(directory);
                ProfileLease.ThrowIfDiscarding(directory);
                ArchiveExportMetadataFile.RejectLinks(generation);
                if (!Directory.Exists(generation))
                {
                    if (ProfileManifest.Read(directory) is not null)
                        throw new IOException("The upgrade source changed while it was being opened.");
                    Prepare(directory, identity, generation, legacyDownloads, availableBytes, beforePublish, operation);
                }
            }
            return OpenWorking(directory, generation, legacyDownloads, availableBytes, beforePublish, operation, backupFailed,
                mediaLinksSkipped, out legacySourceChanged);
        }
        ProfileLease? source = null;
        try
        {
            source = ProfileLease.Acquire(directory);
            if (ProfileManifest.Read(directory) is { } existing)
            {
                legacySourceChanged = InspectWorking(source, existing, SnapshotPathFor(directory), null, operation, mediaLinksSkipped);
                ProfileSnapshotRequest.Process(source, existing, legacyDownloads, availableBytes, beforePublish, operation, backupFailed);
                ProfileLease current = source;
                source = null;
                return current;
            }

            if (temporary || !Directory.Exists(generation) && (source.WasEmptyAtAcquisition || HasOnlyLeaseMetadata(directory)))
            {
                // A temporary profile can be reopened without a manifest after an interrupted start.
                if (temporary) RunWithRecoveredDatabases(source, token, () => true);
                ProfileLease current = source;
                source = null;
                return current;
            }

            if (!HasPublishedGeneration(directory))
                throw new IOException("The upgrade source changed while it was being opened.");
            return OpenWorking(directory, generation, legacyDownloads, availableBytes, beforePublish, operation, backupFailed, mediaLinksSkipped,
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

    internal static string RegistryDirectoryFor(string profile)
    {
        string directory = ProfileLease.NormalizeDirectory(profile);
        if (GenerationFor(directory) is not { } generation) return directory;
        string source = generation[..^GenerationSuffix.Length];
        return Path.GetFileName(source).Length > 0 ? source : directory;
    }

    internal static StartupWork StartupWorkFor(string source)
    {
        string profile = WorkingDirectoryFor(source);
        ProfileSnapshot.CheckProfileEntry(profile);
        if (!Directory.Exists(profile)) return StartupWork.Open;
        bool backupPending = ProfileSnapshotRequest.HasPending(profile);
        ProfileSnapshot.CheckProfileEntry(Path.Combine(profile, ProfileManifest.FileName));
        ProfileManifest? manifest;
        try { manifest = ProfileManifest.Read(profile); }
        catch (Exception error) when (backupPending && error is (IOException or UnauthorizedAccessException or InvalidDataException))
        {
            // Validate under the lease in Open so that a lock conflict takes precedence.
            return StartupWork.Open;
        }
        if (manifest is null)
            return HasOnlyLeaseMetadata(profile) ? StartupWork.Open : StartupWork.Upgrade;
        if (manifest.State == ProfileManifest.Preparing) return StartupWork.Upgrade;
        return backupPending ? StartupWork.Backup : StartupWork.Open;
    }

    internal static void Complete(ProfileLease lease, string[] externalRoots)
    {
        lease.RunExclusive(() =>
        {
            ProfileManifest? existing = ProfileManifest.Read(lease.ProfileDirectory);
            ProfileInstanceIdentity identity = ProfileInstanceIdentity.ReadOrCreate(lease);
            using IDisposable databaseAdmission = lease.DatabaseGate.Drain();
            ProfileInspectionSnapshot? prior = lease.TakeStartupInspection();
            Dictionary<string, ProfilePartFormat> parts = ProfileManifest.InspectForCompletion(lease, prior);
            if (existing is not null
                && existing.State == ProfileManifest.Ready
                && existing.ProfileId == identity.Id
                && PartsEqual(existing.Parts, parts)
                && existing.ExternalMediaRoots.SequenceEqual(externalRoots, ProfileSnapshot.PathComparer))
                return true;
            ProfileManifest complete = existing is null
                ? ProfileManifest.New(identity.Id, ProfileManifest.Ready, parts, externalRoots)
                : existing with { State = ProfileManifest.Ready, Parts = parts, ExternalMediaRoots = externalRoots };
            complete.Write(lease.ProfileDirectory);
            return true;
        });
    }

    private static bool PartsEqual(Dictionary<string, ProfilePartFormat> first, Dictionary<string, ProfilePartFormat> second)
    {
        if (first.Count != second.Count) return false;
        foreach (var (name, format) in first)
            if (!second.TryGetValue(name, out ProfilePartFormat? other) || format != other) return false;
        return true;
    }

    internal static string? SnapshotFor(string profile)
    {
        string? snapshot = SnapshotPathFor(profile);
        return snapshot is not null && File.Exists(Path.Combine(snapshot, ProfileSnapshot.FileName)) ? snapshot : null;
    }

    private static string? SnapshotPathFor(string profile) =>
        GenerationFor(profile) is { } generation ? Path.Combine(generation, SnapshotDirectoryName) : null;

    internal static string BackupStagingParent(string profile) => Path.GetDirectoryName(GenerationFor(profile) ?? profile)!;

    private static string? GenerationFor(string profile) =>
        string.Equals(Path.GetFileName(profile), WorkingDirectoryName, PathComparison)
        && Directory.GetParent(profile) is { } parent && parent.Name.EndsWith(GenerationSuffix, PathComparison)
            ? parent.FullName : null;

    private static void Prepare(string source, ProfileDirectoryIdentity identity, string generation, string legacyDownloads,
        Func<string, long>? availableBytes, Action? beforePublish, ProfileCopyOperation operation)
    {
        CleanInterruptedAttempts(source, identity, generation, operation.Token);
        string staging = generation + PendingSuffix + Guid.NewGuid().ToString("N");
        ProfileDirectoryIdentity? stagingIdentity = null;
        try
        {
            string snapshotPath = Path.Combine(staging, SnapshotDirectoryName);
            string prepared = Path.Combine(staging, WorkingDirectoryName);
            string stagingParent = Path.GetDirectoryName(staging)!;
            ProfileSnapshot.CreatePrivateDirectory(staging, source, copyAccess: operation.CopyAccess);
            stagingIdentity = ProfileDirectoryIdentity.Capture(staging);
            WritePendingOwner(staging, PendingOwner(identity, stagingIdentity));
            ProfileSnapshot.CreatePrivateDirectory(snapshotPath, source, stagingParent, operation.CopyAccess);
            Guid id = ProfileInstanceIdentity.TryRead(source)?.Id ?? Guid.NewGuid();
            var initial = ProfileManifest.New(id, ProfileManifest.Preparing, new(), []);
            string defaultDownloads = ProfileLease.NormalizeDirectory(legacyDownloads);
            ProfileSnapshot snapshot = ProfileSnapshot.CaptureUpgrade(source, () => identity.EnsureMatches(source),
                snapshotPath, initial, defaultDownloads, availableBytes, operation);
            snapshot.RestoreData(snapshotPath, prepared, operation, privateStagingParent: stagingParent);
            using (ProfileLease lease = ProfileLease.Acquire(prepared))
            {
                var parts = RunWithRecoveredDatabases(lease, operation.Token,
                    () => ProfileManifest.Inspect(lease, operation.Token));
                string[] roots = ProfileMediaRelocation.CurrentRoots(prepared, null, [],
                    sourceDirectory: source, legacyDownloads: defaultDownloads);
                var active = initial with { Parts = parts, ExternalMediaRoots = roots };
                snapshot = snapshot with { Profile = active };
                snapshot.Write(snapshotPath);
                ProfileInstanceIdentity.ReadOrCreate(lease, id);
                active.Write(prepared);
            }
            beforePublish?.Invoke();
            snapshot.VerifyData(snapshotPath, operation);
            snapshot.VerifyExternalMedia(snapshotPath, operation);
            operation.Token.ThrowIfCancellationRequested();
            identity.EnsureMatches(source);
            Directory.Move(staging, generation);
            TryRemovePublishedOwner(generation);
        }
        finally
        {
            if (stagingIdentity?.Matches(staging) == true) DeleteAttempt(staging);
        }
    }

    private static void CleanInterruptedAttempts(string source, ProfileDirectoryIdentity identity, string generation, CancellationToken token)
    {
        string prefix = Path.GetFileName(generation) + PendingSuffix;
        foreach (string staging in Directory.EnumerateDirectories(Path.GetDirectoryName(generation)!))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(staging);
            if (!name.StartsWith(prefix, PathComparison) || !Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _))
                continue;
            if (ProfileDirectoryIdentity.TryCapture(staging) is not { } stagingIdentity || !HasPendingOwner(staging, identity, stagingIdentity))
                continue;
            identity.EnsureMatches(source);
            stagingIdentity.EnsureMatches(staging);
            DeleteAttempt(staging);
        }
    }

    private static string PendingOwner(ProfileDirectoryIdentity source, ProfileDirectoryIdentity staging) =>
        source.RelocationToken + "\n" + staging.RelocationToken;

    private static void WritePendingOwner(string staging, string owner)
    {
        using FileStream file = new(Path.Combine(staging, PendingOwnerFileName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(Encoding.UTF8.GetBytes(owner));
        file.Flush(flushToDisk: true);
    }

    private static bool HasPendingOwner(string staging, ProfileDirectoryIdentity source, ProfileDirectoryIdentity stagingIdentity)
    {
        try
        {
            if (!ProfileDirectoryIdentity.IsOwnedByCurrentUser(staging)) return false;
            string expected = PendingOwner(source, stagingIdentity);
            return RegularProfileFile.ReadBoundedText(Path.Combine(staging, PendingOwnerFileName), expected.Length) == expected;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    private static void DeleteAttempt(string staging)
    {
        string owner = Path.Combine(staging, PendingOwnerFileName);
        // Keep the ownership marker until payload removal finishes, even if cleanup is interrupted again.
        foreach (string entry in Directory.EnumerateFileSystemEntries(staging))
        {
            if (string.Equals(entry, owner, PathComparison)) continue;
            if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0) Directory.Delete(entry, recursive: true);
            else File.Delete(entry);
        }
        File.Delete(owner);
        Directory.Delete(staging);
    }

    private static void TryRemovePublishedOwner(string generation)
    {
        try { File.Delete(Path.Combine(generation, PendingOwnerFileName)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static ProfileLease OpenWorking(string source, string generation, string legacyDownloads, Func<string, long>? availableBytes,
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
            ProfileSnapshotRequest.Process(lease, manifest, legacyDownloads, availableBytes, beforePublish, operation, backupFailed);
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
        // A published generation and a directly opened profile use the same lease + drain scope.
        ProfileInspectionSnapshot inspected = RunWithRecoveredDatabases(lease, operation.Token,
            () => ProfileManifest.InspectWithIdentities(lease, operation.Token));
        lease.RecordStartupInspection(inspected);
        operation.Token.ThrowIfCancellationRequested();
        if (backup is not null)
        {
            // Probe the directory entry, not its index: absence is allowed only after
            // admission. An existing entry with a missing index is still an error.
            if (manifest.State == ProfileManifest.Ready && !RegularProfileFile.TryGetEntryAttributes(backup, out _))
                return false;
            ProfileSnapshot snapshot = ProfileSnapshot.Read(backup);
            operation.Token.ThrowIfCancellationRequested();
            VerifyUpgrade(snapshot, manifest, backup, operation);
            operation.Token.ThrowIfCancellationRequested();
            if (manifest.State == ProfileManifest.Preparing)
            {
                lease.StartupPluginCopy = (snapshot.SourceDirectory, snapshot.Files.Where(file =>
                    ProfileSnapshot.PathComparer.Equals(Path.GetDirectoryName(file.Name), "plugins")).ToArray());
                if (snapshot.ExcludedMediaLinks is { Length: > 0 } links) mediaLinksSkipped?.Invoke(links);
            }
            return LegacySourceChanged(snapshot, source ?? snapshot.SourceDirectory, operation);
        }
        if (manifest.State == ProfileManifest.Preparing)
            throw new InvalidDataException("The preparing profile has no pre-upgrade snapshot.");
        return false;
    }

    private static T RunWithRecoveredDatabases<T>(ProfileLease lease, CancellationToken token, Func<T> operation) =>
        lease.RunExclusive(() =>
        {
            token.ThrowIfCancellationRequested();
            using IDisposable databases = lease.DrainDatabaseSessions(forCopy: false);
            token.ThrowIfCancellationRequested();
            return operation();
        });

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
