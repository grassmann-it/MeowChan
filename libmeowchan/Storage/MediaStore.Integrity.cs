using System.Collections.Generic;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    private static void ValidateUniqueJson(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate manifest property or binding key.");
                ValidateUniqueJson(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in value.EnumerateArray()) ValidateUniqueJson(item);
    }

    private async Task<(MediaCommitResult? Result, bool Ambiguous)> TryRestoreStrictAsync(MediaManifest manifest,
        DownloadItem item, string destination, string directory, byte[]? expectedMd5, CancellationToken token,
        VerifiedManifestStamp? manifestStamp)
    {
        manifest.AssetsByRequestedName ??= manifest.Assets.Values.ToLookup(asset => asset.RequestedFileName, StringComparer.Ordinal);
        MediaManifestEntry[] candidates = manifest.AssetsByRequestedName[Path.GetFileName(item.DestinationPath)]
            .Select(asset => asset.Entry).Where(entry => EntryMatchesItem(entry, item) && MatchesLegacyExpectations(item,
                entry.Length, entry.Sha256, entry.Md5, entry.Sha1, entry.SourceUrl)).ToArray();
        // History can retain an earlier path that was subsequently damaged and repaired elsewhere.
        // Count actual verified copies, not stale manifest claims; never select latest/current.
        bool conflictingClaims = HasConflictingFileClaims(
            candidates.Select(entry => (entry.FileName, entry.Length, entry.Sha256, entry.Md5)),
            caseInsensitiveFileNames: OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());
        MediaCommitResult? result = null;
        int verified = 0;
        foreach (MediaManifestEntry entry in candidates)
        {
            if (!TryGetEntryPath(directory, entry.FileName, out string? path)) continue;
            LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, path!);
            FileDigest? digest = await VerifyManifestFileAsync(item, destination, path!, entry, expectedMd5, token,
                captureIdentity: item.WorkResourceUrl != null).ConfigureAwait(false);
            if (digest == null) continue;
            verified++;
            MediaCommitResult verifiedResult = ToResult(item, path!, digest, true);
            result = verifiedResult with
            { Verification = VerifiedOriginalStamp.Create(path!, digest.ReceiptIdentity, manifestStamp, verifiedResult.AssetId!) };
        }
        if (conflictingClaims || verified > 1) return (null, true);
        return (result, false);
    }

    internal static bool HasConflictingFileClaims(IEnumerable<(string FileName, long Length, string Sha256, string? Md5)> claims,
        bool caseInsensitiveFileNames) =>
        claims.GroupBy(claim => claim.FileName,
                caseInsensitiveFileNames ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Any(group => group.Select(claim => (claim.Length, Sha: claim.Sha256.ToLowerInvariant(), claim.Md5))
                .Distinct().Skip(1).Any());

    internal static bool MatchesLegacyRestore(DownloadItem item, MediaAssetReference asset) =>
        asset.MediaIdentifier == item.MediaIdentifier && asset.Variant == item.Variant
        && MatchesLegacyExpectations(item, asset.Length, asset.Sha256, asset.Md5, asset.Sha1, asset.SourceUrl);

    private static bool MatchesLegacyExpectations(DownloadItem item, long length, string sha256, string? md5, string? sha1, string url)
    {
        bool expected = item.ExpectedSize != null || item.ExpectedMd5 != null || item.ExpectedSha256 != null || item.ExpectedSha1 != null;
        return (item.ExpectedSize == null || item.ExpectedSize == length)
            && (item.ExpectedSha256 == null || string.Equals(item.ExpectedSha256, sha256, StringComparison.OrdinalIgnoreCase))
            && (item.ExpectedMd5 == null || string.IsNullOrEmpty(md5) || SameBase64Digest(item.ExpectedMd5, md5))
            && (item.ExpectedSha1 == null || sha1 == null || SameBase64Digest(item.ExpectedSha1, sha1))
            && (expected || url == item.DownloadUri.AbsoluteUri);
    }

    private static bool SameBase64Digest(string first, string second)
    {
        try { return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(first), Convert.FromBase64String(second)); }
        catch (FormatException) { return false; }
    }

    // Makaba moves the same board-relative original from 2ch.hk to 2ch.su and may insert /arch/{date}.
    // Require one matching asset in this directory and prove its bytes before binding the new revision.
    private async Task<(string Path, FileDigest Digest)?> FindDvachArchiveOriginalAsync(MediaManifest manifest,
        DownloadItem item, string directory, byte[]? expectedMd5, CancellationToken token)
    {
        Uri archive = item.DownloadUri;
        if (item.ImageBoard.Name != "2ch" || item.Variant != "original" || archive.Scheme != Uri.UriSchemeHttps
            || archive.Host != "2ch.su" || !archive.IsDefaultPort) return null;

        string livePath = archive.AbsolutePath;
        string boardPath = "/" + Uri.EscapeDataString(item.Thread.Board.BoardCode);
        string archivePrefix = boardPath + "/arch/";
        if (livePath.StartsWith(archivePrefix, StringComparison.Ordinal))
        {
            const string dateFormat = "yyyy-MM-dd";
            ReadOnlySpan<char> tail = livePath.AsSpan(archivePrefix.Length);
            if (tail.Length <= dateFormat.Length || !tail[dateFormat.Length..].StartsWith("/src/", StringComparison.Ordinal)
                || !DateOnly.TryParseExact(tail[..dateFormat.Length], dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return null;
            livePath = boardPath + tail[dateFormat.Length..].ToString();
        }

        manifest.AssetsByRequestedName ??= manifest.Assets.Values.ToLookup(asset => asset.RequestedFileName, StringComparer.Ordinal);
        var candidates = manifest.AssetsByRequestedName[Path.GetFileName(item.DestinationPath)]
            .Select(asset => asset.Entry).Where(entry => EntryMatchesItem(entry, item)
                && Uri.TryCreate(entry.SourceUrl, UriKind.Absolute, out var saved) && saved.Scheme == Uri.UriSchemeHttps
                && saved.IsDefaultPort && saved.Host == "2ch.hk" && saved.AbsolutePath == livePath).Take(2).ToArray();
        if (candidates.Length != 1 || !TryGetEntryPath(directory, candidates[0].FileName, out string? path)
            || ProfileSnapshot.FindLinkedEntry(path!) != null) return null;
        LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, path!);
        var entry = candidates[0];
        FileDigest? digest = await TryHashFileAsync(path!, token, entry.Length, CountersFor(item),
            captureIdentity: true, releaseCache: true).ConfigureAwait(false);
        return digest?.Identity != null && string.Equals(digest.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
            && MatchesExpected(item, expectedMd5, digest) ? (path!, digest) : null;
    }

    private static MediaActualIntegrity Actual(FileDigest digest) => new(digest.Length, Convert.ToBase64String(digest.Md5), digest.Sha256) { Sha1 = Convert.ToBase64String(digest.Sha1) };

    private static void ValidateManifestBindings(MediaManifest manifest)
    {
        if (manifest.AttachmentBindings == null) throw new InvalidDataException("Missing attachment binding inventory.");
        HashSet<string> checkedAssets = new(StringComparer.Ordinal);
        foreach (var pair in manifest.AttachmentBindings)
        {
            MediaIntegrityValidation.ValidateBinding(pair.Key, pair.Value);
            MediaAttachmentBinding binding = pair.Value;
            if (!manifest.Assets.TryGetValue(binding.AssetId, out MediaManifestAsset? asset) || asset?.Entry == null
                || checkedAssets.Add(binding.AssetId) && binding.AssetId != GetAssetId(asset.RequestedFileName, asset.Entry)
                || asset.Entry.MediaIdentifier != binding.Provider.MediaId || asset.Entry.Variant != binding.Provider.Variant
                || asset.Entry.Length != binding.Actual.Length || asset.Entry.Md5 != binding.Actual.Md5
                || binding.Actual.Sha1 != null && (asset.Entry.Sha1 == null || !SameBase64Digest(binding.Actual.Sha1, asset.Entry.Sha1))
                || !string.Equals(asset.Entry.Sha256, binding.Actual.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An attachment binding disagrees with its immutable asset.");
        }
    }

    // A supersession must name a key this very manifest binds, to bytes different from the replaced ones.
    private static void ValidateManifestSupersession(MediaManifest manifest)
    {
        if (manifest.Supersedes == null) return;
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (MediaSupersession item in manifest.Supersedes)
        {
            if (item == null || string.IsNullOrEmpty(item.RevisionKey) || !seen.Add(item.RevisionKey)
                || !MediaIntegrityValidation.IsSha256(item.SupersededSha256)
                || !manifest.AttachmentBindings.TryGetValue(item.RevisionKey, out MediaAttachmentBinding? own)
                || string.Equals(own.Actual.Sha256, item.SupersededSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A supersession does not match this manifest's own binding.");
        }
    }

    private static void ValidateBindingCollisions(MediaManifest manifest, DownloadItem item, string assetId, MediaActualIntegrity actual)
    {
        if (item.AttachmentReferences.Count == 0) return;
        MediaProviderMetadata provider = MediaIntegrityValidation.Provider(item);
        manifest.EvidenceByRevisionKey ??= manifest.OriginalEvidence?
            .Where(value => value.Occurrence.OriginalRevisionKey != null)
            .ToDictionary(value => value.Occurrence.OriginalRevisionKey!, StringComparer.Ordinal);
        foreach (AttachmentRevisionReference reference in item.AttachmentReferences)
        {
            if (manifest.AttachmentBindings.TryGetValue(reference.RevisionKey, out MediaAttachmentBinding? previous)
                && (previous.Reference != reference || previous.Provider != provider || !MediaIntegrityValidation.MatchesMeasured(previous.Actual, actual) || previous.AssetId != assetId))
                throw new InvalidDataException("An immutable attachment revision is already bound to different bytes or another asset.");
            if (manifest.EvidenceByRevisionKey?.TryGetValue(reference.RevisionKey, out MediaOriginalEvidence? recorded) == true)
                ValidateEvidenceBinding(recorded, reference, provider, actual, measured: true);
        }
    }

    private static bool AddBindings(MediaManifest manifest, DownloadItem item, string assetId, FileDigest digest,
        SourceMediaIntegrityPolicySnapshot? policy, string? publishedFileName = null)
    {
        MediaActualIntegrity actual = Actual(digest);
        ValidateBindingCollisions(manifest, item, assetId, actual);
        MediaProviderMetadata provider = MediaIntegrityValidation.Provider(item);
        ProviderIntegrityAssessment assessment = ProviderIntegrityAssessment.Assess(provider, actual);
        if (assessment.Sha1Mismatch || assessment.Sha256Mismatch || !assessment.IsStrictMatch && policy == null)
            throw new InvalidDataException("A new binding needs current authorization for a provider discrepancy.");
        // New references may reuse a v3 asset. Enrich only missing evidence after
        // checking its immutable bytes; otherwise the new binding would name SHA-1
        // that the old asset inventory cannot corroborate on the next read.
        bool changed = false;
        if (manifest.Assets.TryGetValue(assetId, out MediaManifestAsset? existing))
        {
            MediaManifestEntry entry = existing.Entry;
            if (!MediaIntegrityValidation.MatchesMeasured(new(entry.Length, entry.Md5, entry.Sha256) { Sha1 = entry.Sha1 }, actual))
                throw new InvalidDataException("Measured bytes disagree with the immutable asset evidence.");
            if (entry.Sha1 == null)
            {
                entry.Sha1 = actual.Sha1;
                changed = true;
            }
        }
        MediaAcceptanceRecord acceptance = new(assessment.IsStrictMatch ? MediaAcceptanceKind.Strict : MediaAcceptanceKind.ExplicitProviderMismatch,
            assessment.SizeMismatch, assessment.Md5Mismatch, DateTimeOffset.UtcNow, policy?.ProfileId, policy?.PluginOwnerId, policy?.SourceId, policy?.Revision);
        foreach (AttachmentRevisionReference reference in item.AttachmentReferences)
        {
            if (manifest.AttachmentBindings.ContainsKey(reference.RevisionKey)) continue;
            MediaAttachmentBinding binding = new(reference, MediaIntegrityValidation.Acquisition(item), assetId, provider, actual, acceptance);
            MediaIntegrityValidation.ValidateBinding(reference.RevisionKey, binding);
            manifest.AttachmentBindings.Add(reference.RevisionKey, binding);
            if (manifest.BoundOriginalsByFileNameCache is { } boundByFileName)
            {
                string? fileName = publishedFileName
                    ?? (manifest.Assets.TryGetValue(assetId, out MediaManifestAsset? boundAsset) ? boundAsset.Entry.FileName : null);
                if (fileName == null) manifest.BoundOriginalsByFileNameCache = null;
                else
                {
                    if (!boundByFileName.TryGetValue(fileName, out List<MediaAttachmentBinding>? list))
                        boundByFileName[fileName] = list = new List<MediaAttachmentBinding>(1);
                    list.Add(binding);
                }
            }
            changed = true;
        }
        return changed;
    }

    private static string? FindBoundAssetId(MediaManifest manifest, DownloadItem item) => item.AttachmentReferences
        .Select(reference => manifest.AttachmentBindings.GetValueOrDefault(reference.RevisionKey)?.AssetId).FirstOrDefault(id => id != null);

    private static Dictionary<string, List<MediaAttachmentBinding>> BoundOriginalsByFileName(MediaManifest manifest)
    {
        if (manifest.BoundOriginalsByFileNameCache is { } cached) return cached;
        Dictionary<string, List<MediaAttachmentBinding>> index = new(
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (MediaAttachmentBinding binding in manifest.AttachmentBindings.Values)
        {
            string fileName = manifest.Assets[binding.AssetId].Entry.FileName;
            if (!index.TryGetValue(fileName, out List<MediaAttachmentBinding>? list))
                index[fileName] = list = new List<MediaAttachmentBinding>(1);
            list.Add(binding);
        }
        manifest.BoundOriginalsByFileNameCache = index;
        return index;
    }

    private static string? BoundPathForCommit(MediaManifest manifest, DownloadItem item, FileDigest digest, string directory)
    {
        string? assetId = null;
        foreach (AttachmentRevisionReference reference in item.AttachmentReferences)
        {
            if (!manifest.AttachmentBindings.TryGetValue(reference.RevisionKey, out MediaAttachmentBinding? binding)) continue;
            if (binding.Provider != MediaIntegrityValidation.Provider(item) || !MediaIntegrityValidation.MatchesMeasured(binding.Actual, Actual(digest))
                || assetId != null && assetId != binding.AssetId)
                throw new InvalidDataException("An immutable attachment revision cannot be rebound.");
            assetId = binding.AssetId;
        }
        if (assetId == null) return null;
        MediaManifestAsset asset = manifest.Assets[assetId];
        if (!TryGetEntryPath(directory, asset.Entry.FileName, out string? path))
            throw new InvalidDataException("The bound asset cannot be safely restored at this target.");
        return path;
    }

    private async Task<MediaCommitResult?> TryRestoreBoundAsync(MediaManifest manifest, DownloadItem item, string directory, CancellationToken token,
        Action<string>? observeBoundDigest, VerifiedManifestStamp? manifestStamp)
    {
        if (item.AttachmentReferences.Count == 0) return null;
        MediaAttachmentBinding? first = null;
        MediaProviderMetadata provider = MediaIntegrityValidation.Provider(item);
        bool hasHistoricalReference = false;
        foreach (AttachmentRevisionReference reference in item.AttachmentReferences)
        {
            if (!manifest.AttachmentBindings.TryGetValue(reference.RevisionKey, out MediaAttachmentBinding? binding)) return null;
            if (binding.Reference != reference || binding.Provider != provider
                || first != null && (first.AssetId != binding.AssetId || !MediaIntegrityValidation.CompatibleEvidence(first.Actual, binding.Actual)))
                throw new InvalidDataException("The saved attachment bindings disagree.");
            if (binding.Acceptance.Kind != MediaAcceptanceKind.Strict) observeBoundDigest = null;
            hasHistoricalReference |= binding.Actual.Sha1 == null;
            // Retain the strongest available evidence across mixed v3/v4 references.
            // A later legacy binding without SHA-1 must not downgrade a known digest.
            if (first == null || first.Actual.Sha1 == null && binding.Actual.Sha1 != null) first = binding;
        }
        if (first == null) return null;
        MediaManifestAsset asset = manifest.Assets[first.AssetId];
        if (!TryGetEntryPath(directory, asset.Entry.FileName, out string? path)) throw new InvalidDataException("Invalid bound asset path.");
        LegacyTrashMediaAccess.RequireAvailable(item.ContentProfileLease?.ProfileDirectory, path!);
        // Restore modern bindings by their byte identity. Historical references can
        // still need a measurement to corroborate SHA-1 in other binding evidence.
        FileDigest? digest = await TryHashFileAsync(path!, token, first.Actual.Length, CountersFor(item),
            captureIdentity: item.WorkResourceUrl != null,
            additional: hasHistoricalReference ? AdditionalDigests.Sha1 : AdditionalDigests.None, releaseCache: true).ConfigureAwait(false);
        if (digest == null || digest.Length != first.Actual.Length
            || !string.Equals(digest.Sha256, first.Actual.Sha256, StringComparison.OrdinalIgnoreCase)
            || hasHistoricalReference && first.Actual.Sha1 is { } sha1 && !SameBase64Digest(sha1, Convert.ToBase64String(digest.Sha1)))
        {
            observeBoundDigest?.Invoke(first.Actual.Sha256);
            return null;
        }
        // A historic binding may omit SHA-1, while passive evidence knows it. Once
        // bytes are measured here, do not return success against contrary evidence.
        MediaActualIntegrity actual = hasHistoricalReference ? first.Actual with { Sha1 = Convert.ToBase64String(digest.Sha1) } : first.Actual;
        ValidateBindingCollisions(manifest, item, first.AssetId, actual);
        return new MediaCommitResult(path!, digest.Length, digest.Sha256, true) {
            AssetId = first.AssetId, MeasuredFile = digest.Identity, AcquisitionRevisionKey = item.AcquisitionRevisionKey,
            Verification = VerifiedOriginalStamp.Create(path!, digest.ReceiptIdentity, manifestStamp, first.AssetId),
            AttachmentRevisionKeys = Array.AsReadOnly(item.AttachmentReferences.Select(reference => reference.RevisionKey).ToArray()) };
    }
}
