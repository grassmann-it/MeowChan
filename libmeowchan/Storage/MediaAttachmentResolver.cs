using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Gallery;

namespace MeowChan.Storage;

/// <summary>A metadata association; callers still verify bytes with Snapshot.OpenVerifiedReadAsync.</summary>
public sealed record ResolvedMediaAttachment(MediaAssetSnapshot Snapshot, MediaAssetReference Asset,
    MediaAttachmentBinding? Binding, bool IsLegacy)
{
    internal bool IsDifferentSavedVersion { get; init; }
    internal IReadOnlyList<ResolvedMediaAttachment>? SavedVersions { get; init; }
}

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
        if (!HasLegacyEvidence(attachment)) return null;
        List<MediaAssetReference> matches = new();
        for (int offset = 0; offset < snapshot.Count; offset += 500)
            foreach (MediaAssetReference asset in snapshot.GetPage(offset, 500))
                if (LegacyMatches(attachment, asset)) matches.Add(asset);
        return matches.Count == 1 ? new(snapshot, matches[0], null, true) : null;
    }

    public static ResolvedMediaAttachment? Resolve(IEnumerable<MediaAssetSnapshot> snapshots, ResourceId resource,
        string postId, CapturedAttachment attachment)
        => new SnapshotSet(snapshots, CancellationToken.None).Resolve(resource, postId, attachment, indexLegacy: false);

    /// <summary>
    /// Resolves a clearly marked preview-only fallback thumbnail for display surfaces when the original is missing.
    /// Never returns an original binding; export/merge/integrity callers must continue using <see cref="Resolve(IEnumerable{MediaAssetSnapshot}, ResourceId, string, CapturedAttachment)"/>.
    /// </summary>
    internal static ResolvedMediaAttachment? ResolvePreviewFallback(IEnumerable<MediaAssetSnapshot> snapshots,
        ResourceId resource, string postId, CapturedAttachment attachment)
        => new SnapshotSet(snapshots, CancellationToken.None).ResolvePreviewFallback(resource, postId, attachment);

    /// <summary>Resolves the exact original first, falling back to a preview-only thumbnail only when no original exists.</summary>
    internal static ResolvedMediaAttachment? ResolveOrPreview(IEnumerable<MediaAssetSnapshot> snapshots,
        ResourceId resource, string postId, CapturedAttachment attachment)
    {
        SnapshotSet set = new(snapshots, CancellationToken.None);
        return set.Resolve(resource, postId, attachment, indexLegacy: false)
            ?? set.ResolvePreviewFallback(resource, postId, attachment);
    }

    internal sealed class SnapshotSet
    {
        private readonly MediaAssetSnapshot[] _ordered;
        private readonly bool _corrupt;
        private readonly CancellationToken _token;
        private ILookup<(string MediaId, string Variant), (MediaAssetSnapshot Snapshot, MediaAssetReference Asset)>? _legacy;
        private readonly ILookup<string, MediaAssetSnapshot>? _bindings;
        private readonly Dictionary<string, ResolvedMediaAttachment>? _previewsByRevision;
        private readonly Dictionary<string, ResolvedMediaAttachment>? _previewsByMedia;
        private readonly Dictionary<string, ResolvedMediaAttachment>? _unboundPreviewsByMedia;
        private int _legacyCandidatesExamined;

        private ILookup<(string MediaId, string Variant), (MediaAssetSnapshot Snapshot, MediaAssetReference Asset)> Versions =>
            _legacy ??= BuildVersionIndex();

        private ILookup<(string, string), (MediaAssetSnapshot, MediaAssetReference)> BuildVersionIndex(CancellationToken token = default)
        {
            LegacyIndexBuilds++;
            return EnumerateAssets(token).ToLookup(pair => (pair.Asset.MediaIdentifier, pair.Asset.Variant));
        }

        internal int LegacyIndexBuilds { get; private set; }
        internal int LegacyCandidatesExamined => Volatile.Read(ref _legacyCandidatesExamined);

        internal SnapshotSet(IEnumerable<MediaAssetSnapshot> snapshots, CancellationToken token, bool prepareIndex = false)
        {
            ArgumentNullException.ThrowIfNull(snapshots);
            _ordered = snapshots.OrderBy(value => value.Directory, StringComparer.Ordinal).ToArray();
            _corrupt = _ordered.Any(snapshot => snapshot.Status == MediaManifestStatus.Corrupt);
            _token = prepareIndex ? CancellationToken.None : token;
            if (!prepareIndex || _corrupt) return;

            // Publish all lookup tables together. Shared readers only read them and carry their own cancellation token.
            _legacy = BuildVersionIndex(token);
            _bindings = _ordered.SelectMany(snapshot => snapshot.AttachmentBindings.Keys.Select(key => (key, snapshot)))
                .ToLookup(pair => pair.key, pair => pair.snapshot, StringComparer.Ordinal);
            _previewsByRevision = new(StringComparer.Ordinal);
            _previewsByMedia = new(StringComparer.Ordinal);
            _unboundPreviewsByMedia = new(StringComparer.Ordinal);
            foreach (var (snapshot, asset) in EnumerateAssets(token))
            {
                if (!asset.IsCurrent || !asset.PreviewOnly || !ArchivePreviewMedia.IsPreviewVariant(asset.Variant)) continue;
                ResolvedMediaAttachment preview = new(snapshot, asset, null, false);
                _previewsByMedia.TryAdd(asset.MediaIdentifier, preview);
                if (string.IsNullOrEmpty(asset.PreviewForRevisionKeys))
                    _unboundPreviewsByMedia.TryAdd(asset.MediaIdentifier, preview);
                else
                    foreach (string key in asset.PreviewForRevisionKeys.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        _previewsByRevision.TryAdd(key, preview);
            }
        }

        internal ResolvedMediaAttachment? Resolve(ResourceId resource, string postId, CapturedAttachment attachment,
            bool indexLegacy = true)
        {
            if (_corrupt) return null;
            if (attachment.AttachmentRevisionKey is { } revision)
                return ResolveExact(_bindings != null && !string.IsNullOrWhiteSpace(revision) ? _bindings[revision] : _ordered,
                    resource, postId, attachment);
            if (!HasLegacyEvidence(attachment)) return null;

            var candidates = indexLegacy
                ? Versions[(attachment.MediaId!, attachment.Variant)]
                : EnumerateAssets();
            (MediaAssetSnapshot Snapshot, MediaAssetReference Asset)? first = null;
            bool ambiguous = false;
            foreach (var candidate in candidates)
            {
                if (_bindings == null) Interlocked.Increment(ref _legacyCandidatesExamined);
                if (!LegacyMatches(attachment, candidate.Asset)) continue;
                if (first is not { } selected)
                    first = candidate;
                else if (selected.Asset.AssetId != candidate.Asset.AssetId
                    || selected.Asset.Length != candidate.Asset.Length || selected.Asset.Sha256 != candidate.Asset.Sha256)
                    ambiguous = true;
            }
            return !ambiguous && first is { } match ? new(match.Snapshot, match.Asset, null, true) : null;
        }

        /// <summary>
        /// Display only. Keep an exact saved original first. Otherwise rank complete manifest files of the same
        /// media ID and variant by newest write time, then largest length, then directory and asset ID.
        /// Preview-only thumbnails come last. Opening any selected file still verifies its own manifest digest.
        /// </summary>
        internal ResolvedMediaAttachment? ResolveForDisplay(ResourceId resource, string postId,
            CapturedAttachment attachment, bool indexVersions = true, bool reportReadErrors = false,
            CancellationToken cancellationToken = default)
        {
            if (attachment.IsDeleted) return null;
            ResolvedMediaAttachment? exact = Resolve(resource, postId, attachment, indexVersions);
            if (_corrupt || attachment.MediaId == null || !HasLegacyEvidence(attachment)
                || BooruMediaIdentity.IsProviderNamespace(resource))
                return exact ?? ResolvePreviewFallback(resource, postId, attachment);

            var candidates = indexVersions ? Versions[(attachment.MediaId, attachment.Variant)]
                : EnumerateAssets(cancellationToken).Where(pair => pair.Asset.MediaIdentifier == attachment.MediaId && pair.Asset.Variant == attachment.Variant);
            var alternatives = candidates.Where(pair => !pair.Asset.PreviewOnly && pair.Asset.Length > 0
                && !(exact != null && ReferenceEquals(pair.Snapshot, exact.Snapshot) && pair.Asset == exact.Asset)).ToArray();
            if (alternatives.Length == 0) return exact ?? ResolvePreviewFallback(resource, postId, attachment);

            List<(ResolvedMediaAttachment Media, DateTime WriteTime)> complete = new();
            Exception? failure = null;
            foreach (var (snapshot, asset) in alternatives)
            {
                _token.ThrowIfCancellationRequested();
                cancellationToken.ThrowIfCancellationRequested();
                if (TryInspect(snapshot, asset, out DateTime writeTime))
                    complete.Add((new(snapshot, asset, null, false) { IsDifferentSavedVersion = true }, writeTime));
            }
            if (complete.Count == 0)
            {
                ResolvedMediaAttachment? preview = exact ?? ResolvePreviewFallback(resource, postId, attachment);
                if (preview == null && reportReadErrors && failure != null) throw failure;
                return preview;
            }

            List<ResolvedMediaAttachment> versions = complete.OrderByDescending(item => item.WriteTime)
                .ThenByDescending(item => item.Media.Asset.Length)
                .ThenBy(item => item.Media.Snapshot.Directory, StringComparer.Ordinal)
                .ThenBy(item => item.Media.Asset.AssetId, StringComparer.Ordinal)
                .Select(item => item.Media).ToList();
            if (exact != null && TryInspect(exact.Snapshot, exact.Asset, out _)) versions.Insert(0, exact);
            return versions[0] with { SavedVersions = versions.AsReadOnly() };

            bool TryInspect(MediaAssetSnapshot snapshot, MediaAssetReference asset, out DateTime writeTime)
            {
                writeTime = default;
                try
                {
                    snapshot.RequireReadableOriginal(asset.Path);
                    FileInfo info = new(asset.Path);
                    if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || info.Length != asset.Length)
                        throw new InvalidDataException("The saved file does not match its own manifest.");
                    writeTime = info.LastWriteTimeUtc;
                    return true;
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    failure ??= error;
                    return false;
                }
            }
        }

        internal ResolvedMediaAttachment? ResolvePreviewFallback(ResourceId resource, string postId, CapturedAttachment attachment)
        {
            if (_corrupt || attachment.IsDeleted || attachment.MediaId == null || attachment.Variant != "original") return null;
            if (_previewsByRevision != null)
            {
                if (attachment.AttachmentRevisionKey is not { } revision) return _previewsByMedia!.GetValueOrDefault(attachment.MediaId);
                return _previewsByRevision.GetValueOrDefault(revision) ?? _unboundPreviewsByMedia!.GetValueOrDefault(attachment.MediaId);
            }
            (MediaAssetSnapshot Snapshot, MediaAssetReference Asset)? mediaIdMatch = null;
            foreach ((MediaAssetSnapshot snapshot, MediaAssetReference asset) in EnumerateAssets())
            {
                if (!asset.IsCurrent || !asset.PreviewOnly || !ArchivePreviewMedia.IsPreviewVariant(asset.Variant)) continue;
                if (attachment.AttachmentRevisionKey != null
                    && ArchivePreviewMedia.MatchesRevisionKey(asset.PreviewForRevisionKeys, attachment.AttachmentRevisionKey))
                    return new(snapshot, asset, null, false);
                if (mediaIdMatch == null && string.Equals(asset.MediaIdentifier, attachment.MediaId, StringComparison.Ordinal)
                    && (attachment.AttachmentRevisionKey == null || string.IsNullOrEmpty(asset.PreviewForRevisionKeys)))
                    mediaIdMatch = (snapshot, asset);
            }
            return mediaIdMatch is { } fallback ? new(fallback.Snapshot, fallback.Asset, null, false) : null;
        }

        private IEnumerable<(MediaAssetSnapshot Snapshot, MediaAssetReference Asset)> EnumerateAssets(CancellationToken cancellationToken = default)
        {
            foreach (MediaAssetSnapshot snapshot in _ordered)
                for (int offset = 0; offset < snapshot.Count; offset += 500)
                {
                    _token.ThrowIfCancellationRequested();
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (MediaAssetReference asset in snapshot.GetPage(offset, 500))
                        yield return (snapshot, asset);
                }
        }
    }

    private static ResolvedMediaAttachment? ResolveExact(IEnumerable<MediaAssetSnapshot> ordered, ResourceId resource,
        string postId, CapturedAttachment attachment)
    {
        string key = attachment.AttachmentRevisionKey!;
        List<ResolvedMediaAttachment> matches = new();
        foreach (MediaAssetSnapshot snapshot in ordered)
        {
            ResolvedMediaAttachment? match = Resolve(snapshot, resource, postId, attachment);
            if (match == null)
            {
                if (snapshot.FindAttachmentBinding(key) != null) return null;
                continue;
            }
            matches.Add(match);
        }
        if (matches.Count == 0) return null;
        // A promote root replaces exactly the older binding it names (key + replaced bytes); older roots
        // stay untouched. Without such an explicit declaration, differing bindings remain ambiguous.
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

    private static bool HasLegacyEvidence(CapturedAttachment attachment)
        => attachment.ExpectedSize != null || attachment.ExpectedMd5 != null || attachment.ExpectedSha256 != null
            || attachment.ExpectedSha1 != null || attachment.Url != null;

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
