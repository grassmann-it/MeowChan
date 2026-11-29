using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MeowChan.Archive;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

internal sealed class ProfileSnapshotRequestException(Exception cause)
    : IOException("The scheduled profile backup failed. The request is still pending.", cause);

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

    // Profile-level control files are inventoried separately from the restorable payload.
    internal static bool IsRequestMetadata(string name) => name == RequestName
        || (name.StartsWith(RequestName + PendingSuffix, StringComparison.Ordinal)
            && Guid.TryParseExact(name.AsSpan(RequestName.Length + PendingSuffix.Length), "N", out _));

    internal static bool HasPending(string profile) => File.Exists(Path.Combine(profile, RequestName));

    internal static void Schedule(ProfileLease lease, ProfileAdmissionToken admission) => lease.RunStoreWrite(admission, () =>
    {
        lease.EnsureDirectoryIdentity();
        string path = Path.Combine(lease.ProfileDirectory, RequestName);
        if (ReadRequest(lease.ProfileDirectory) is null)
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
            if (!Directory.Exists(root)) ProfileSnapshot.CreatePrivateDirectory(root, lease.ProfileDirectory);
            string path = ProfileSnapshot.Child(root, RetentionName);
            ProfileSnapshot.PublishJson(path, retention, Json);
            return true;
        });

    internal static ProfileSnapshotStatus ReadStatus(string profile)
    {
        string root = BackupRoot(profile);
        List<ProfileSnapshotEntry> entries = ManualSnapshots(profile, root).ToList();
        if (ProfileUpgrade.SnapshotFor(profile) is { } upgrade)
            entries.Add(Describe(upgrade, ProfileSnapshot.Read(upgrade), beforeUpgrade: true));
        return new(ReadRequest(profile).HasValue, ReadRetention(root),
            entries.OrderByDescending(entry => entry.CreatedUtc).ToArray());
    }

    internal static void Process(ProfileLease lease, ProfileManifest manifest, Func<string, long>? availableBytes,
        Action? beforePublish, ProfileCopyOperation operation)
    {
        if (manifest.State != ProfileManifest.Ready) return;
        try
        {
            if (ReadRequest(lease.ProfileDirectory) is { } request)
                Fulfill(lease, manifest, request, availableBytes, beforePublish, operation);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or OperationCanceledException or SqliteException)
        {
            throw new ProfileSnapshotRequestException(error);
        }
    }

    private static void Fulfill(ProfileLease lease, ProfileManifest manifest, Guid request,
        Func<string, long>? availableBytes, Action? beforePublish, ProfileCopyOperation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        lease.EnsureDirectoryIdentity();
        string profile = lease.ProfileDirectory;
        string root = BackupRoot(profile);
        int retention = ReadRetention(root);
        if (!Directory.Exists(root)) ProfileSnapshot.CreatePrivateDirectory(root, profile);
        string name = request.ToString("N");
        string destination = ProfileSnapshot.Child(root, name);
        if (!Directory.Exists(destination))
            Capture(lease, manifest, root, name, destination, availableBytes, beforePublish, operation);
        else
            ReadManual(profile, destination).VerifyData(destination, operation);

        // The published directory doubles as the receipt across an interrupted startup.
        // Prune only after publication and keep this receipt until the request is cleared.
        foreach (string retired in Directory.EnumerateDirectories(root, RetiredSuffix + "*"))
            if (Guid.TryParseExact(Path.GetFileName(retired).AsSpan(RetiredSuffix.Length), "N", out _))
            {
                operation.Token.ThrowIfCancellationRequested();
                DeleteDirectory(retired);
            }

        foreach (ProfileSnapshotEntry old in ManualSnapshots(profile, root)
            .Where(entry => !string.Equals(entry.Path, destination, PathComparison))
            .OrderByDescending(entry => entry.CreatedUtc).ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .Skip(retention - 1).ToArray())
        {
            operation.Token.ThrowIfCancellationRequested();
            string retired = ProfileSnapshot.Child(root, RetiredSuffix + Path.GetFileName(old.Path));
            Directory.Move(old.Path, retired);
            DeleteDirectory(retired);
        }
        operation.Token.ThrowIfCancellationRequested();
        lease.EnsureDirectoryIdentity();
        File.Delete(Path.Combine(profile, RequestName));
    }

    private static void Capture(ProfileLease lease, ProfileManifest manifest, string root, string name,
        string destination, Func<string, long>? availableBytes, Action? beforePublish, ProfileCopyOperation operation)
    {
        string staging = ProfileSnapshot.Child(root, PendingSuffix + name);
        string stagingParent = Path.GetDirectoryName(root)!;
        DeleteDirectory(staging);
        try
        {
            ProfileSnapshot.CreatePrivateDirectory(staging, lease.ProfileDirectory, stagingParent);
            ProfileSnapshot snapshot = ProfileSnapshot.CaptureManual(lease, staging, manifest, availableBytes, operation);
            string trial = Path.Combine(staging, "trial-restore");
            snapshot.RestoreData(staging, trial, operation, privateStagingParent: stagingParent);
            snapshot = snapshot with { Profile = manifest with { Parts = ProfileManifest.Inspect(trial) } };
            Directory.Delete(trial, recursive: true);
            snapshot.Write(staging);
            beforePublish?.Invoke();
            snapshot.VerifyData(staging, operation);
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
        string? json = RegularProfileFile.ReadBoundedText(path, 64);
        try { return json is null ? null : JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException error) { throw new InvalidDataException("The profile backup control file is damaged.", error); }
    }

    private static IEnumerable<ProfileSnapshotEntry> ManualSnapshots(string profile, string root)
    {
        if (!Directory.Exists(root)) yield break;
        foreach (string directory in Directory.EnumerateDirectories(root))
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out _))
                yield return Describe(directory, ReadManual(profile, directory), beforeUpgrade: false);
    }

    private static ProfileSnapshot ReadManual(string profile, string path)
    {
        ProfileSnapshot snapshot = ProfileSnapshot.Read(path);
        if (snapshot.Version != ProfileSnapshot.ManualVersion || !string.Equals(profile, snapshot.SourceDirectory, PathComparison))
            throw new InvalidDataException("The manual backup does not match the profile directory and format.");
        return snapshot;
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
