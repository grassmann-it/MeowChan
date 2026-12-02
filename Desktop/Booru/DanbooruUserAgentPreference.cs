using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.Secrets;

namespace MeowChan.Desktop.Booru;

/// <summary>Profile-local consent for sending a manually supplied identifier in the metadata User-Agent.</summary>
internal sealed class DanbooruUserAgentPreference
{
    private sealed record Consent(int Version, string UserId, Guid ProfileId, string DirectoryFingerprint);
    private const int CurrentVersion = 2;
    private const int MaximumBytes = 256;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true };

    private readonly ProfileLease _lease;
    private readonly object _gate;
    private readonly string _path;
    private string? _userId;

    internal DanbooruUserAgentPreference(ProfileLease lease, object gate)
    {
        _lease = lease;
        _gate = gate;
        _path = Path.Combine(lease.ProfileDirectory, BooruSecretReference.DanbooruUserAgentFileName);
        try
        {
            _userId = lease.RunExclusive(() =>
            {
                lease.EnsureDirectoryIdentity();
                string? json = RegularProfileFile.ReadBoundedText(_path, MaximumBytes);
                if (json is null) return null;
                // Neither the legacy JSON string nor the directory-only v1 record identifies the approving profile.
                Consent? consent = JsonSerializer.Deserialize<Consent>(json, Json);
                return consent is { Version: CurrentVersion } && BooruUserAgent.IsValidUserId(consent.UserId)
                    && consent.ProfileId == ProfileInstanceIdentity.TryRead(lease.ProfileDirectory)?.Id
                    && MatchesDirectory(consent.DirectoryFingerprint) ? consent.UserId : null;
            });
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException
            or UnauthorizedAccessException or InvalidOperationException) { }
    }

    internal string? UserId
    {
        get { lock (_gate) return _lease.IsHeld ? _userId : null; }
    }

    internal void SetUserId(string? approvedId)
    {
        if (approvedId is not null && !BooruUserAgent.IsValidUserId(approvedId))
            throw new ArgumentException(BooruUserAgent.InvalidDanbooruUserIdMessage, nameof(approvedId));

        lock (_gate)
        {
            using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter();
            _lease.RunStoreWrite(admission, () =>
            {
                _lease.EnsureDirectoryIdentity();
                if (approvedId is null) File.Delete(_path);
                else
                {
                    Guid profileId = ProfileInstanceIdentity.ReadOrCreate(_lease).Id;
                    string directory = _lease.ProfileDirectory;
                    var identity = ProfileDirectoryIdentity.Capture(directory);
                    string location = TryGetOnDiskSpelling(directory, identity) ?? directory;
                    _lease.EnsureDirectoryIdentity();
                    ProfileSnapshot.PublishJson(_path, new Consent(CurrentVersion, approvedId, profileId,
                        DirectoryFingerprint(location, identity)), Json);
                }
                _userId = approvedId;
                return true;
            });
        }
    }

    private bool MatchesDirectory(string fingerprint)
    {
        string directory = _lease.ProfileDirectory;
        var identity = ProfileDirectoryIdentity.Capture(directory);
        // Keep v2 records written with the spelling originally supplied to the lease readable.
        bool matches = fingerprint == DirectoryFingerprint(directory, identity)
            || (TryGetOnDiskSpelling(directory, identity) is { } location && location != directory
                && fingerprint == DirectoryFingerprint(location, identity));
        if (matches) _lease.EnsureDirectoryIdentity();
        return matches;
    }

    private static string DirectoryFingerprint(string directory, ProfileDirectoryIdentity identity)
    {
        string path = ProfileInstanceIdentity.PathFingerprint(directory);
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(path + ":" + identity.DiscardToken)));
    }

    private static string? TryGetOnDiskSpelling(string directory, ProfileDirectoryIdentity identity)
    {
        if (OperatingSystem.IsWindows()) return null; // Existing Windows fingerprints already normalize case.
        // Walk the spelled path, without resolving ancestor symlinks or folding case on a
        // case-sensitive volume. Accept a different spelling only for the same filesystem entry.
        string parent = Path.GetPathRoot(directory)!;
        try
        {
            foreach (string part in directory[parent.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                string requested = Path.Combine(parent, part);
                string? found = null;
                foreach (string entry in Directory.EnumerateFileSystemEntries(parent))
                {
                    string name = Path.GetFileName(entry);
                    if (name == part) { found = entry; break; }
                    if (found is null && name.Equals(part, StringComparison.OrdinalIgnoreCase)
                        && ProfileDirectoryIdentity.TryCaptureEntry(requested) is { } requestedIdentity
                        && ProfileDirectoryIdentity.TryCaptureEntry(entry) is { } entryIdentity
                        && requestedIdentity.SameDirectory(entryIdentity))
                        found = entry;
                }
                if (found is null) return null;
                parent = found;
            }
            return identity.Matches(parent) ? parent : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
