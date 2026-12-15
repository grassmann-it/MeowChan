using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MeowChan.Archive;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

internal sealed record ProfileSnapshotEntry(string Path, DateTimeOffset CreatedUtc, long Bytes, bool BeforeUpgrade);
internal sealed record ProfileSnapshotStatus(bool Pending, int Retention, IReadOnlyList<ProfileSnapshotEntry> Entries);

internal static class ProfileSnapshotRequest
{
    internal const int DefaultRetention = 3;
    internal const int MinimumRetention = 1;
    internal const int MaximumRetention = 20;
    private const string RequestName = ".meowchan-profile-backup-request";
    private const string RetentionName = "retention.json";
    private const string PendingSuffix = ".pending-";
    private const string RetiredSuffix = ".retired-";
    private static readonly JsonSerializerOptions Json = new();

    // Only regular files at the profile root are eligible for this exclusion.
    internal static bool IsRequestMetadata(string name) => name == RequestName
        || (name.StartsWith(RequestName + PendingSuffix, StringComparison.Ordinal)
            && Guid.TryParseExact(name.AsSpan(RequestName.Length + PendingSuffix.Length), "N", out _));

    internal static bool HasPending(string profile) => File.Exists(Path.Combine(profile, RequestName));

    internal static void Schedule(ProfileLease lease, ProfileAdmissionToken admission) => lease.RunStoreWrite(admission, () =>
    {
        lease.EnsureDirectoryIdentity();
        string path = Path.Combine(lease.ProfileDirectory, RequestName);
        // A startup can still retry its receipt, but an explicit new request must
        // not be bound to an incomplete target or a failed publication forever.
        // Validate the existing control file before replacing it; leave all copies alone.
        _ = ReadRequest(lease.ProfileDirectory);
        ProfileSnapshot.PublishJson(path, Guid.NewGuid(), Json);
        return true;
    });

    internal static void SetRetention(ProfileLease lease, ProfileAdmissionToken admission, int retention) =>
        lease.RunStoreWrite(admission, () =>
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(retention, MinimumRetention);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(retention, MaximumRetention);
            lease.EnsureDirectoryIdentity();
            string root = BackupRoot(lease.ProfileDirectory);
            if (!Directory.Exists(root))
                ProfileSnapshot.CreatePrivateDirectory(root, lease.ProfileDirectory, ProfileUpgrade.BackupStagingParent(lease.ProfileDirectory));
            string path = ProfileSnapshot.Child(root, RetentionName);
            ProfileSnapshot.PublishJson(path, retention, Json);
            return true;
        });

    internal static ProfileSnapshotStatus ReadStatus(string profile)
    {
        profile = ProfileLease.NormalizeDirectory(profile);
        string root = BackupRoot(profile);
        List<ProfileSnapshotEntry> entries = ProfileManifest.Read(profile) is { } manifest
            ? ManualSnapshots(profile, root, manifest)
                .Select(entry => Describe(entry.Path, entry.Snapshot, beforeUpgrade: false)).ToList() : [];
        if (ProfileUpgrade.SnapshotFor(profile) is { } upgrade)
            entries.Add(Describe(upgrade, ProfileSnapshot.Read(upgrade), beforeUpgrade: true));
        return new(ReadRequest(profile).HasValue, ReadRetention(root),
            entries.OrderByDescending(entry => entry.CreatedUtc).ToArray());
    }

    internal static void Process(ProfileLease lease, ProfileManifest manifest, string legacyDownloads, Func<string, long>? availableBytes,
        Action? beforePublish, ProfileCopyOperation operation, Action<Exception>? backupFailed)
    {
        if (manifest.State != ProfileManifest.Ready) return;
        try
        {
            if (ReadRequest(lease.ProfileDirectory) is { } request)
                Fulfill(lease, manifest, request, legacyDownloads, availableBytes, beforePublish, operation);
        }
        // A backup must never keep the profile from starting: any non-fatal failure (for example DriveInfo on a UNC
        // path) is reported and the stores open; the request stays pending for a later start.
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            operation.Token.ThrowIfCancellationRequested();
            lease.EnsureDirectoryIdentity();
            backupFailed?.Invoke(error);
        }
    }

    private static void Fulfill(ProfileLease lease, ProfileManifest manifest, Guid request, string legacyDownloads,
        Func<string, long>? availableBytes, Action? beforePublish, ProfileCopyOperation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        lease.EnsureDirectoryIdentity();
        string profile = lease.ProfileDirectory;
        string root = BackupRoot(profile);
        string stagingParent = ProfileUpgrade.BackupStagingParent(profile);
        int retention = ReadRetention(root);
        if (!Directory.Exists(root))
            ProfileSnapshot.CreatePrivateDirectory(root, profile, stagingParent, operation.CopyAccess);
        string name = request.ToString("N");
        string destination = ProfileSnapshot.Child(root, name);
        if (!Directory.Exists(destination))
            Capture(lease, manifest, root, stagingParent, destination, legacyDownloads, availableBytes, beforePublish, operation);
        else
        {
            ProfileSnapshot snapshot = TryReadManual(profile, destination, manifest)
                ?? throw new InvalidDataException("The published manual backup does not match the profile.");
            snapshot.VerifyData(destination, operation);
            // Older versions could publish a receipt before syncing its tree.
            FlushSnapshotTree(destination, snapshot, operation);
        }

        if (!OperatingSystem.IsWindows())
        {
            // Commit the rename, and the backup root itself if it was just created,
            // before retention can remove any older copy.
            FlushDirectory(root, operation);
            FlushDirectory(Path.GetDirectoryName(root)!, operation);
        }

        // The published directory doubles as the receipt across an interrupted startup.
        // Prune only after publication and keep this receipt until the request is cleared.
        foreach (string retired in Directory.EnumerateDirectories(root, RetiredSuffix + "*"))
        {
            operation.Token.ThrowIfCancellationRequested();
            if (Guid.TryParseExact(Path.GetFileName(retired).AsSpan(RetiredSuffix.Length), "N", out _))
                DeleteRetired(retired);
        }

        // An incomplete receipt from an earlier request must not displace a
        // usable predecessor. Leave unverifiable copies untouched.
        foreach (var old in ManualSnapshots(profile, root, manifest)
            .Where(entry => !string.Equals(entry.Path, destination, PathComparison))
            .Where(entry => CanPrune(entry.Path, entry.Snapshot, operation))
            .OrderByDescending(entry => entry.Snapshot.CreatedUtc).ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .Skip(retention - 1).ToArray())
        {
            operation.Token.ThrowIfCancellationRequested();
            string retired = ProfileSnapshot.Child(root, RetiredSuffix + Guid.NewGuid().ToString("N"));
            Directory.Move(old.Path, retired);
            DeleteRetired(retired);
        }
        operation.Token.ThrowIfCancellationRequested();
        lease.EnsureDirectoryIdentity();
        File.Delete(Path.Combine(profile, RequestName));

        void DeleteRetired(string path)
        {
            if (TryReadManual(profile, path, manifest) is { } snapshot && CanPrune(path, snapshot, operation))
                DeleteDirectory(path);
        }
    }

    private static void FlushSnapshotTree(string directory, ProfileSnapshot snapshot, ProfileCopyOperation operation)
    {
        if (OperatingSystem.IsWindows()) return;
        // Capture already flushed file contents (including the index). Sync their
        // directory entries bottom-up before the staging name can be published.
        string data = ProfileSnapshot.Child(directory, ProfileSnapshot.DataName);
        foreach (string child in snapshot.Directories.OrderDescending(StringComparer.Ordinal))
            FlushDirectory(ProfileSnapshot.Child(data, child), operation);
        FlushDirectory(data, operation);
        FlushDirectory(directory, operation);
    }

    private static void FlushDirectory(string path, ProfileCopyOperation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        var identity = ProfileDirectoryIdentity.Capture(path);
        using var handle = identity.OpenMatchingDirectory(path);
        operation.BeforeBackupDirectoryFlushForTests?.Invoke(path);
        ProfileDirectoryIdentity.FlushPosixDirectory(handle);
        identity.EnsureMatches(path);
    }

    private static void Capture(ProfileLease lease, ProfileManifest manifest, string root, string stagingParent,
        string destination, string legacyDownloads, Func<string, long>? availableBytes, Action? beforePublish, ProfileCopyOperation operation)
    {
        string staging = ProfileSnapshot.Child(root, PendingSuffix + Guid.NewGuid().ToString("N"));
        ProfileSnapshot.CreatePrivateDirectory(staging, lease.ProfileDirectory, stagingParent, operation.CopyAccess);
        try
        {
            ProfileSnapshot snapshot = ProfileSnapshot.CaptureManual(lease, staging, manifest, legacyDownloads, availableBytes, operation);
            string trial = Path.Combine(staging, "trial-restore");
            snapshot.RestoreData(staging, trial, operation, privateStagingParent: stagingParent);
            snapshot = snapshot with { Profile = manifest with { Parts = ProfileManifest.Inspect(trial) } };
            Directory.Delete(trial, recursive: true);
            snapshot.Write(staging);
            beforePublish?.Invoke();
            snapshot.VerifyData(staging, operation);
            FlushSnapshotTree(staging, snapshot, operation);
            operation.Token.ThrowIfCancellationRequested();
            lease.EnsureDirectoryIdentity();
            Directory.Move(staging, destination);
        }
        finally { DeleteDirectory(staging); }
    }

    private static string BackupRoot(string profile)
    {
        string root = ProfileLease.NormalizeDirectory(profile) + ".backups";
        ArchiveExportMetadataFile.RejectLinks(root);
        return root;
    }

    private static Guid? ReadRequest(string profile)
    {
        Guid? request = ReadValue<Guid>(ProfileSnapshot.Child(profile, RequestName));
        return request == Guid.Empty ? throw new InvalidDataException("The profile backup request is invalid.") : request;
    }

    private static int ReadRetention(string root)
    {
        // The settings file is optional, and the backup directory itself is
        // created only on the first change or capture.
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.Directory) == 0)
                throw new InvalidDataException("The profile backup location is not a directory.");
        }
        catch (FileNotFoundException) { return DefaultRetention; }
        catch (DirectoryNotFoundException) { return DefaultRetention; }

        int retention = ReadValue<int>(ProfileSnapshot.Child(root, RetentionName)) ?? DefaultRetention;
        return retention is >= MinimumRetention and <= MaximumRetention
            ? retention : throw new InvalidDataException("The profile backup retention is invalid.");
    }

    private static T? ReadValue<T>(string path) where T : struct
    {
        string? json = RegularProfileFile.ReadBoundedText(path, 64, countDiskRead: true);
        try { return json is null ? null : JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException error) { throw new InvalidDataException("The profile backup control file is damaged.", error); }
    }

    private static IEnumerable<(string Path, ProfileSnapshot Snapshot)> ManualSnapshots(string profile, string root, ProfileManifest manifest)
    {
        if (!Directory.Exists(root)) yield break;
        foreach (string directory in Directory.EnumerateDirectories(root))
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out _)
                && TryReadManual(profile, directory, manifest) is { } snapshot)
                yield return (directory, snapshot);
    }

    private static bool CanPrune(string path, ProfileSnapshot snapshot, ProfileCopyOperation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        try
        {
            snapshot.VerifyData(path, operation);
            // The profile inventory skips lease files. A backup should never contain them.
            string data = Path.Combine(path, ProfileSnapshot.DataName);
            if (RegularProfileFile.TryGetEntryAttributes(Path.Combine(data, ".meowchan-profile.lock"), out _)
                || RegularProfileFile.TryGetEntryAttributes(Path.Combine(data, ".ochan-profile.lock"), out _)) return false;

            bool indexFound = false, dataFound = false;
            foreach (string entry in RegularProfileFile.EnumerateEntryPaths(path))
            {
                switch (Path.GetFileName(entry))
                {
                    case ProfileSnapshot.FileName: indexFound = true; break;
                    case ProfileSnapshot.DataName: dataFound = true; break;
                    default: return false;
                }
            }
            return indexFound && dataFound;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    private static ProfileSnapshot? TryReadManual(string profile, string path, ProfileManifest manifest)
    {
        ProfileSnapshot snapshot;
        try { snapshot = ProfileSnapshot.Read(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        return snapshot.Version == ProfileSnapshot.ManualVersion
            && snapshot.Profile.State == ProfileManifest.Ready
            && string.Equals(profile, snapshot.SourceDirectory, PathComparison)
            && snapshot.Profile.ProfileId == manifest.ProfileId && snapshot.Profile.Generation == manifest.Generation
            ? snapshot : null;
    }

    private static ProfileSnapshotEntry Describe(string path, ProfileSnapshot snapshot, bool beforeUpgrade) =>
        new(path, snapshot.CreatedUtc, snapshot.Files.Sum(file => file.Length), beforeUpgrade);

    private static void DeleteDirectory(string path)
    {
        ArchiveExportMetadataFile.RejectLinks(path);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
