using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MeowChan.Archive;

namespace MeowChan.Storage;

/// <summary>A metadata association; callers still verify bytes with Snapshot.OpenVerifiedReadAsync.</summary>
public sealed record ResolvedMediaAttachment(MediaAssetSnapshot Snapshot, MediaAssetReference Asset,
    MediaAttachmentBinding? Binding, bool IsLegacy);

public static class MediaAttachmentResolver
{
    public static ResolvedMediaAttachment? Resolve(MediaAssetSnapshot snapshot, ResourceId resource,
        string postId, CapturedAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(attachment);
        if (snapshot.Status != MediaManifestStatus.Available || attachment.MediaId == null) return null;
        if (attachment.AttachmentRevisionKey != null)
        {
            MediaProviderMetadata provider = Provider(attachment);
            string key = MediaRevisionKeys.CreateAttachmentKey(resource, postId, attachment.Position, provider);
            if (key != attachment.AttachmentRevisionKey) return null;
            MediaAttachmentBinding? binding = snapshot.FindAttachmentBinding(key);
            if (binding == null) return null;
            try { MediaIntegrityValidation.ValidateBinding(key, binding); }
            catch (Exception error) when (EvidenceError(error)) { return null; }
            MediaAssetReference? asset = snapshot.FindById(binding.AssetId);
            if (binding.Reference.Resource != resource || binding.Reference.PostId != postId
                || binding.Reference.Position != attachment.Position || binding.Provider != provider
                || asset == null || !BindingMatchesAsset(binding, asset)) return null;
            return new(snapshot, asset, binding, false);
        }

        // Legacy data has no host revision. Check every available provider expectation
        // and require an unambiguous existing manifest identity; never adopt loose files.
        if (attachment.ExpectedSize == null && attachment.ExpectedMd5 == null && attachment.ExpectedSha256 == null && attachment.ExpectedSha1 == null
            && attachment.Url == null) return null;
        List<MediaAssetReference> matches = new();
        for (int offset = 0; offset < snapshot.Count; offset += 500)
            foreach (MediaAssetReference asset in snapshot.GetPage(offset, 500))
                if (LegacyMatches(attachment, asset)) matches.Add(asset);
        return matches.Count == 1 ? new(snapshot, matches[0], null, true) : null;
    }

    public static ResolvedMediaAttachment? Resolve(IEnumerable<MediaAssetSnapshot> snapshots, ResourceId resource,
        string postId, CapturedAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        MediaAssetSnapshot[] ordered = snapshots.OrderBy(value => value.Directory, StringComparer.Ordinal).ToArray();
        if (ordered.Any(snapshot => snapshot.Status == MediaManifestStatus.Corrupt)) return null;
        if (attachment.AttachmentRevisionKey == null)
        {
            if (attachment.ExpectedSize == null && attachment.ExpectedMd5 == null && attachment.ExpectedSha256 == null && attachment.ExpectedSha1 == null
                && attachment.Url == null) return null;
            ResolvedMediaAttachment? legacy = null;
            foreach (MediaAssetSnapshot snapshot in ordered)
                for (int offset = 0; offset < snapshot.Count; offset += 500)
                    foreach (MediaAssetReference asset in snapshot.GetPage(offset, 500))
                    {
                        if (!LegacyMatches(attachment, asset)) continue;
                        if (legacy != null && (legacy.Asset.AssetId != asset.AssetId
                            || legacy.Asset.Length != asset.Length || legacy.Asset.Sha256 != asset.Sha256)) return null;
                        legacy ??= new(snapshot, asset, null, true);
                    }
            return legacy;
        }
        List<ResolvedMediaAttachment> matches = new();
        foreach (MediaAssetSnapshot snapshot in ordered)
        {
            if (snapshot.Status == MediaManifestStatus.Corrupt) return null;
            ResolvedMediaAttachment? match = Resolve(snapshot, resource, postId, attachment);
            if (match == null)
            {
                if (attachment.AttachmentRevisionKey != null && snapshot.FindAttachmentBinding(attachment.AttachmentRevisionKey) != null)
                    return null;
                continue;
            }
            matches.Add(match);
        }
        if (matches.Count == 0) return null;
        // A promote root replaces exactly the older binding it names (key + replaced bytes); older roots
        // stay untouched. Without such an explicit declaration, differing bindings remain ambiguous.
        string key = attachment.AttachmentRevisionKey!;
        matches = matches.Where(candidate => !matches.Any(other => !ReferenceEquals(other, candidate)
            && other.Snapshot.Supersedes.Any(item => item.RevisionKey == key
                && string.Equals(item.SupersededSha256, candidate.Asset.Sha256, StringComparison.OrdinalIgnoreCase)))).ToList();
        ResolvedMediaAttachment selected = matches.Count > 0 ? matches[0] : null!;
        if (selected == null) return null;
        foreach (ResolvedMediaAttachment match in matches.Skip(1))
            if (selected.Asset.AssetId != match.Asset.AssetId
                || selected.Asset.Length != match.Asset.Length || selected.Asset.Sha256 != match.Asset.Sha256
                || selected.Binding != match.Binding) return null;
        return selected;
    }

    internal static bool BindingMatchesAsset(MediaAttachmentBinding binding, MediaAssetReference asset)
    {
        try
        {
            return binding.AssetId == asset.AssetId && binding.Provider.MediaId == asset.MediaIdentifier
                && binding.Provider.Variant == asset.Variant && binding.Actual.Length == asset.Length
                && string.Equals(binding.Actual.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase)
                && Md5Equals(binding.Actual.Md5, asset.Md5)
                && (binding.Actual.Sha1 == null || asset.Sha1 != null && Sha1Equals(binding.Actual.Sha1, asset.Sha1));
        }
        catch (Exception error) when (EvidenceError(error)) { return false; }
    }

    private static MediaProviderMetadata Provider(CapturedAttachment attachment) => new(attachment.MediaId!, attachment.Variant,
        attachment.Url!, attachment.OriginalFileName, attachment.ExpectedSize, attachment.ExpectedMd5, attachment.ExpectedSha256) { ExpectedSha1 = attachment.ExpectedSha1, ProviderSizeHint = attachment.ProviderSizeHint };

    internal static bool LegacyMatches(CapturedAttachment attachment, MediaAssetReference asset)
        => LegacyMatches(attachment, asset.MediaIdentifier, asset.Variant, asset.SourceUrl,
            asset.Length, asset.Md5, asset.Sha256, asset.Sha1);

    // Metadata-only prospective check. It shares the resolver's exact legacy predicate,
    // but grants no asset identity or byte/publication authority to the caller.
    internal static bool WouldMatchLegacy(CapturedAttachment attachment, MediaProviderMetadata provider,
        MediaActualIntegrity actual)
        => LegacyMatches(attachment, provider.MediaId, provider.Variant, provider.Url,
            actual.Length, actual.Md5, actual.Sha256, actual.Sha1);

    private static bool LegacyMatches(CapturedAttachment attachment, string mediaId, string variant,
        string sourceUrl, long length, string md5, string sha256, string? sha1)
    {
        try
        {
            return mediaId == attachment.MediaId && variant == attachment.Variant
                && (attachment.ExpectedSize != null || attachment.ExpectedMd5 != null || attachment.ExpectedSha256 != null || attachment.ExpectedSha1 != null
                    || attachment.Url != null && attachment.Url == sourceUrl)
                && (attachment.ExpectedSize == null || attachment.ExpectedSize == length)
                && (attachment.ExpectedMd5 == null || Md5Equals(attachment.ExpectedMd5, md5))
                && (attachment.ExpectedSha1 == null || sha1 != null && Sha1Equals(attachment.ExpectedSha1, sha1))
                && (attachment.ExpectedSha256 == null || MediaIntegrityValidation.IsSha256(attachment.ExpectedSha256)
                    && string.Equals(attachment.ExpectedSha256, sha256, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (EvidenceError(error)) { return false; }
    }

    private static bool Sha1Equals(string first, string second)
    {
        byte[] a = Convert.FromBase64String(first), b = Convert.FromBase64String(second);
        return a.Length == 20 && b.Length == 20 && CryptographicOperations.FixedTimeEquals(a, b);
    }
    private static bool Md5Equals(string first, string second)
    {
        byte[] a = Convert.FromBase64String(first), b = Convert.FromBase64String(second);
        return a.Length == 16 && b.Length == 16 && CryptographicOperations.FixedTimeEquals(a, b);
    }
    private static bool EvidenceError(Exception error) => error is ArgumentException or InvalidDataException or FormatException or NullReferenceException;

    /// <summary>
    /// True when every binding of <paramref name="asset"/> in <paramref name="owner"/> is replaced by another
    /// root's explicit supersession: those bytes are historical, no longer the slot's active original.
    /// </summary>
    internal static bool IsSuperseded(IReadOnlyCollection<MediaAssetSnapshot> roots, MediaAssetSnapshot owner, MediaAssetReference asset)
    {
        var bindings = owner.AttachmentBindings.Values.Where(b => b.AssetId == asset.AssetId).ToList();
        return bindings.Count > 0 && bindings.All(binding => roots.Any(other => !ReferenceEquals(other, owner)
            && other.Supersedes.Any(item => item.RevisionKey == binding.Reference.RevisionKey
                && string.Equals(item.SupersededSha256, asset.Sha256, StringComparison.OrdinalIgnoreCase))));
    }
}
