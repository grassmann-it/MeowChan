using System;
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
        private string? _path;
        private ManifestRead? _read;

        internal bool TryGetChecksum(MediaWork row, CancellationToken token, out string? sha256)
        {
            sha256 = null;
            string directory = Path.GetDirectoryName(row.DestinationPath)!;
            foreach (string manifestName in new[] { ManifestFileName, ClaimedManifest, LegacyManifestFileName })
            {
                string path = Path.Combine(directory, manifestName);
                if (!RegularProfileFile.TryGetEntryAttributes(path, out _)) continue;
                if (RegularProfileFile.TryGetIdentity(path) is not { } identity) return false;
                if (_path != path || _read?.Identity != identity)
                {
                    using var handle = ProfileDirectoryIdentity.OpenDirectory(directory);
                    _read = ReadManifestAsync(directory, manifestName, token, handle, allowRecall: false).GetAwaiter().GetResult();
                    _path = path;
                    if (_read.Manifest.Assets.Values.Any(asset => asset?.Entry == null))
                        _read = _read with { Corrupt = true };
                }
                if (_read == null || _read.Corrupt || _read.Identity != identity) return false;
                var manifest = _read.Manifest;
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
                break;
            }
            return true;
        }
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

    private readonly Downloader.BandwidthLimiter _storageCheckReadLimit = new(64L * 1024 * 1024);

    internal static bool IsStorageTargetName(string name) => IsSafeFileName(name) && !IsMetadataName(name)
        && !IsLegacyConflictName(name, Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));

    // Asset IDs bind the requested and actual names as well as the bytes. A same-size
    // occupant at the nominal path cannot stand in for a known conflict publication.
    internal (RegularProfileFileIdentity File, string Sha256)? IdentifyLegacyOriginal(MediaWork row,
        LegacyTargetManifest? manifest, CancellationToken token) => IdentifyLegacyOriginal(row, manifest, token, out _);

    /// <summary>
    /// As above; <paramref name="mismatch"/> is the identity of the file when its bytes were measured, stayed unchanged
    /// during the read and did not match the row. Every other refusal (no file, an unsafe name, a change during the
    /// read) leaves it null, so only a measured mismatch is remembered.
    /// </summary>
    internal (RegularProfileFileIdentity File, string Sha256)? IdentifyLegacyOriginal(MediaWork row,
        LegacyTargetManifest? manifest, CancellationToken token, out RegularProfileFileIdentity? mismatch)
    {
        mismatch = null;
        string path = row.DestinationPath;
        string name = Path.GetFileName(path);
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        string? publishedAsset = row.CommittedAssetId ?? row.VerificationReceipt?.Stamp?.AssetId;
        // A committed asset identifies the actual bytes, including an explicitly accepted
        // provider size/MD5 mismatch. Provider-only rows have no such independent evidence.
        bool checkMd5 = publishedAsset == null && row.ExpectedMd5 != null;
        if (!IsStorageTargetName(name)
            || row.LocalOriginal is { } local && !PathsEqual(local.Name, name)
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
        using FileStream file = RegularProfileFile.OpenReadRelative(parent, name, allowRecall: false);
        if (RegularProfileFile.TryGetIdentity(file) != identity) return null;
        AdditionalDigests extra = checkMd5 ? AdditionalDigests.Md5 : AdditionalDigests.None;
        if (row.ExpectedSha1 != null) extra |= AdditionalDigests.Sha1;
        ObserveFileHash(path, extra);
        FileDigest digest = HashFile(file, token, null, extra, identity.Size, releaseCache: true, readLimit: _storageCheckReadLimit);
        bool unchanged = RegularProfileFile.TryGetIdentity(file) == identity && RegularProfileFile.TryGetIdentity(path) == identity;
        if (digest.Length != identity.Size
            || recordedSha != null && !string.Equals(recordedSha, digest.Sha256, StringComparison.OrdinalIgnoreCase)
            || checkMd5 && !SameBase64Digest(row.ExpectedMd5!, Convert.ToBase64String(digest.Md5))
            || row.ExpectedSha1 != null && !SameBase64Digest(row.ExpectedSha1, Convert.ToBase64String(digest.Sha1))
            || row.ExpectedSha256 != null && !string.Equals(row.ExpectedSha256, digest.Sha256, StringComparison.OrdinalIgnoreCase)
            || publishedAsset != null && !string.Equals(publishedAsset, GetAssetId(name, new MediaManifestEntry
                { MediaIdentifier = row.MediaIdentifier, Variant = row.Variant, FileName = name, Sha256 = digest.Sha256 }),
                StringComparison.OrdinalIgnoreCase))
        {
            if (unchanged && digest.Length == identity.Size) mismatch = identity;
            return null;
        }
        return unchanged ? (identity, digest.Sha256) : null;
    }
}
