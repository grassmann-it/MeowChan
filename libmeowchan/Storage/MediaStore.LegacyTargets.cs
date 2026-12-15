using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Persistence;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    // A restore pass may consult the same manifest for hundreds of pre-checksum rows.
    // Keep only the last read, scoped to this thread, and invalidate it on a path or identity change.
    internal sealed class LegacyTargetManifest
    {
        private static readonly string[] ManifestNames = [ManifestFileName, ClaimedManifest, LegacyManifestFileName];
        private string? _path;
        private ManifestRead? _read;
        private HashSet<string>? _conflictingNames;

        internal static bool ExistsIn(string directory) => ManifestNames.Any(name =>
            RegularProfileFile.TryGetEntryAttributes(Path.Combine(directory, name), out _));

        private ManifestRead? Read(MediaWork row, CancellationToken token)
        {
            string directory = Path.GetDirectoryName(row.DestinationPath)!;
            foreach (string manifestName in ManifestNames)
            {
                string path = Path.Combine(directory, manifestName);
                if (!RegularProfileFile.TryGetEntryAttributes(path, out _)) continue;
                if (RegularProfileFile.TryGetIdentity(path) is not { } identity) return null;
                if (_path != path || _read?.Identity != identity)
                {
                    using var handle = ProfileDirectoryIdentity.OpenDirectory(directory);
                    _read = ReadManifestAsync(directory, manifestName, token, handle, allowRecall: false,
                        durable: OperatingSystem.IsLinux(), storageCheck: true).GetAwaiter().GetResult();
                    _path = path;
                    _conflictingNames = null;
                    if (_read.Manifest.Assets.Values.Any(asset => asset?.Entry == null))
                        _read = _read with { Corrupt = true };
                }
                return _read is { Corrupt: false } && _read.Identity == identity ? _read : null;
            }
            return NewManifestRead(corrupt: false, missing: true);
        }

        internal bool TryGetChecksum(MediaWork row, CancellationToken token, out string? sha256)
        {
            sha256 = null;
            if (Read(row, token) is not { } read) return false;
            var manifest = read.Manifest;
            string directory = Path.GetDirectoryName(row.DestinationPath)!;
            string name = Path.GetFileName(row.DestinationPath);
            manifest.AssetsByRequestedName ??= manifest.Assets.Values.ToLookup(asset => asset.RequestedFileName, StringComparer.Ordinal);
            foreach (var asset in manifest.AssetsByRequestedName[name])
            {
                var entry = asset.Entry;
                if (!IsValidAssetEntry(directory, name, entry) || entry.FileName != name || entry.Variant != row.Variant
                    || entry.MediaIdentifier != row.MediaIdentifier || entry.SourceUrl != row.DownloadUrl
                    || sha256 != null && sha256 != entry.Sha256) return false;
                sha256 = entry.Sha256;
            }
            return true;
        }

        // Bind the statx version of the manifest actually parsed to the exact published asset and length.
        // An older journal without an asset id needs one unambiguous original in this manifest.
        internal VerifiedOriginalStamp? CaptureLinuxStamp(MediaWork row, CancellationToken token, bool upgrade)
        {
            ManifestRead? read;
            try { read = OperatingSystem.IsLinux() ? Read(row, token) : null; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
            if (read?.ReceiptIdentity is not { } revision
                || Path.GetFileName(_path) == ClaimedManifest) return null;
            string directory = Path.GetDirectoryName(row.DestinationPath)!;
            string name = Path.GetFileName(row.DestinationPath);
            string? knownId = row.CommittedAssetId ?? row.VerificationReceipt?.Stamp?.AssetId;
            MediaManifestAsset? asset;
            if (knownId != null)
            {
                if (!read.Manifest.Assets.TryGetValue(knownId, out asset)) return null;
            }
            else
            {
                read.Manifest.AssetsByRequestedName ??= read.Manifest.Assets.Values.ToLookup(a => a.RequestedFileName, StringComparer.Ordinal);
                string? journalSha = row.LegacyTarget?.Sha256 ?? row.LocalOriginal?.Sha256 ?? row.ExpectedSha256;
                var candidates = read.Manifest.AssetsByRequestedName[name].Where(a => a.Entry.MediaIdentifier == row.MediaIdentifier
                    && a.Entry.Variant == row.Variant && a.Entry.SourceUrl == row.DownloadUrl
                    && (journalSha == null || string.Equals(a.Entry.Sha256, journalSha, StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
                if (candidates.Length != 1) return null;
                asset = candidates[0];
            }
            if (asset == null || asset.RequestedFileName != name || !IsValidAssetEntry(directory, name, asset.Entry)) return null;
            var entry = asset.Entry;
            _conflictingNames ??= read.Manifest.Assets.Values.GroupBy(a => a.Entry.FileName, StringComparer.Ordinal)
                .Where(group => group.Any(a => a.Entry.Length != group.First().Entry.Length
                    || !string.Equals(a.Entry.Sha256, group.First().Entry.Sha256, StringComparison.OrdinalIgnoreCase)))
                .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            if (_conflictingNames.Contains(entry.FileName)) return null;
            string id = GetAssetId(name, entry);
            if (knownId != null && knownId != id || entry.MediaIdentifier != row.MediaIdentifier || entry.Variant != row.Variant
                || knownId == null && entry.SourceUrl != row.DownloadUrl || !Agrees(row.ExpectedSha256) || !Agrees(row.LegacyTarget?.Sha256)
                || !Agrees(row.LocalOriginal?.Sha256)
                || row.ExpectedSha1 != null && (entry.Sha1 == null || !SameBase64Digest(row.ExpectedSha1, entry.Sha1))
                || knownId == null && (row.ExpectedSize is long size && size != entry.Length
                    || row.ExpectedMd5 != null && (string.IsNullOrEmpty(entry.Md5) || !SameBase64Digest(row.ExpectedMd5, entry.Md5)))
                || row.AttachmentReferences.Any(reference => !read.Manifest.AttachmentBindings.TryGetValue(reference.RevisionKey, out var binding)
                    || binding.AssetId != id || binding.Reference != reference || binding.AcquisitionRevisionKey != row.AcquisitionRevisionKey))
                return null;

            string path = Path.Combine(directory, entry.FileName);
            if (MediaReceiptFile.Read(path) is not { } file || file.Size != entry.Length
                || ProfileDirectoryIdentity.TryCapture(directory)?.Key.Device != unchecked((ulong)file.Device)) return null;
            if (upgrade && (row.LegacyTarget?.Mismatch != null
                || row.LegacyTarget?.File is { } legacy && (path != row.DestinationPath || !MatchesOldStamp(legacy, file))
                || row.LocalOriginal is { } local && (local.Name != entry.FileName || !MatchesOldStamp(local.FileIdentity, file))
                || row.VerificationReceipt is { } old && (old.Stamp is not { } stamp || stamp.OriginalPath != path
                    || stamp.AssetId != null && stamp.AssetId != id || !MatchesOldStamp(stamp.File, file)
                    || !MatchesOldStamp(stamp.Manifest, revision)))) return null;

            var result = new VerifiedOriginalStamp(path, file, revision, id, LegacyManifest: Path.GetFileName(_path) == LegacyManifestFileName);
            return result.Matches() ? result : null;

            bool Agrees(string? sha) => sha == null || string.Equals(sha, entry.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        private static bool MatchesOldStamp(RegularProfileFileIdentity old, RegularProfileFileIdentity current) =>
            old.Device == current.Device && old.Inode == current.Inode && old.InodeHigh == current.InodeHigh
            && old.Size == current.Size && old.ModifiedSeconds == current.ModifiedSeconds && old.ModifiedNanoseconds == current.ModifiedNanoseconds
            && (old.ChangedSeconds == 0 && old.ChangedNanoseconds == 0 || old.ChangedSeconds == current.ChangedSeconds
                && old.ChangedNanoseconds == current.ChangedNanoseconds);
    }

    // A conflict filename ends in ".<sha256>[.<number>]<extension>". The requested stem
    // can itself contain dots in an older layout.
    private static bool IsLegacyConflictName(string name, string stem, string extension)
    {
        int dot = stem.LastIndexOf('.');
        if (dot < 0) return false;
        if (ConflictDigest(name, stem[..(dot + 1)], extension, matchJournalName: true) != null) return true;
        if (dot == 0) return false;
        dot = stem.LastIndexOf('.', dot - 1);
        return dot >= 0 && ConflictDigest(name, stem[..(dot + 1)], extension, matchJournalName: true) != null;
    }

    internal static bool IsStorageTargetName(string name) => IsSafeFileName(name) && !IsMetadataName(name)
        && !IsLegacyConflictName(name, Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));

    // Asset IDs bind the requested and actual names as well as the bytes. A same-size
    // occupant at the nominal path cannot stand in for a known conflict publication.
    internal (RegularProfileFileIdentity File, string Sha256)? IdentifyLegacyOriginal(MediaWork row,
        LegacyTargetManifest? manifest, CancellationToken token) => IdentifyLegacyOriginal(row, manifest, token, out _, out _);

    /// <summary>
    /// As above; <paramref name="mismatch"/> is the identity of the file when its bytes were measured, stayed unchanged
    /// during the read and did not match the row. Every other refusal (no file, an unsafe name, a change during the
    /// read) leaves it null, so only a measured mismatch is remembered.
    /// </summary>
    internal (RegularProfileFileIdentity File, string Sha256)? IdentifyLegacyOriginal(MediaWork row,
        LegacyTargetManifest? manifest, CancellationToken token, out RegularProfileFileIdentity? mismatch,
        out bool changedDuringRead, VerifiedOriginalStamp? candidate = null)
    {
        mismatch = null;
        changedDuringRead = false;
        string path = candidate?.OriginalPath ?? row.DestinationPath;
        string name = Path.GetFileName(row.DestinationPath);
        string actualName = Path.GetFileName(path);
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        string? publishedAsset = row.CommittedAssetId ?? row.VerificationReceipt?.Stamp?.AssetId;
        // A committed asset identifies the actual bytes, including an explicitly accepted
        // provider size/MD5 mismatch. Provider-only rows have no such independent evidence.
        bool checkMd5 = publishedAsset == null && row.ExpectedMd5 != null;
        if (!IsStorageTargetName(name)
            || row.LocalOriginal is { } local && !PathsEqual(local.Name, actualName)
            || row.VerificationReceipt is { } receipt && !PathsEqual(receipt.Stamp?.OriginalPath ?? string.Empty, path)
            || RegularProfileFile.TryGetIdentity(path) is not { } identity
            || publishedAsset == null && row.ExpectedSize is long size && identity.Size != size) return null;
        string directory = Path.GetDirectoryName(path)!;
        if (!OperatingSystem.IsWindows() && ProfileDirectoryIdentity.TryCapture(directory)?.Key.Device != unchecked((ulong)identity.Device))
            return null; // A file can itself be a mountpoint on Unix.

        string? recordedSha = row.LegacyTarget?.Sha256 ?? row.LocalOriginal?.Sha256;
        if (publishedAsset == null && row.ExpectedSha256 == null && row.ExpectedSha1 == null && row.ExpectedMd5 == null && recordedSha == null)
        {
            if (!(manifest ?? new LegacyTargetManifest()).TryGetChecksum(row, token, out recordedSha)) return null;
            if (recordedSha == null && (row.ExpectedSize == null || Directory.EnumerateFiles(directory, stem + ".*" + extension)
                .Any(other => ConflictDigest(Path.GetFileName(other), stem + ".", extension, matchJournalName: true) != null))) return null;
        }
        using var parent = ProfileDirectoryIdentity.OpenDirectory(directory);
        using FileStream file = RegularProfileFile.OpenReadRelative(parent, actualName, allowRecall: false);
        if (RegularProfileFile.TryGetIdentity(file) != identity)
        {
            changedDuringRead = true;
            return null;
        }
        AdditionalDigests extra = checkMd5 ? AdditionalDigests.Md5 : AdditionalDigests.None;
        if (row.ExpectedSha1 != null) extra |= AdditionalDigests.Sha1;
        ObserveFileHash(path, extra);
        FileDigest digest = HashFile(file, token, null, extra, identity.Size, releaseCache: true);
        bool unchanged = RegularProfileFile.TryGetIdentity(file) == identity && RegularProfileFile.TryGetIdentity(path) == identity;
        changedDuringRead = !unchanged || digest.Length != identity.Size;
        if (digest.Length != identity.Size
            || recordedSha != null && !string.Equals(recordedSha, digest.Sha256, StringComparison.OrdinalIgnoreCase)
            || checkMd5 && !SameBase64Digest(row.ExpectedMd5!, Convert.ToBase64String(digest.Md5))
            || row.ExpectedSha1 != null && !SameBase64Digest(row.ExpectedSha1, Convert.ToBase64String(digest.Sha1))
            || row.ExpectedSha256 != null && !string.Equals(row.ExpectedSha256, digest.Sha256, StringComparison.OrdinalIgnoreCase)
            || publishedAsset != null && !string.Equals(publishedAsset, GetAssetId(name, new MediaManifestEntry
                { MediaIdentifier = row.MediaIdentifier, Variant = row.Variant, FileName = actualName, Sha256 = digest.Sha256 }),
                StringComparison.OrdinalIgnoreCase))
        {
            if (unchanged && digest.Length == identity.Size) mismatch = identity;
            return null;
        }
        return unchanged ? (identity, digest.Sha256) : null;
    }
}
