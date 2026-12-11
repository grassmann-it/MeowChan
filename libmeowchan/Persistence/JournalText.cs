namespace MeowChan.Persistence;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using MeowChan.Storage;

/// <summary>
/// Shares the text that journal media rows repeat. Every row of a thread names the same watch URL, variant, target
/// volume, profile and directory identity and thread identity, and one row names its original path and its asset hash
/// two to three times. Each parse created all of them again as separate strings, and the work cache keeps every row
/// of every thread for the lifetime of the process. Only value-equal instances are exchanged: a row stays equal to
/// its unshared form and serializes to the same payload.
/// </summary>
internal static class JournalText
{
    /// <summary>
    /// Distinct low-cardinality texts kept for sharing (watch URLs, volumes, identities). A journal with more distinct
    /// values keeps working: further values are simply not shared, so the pool cannot grow without bound.
    /// </summary>
    internal const int PoolLimit = 16_384;

    private static readonly ConcurrentDictionary<string, string> Texts = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<ResourceId, ResourceId> Resources = new();
    private static int _texts, _resources;

    internal static string Pool(string value)
    {
        if (Texts.TryGetValue(value, out string? shared)) return shared;
        if (Volatile.Read(ref _texts) >= PoolLimit) return value;
        if (Texts.TryAdd(value, value))
        {
            Interlocked.Increment(ref _texts);
            return value;
        }
        return Texts.TryGetValue(value, out shared) ? shared : value;
    }

    internal static ResourceId Pool(ResourceId value)
    {
        if (Resources.TryGetValue(value, out ResourceId? shared)) return shared;
        if (Volatile.Read(ref _resources) >= PoolLimit) return value;
        if (Resources.TryAdd(value, value))
        {
            Interlocked.Increment(ref _resources);
            return value;
        }
        return Resources.TryGetValue(value, out shared) ? shared : value;
    }

    /// <summary>The same row with its repeated text shared; the given instance when nothing can be shared.</summary>
    internal static MediaWork Share(MediaWork media, string? checkedOwnerUrl = null)
    {
        // The checked owner string also shares across a batch when the process pool is full.
        string url = Pool(checkedOwnerUrl ?? media.ResourceUrl);
        string variant = media.Variant == "original" ? "original" : Pool(media.Variant);
        string? volume = media.TargetVolume == null ? null : Pool(media.TargetVolume);
        string? expectedSha256 = Same(media.ExpectedSha256, media.CommittedAssetId) ? media.CommittedAssetId : media.ExpectedSha256;
        VerifiedMediaReceipt? verification = Share(media.VerificationReceipt, media);
        LocalOriginalReceipt? local = Share(media.LocalOriginal, media);
        IReadOnlyList<AttachmentRevisionReference> references = media.AttachmentReferences is MediaAttachmentReferences set
            ? set.WithSharedResources(Pool) : media.AttachmentReferences;
        if (ReferenceEquals(url, media.ResourceUrl) && ReferenceEquals(variant, media.Variant)
            && ReferenceEquals(volume, media.TargetVolume) && ReferenceEquals(expectedSha256, media.ExpectedSha256)
            && ReferenceEquals(verification, media.VerificationReceipt) && ReferenceEquals(local, media.LocalOriginal)
            && ReferenceEquals(references, media.AttachmentReferences)) return media;
        return media with
        {
            ResourceUrl = url, Variant = variant, TargetVolume = volume, ExpectedSha256 = expectedSha256,
            VerificationReceipt = verification, LocalOriginal = local, AttachmentReferences = references
        };
    }

    private static bool Same(string? first, string? second) =>
        first != null && second != null && string.Equals(first, second, StringComparison.Ordinal);

    private static VerifiedMediaReceipt? Share(VerifiedMediaReceipt? receipt, MediaWork media)
    {
        if (receipt?.Stamp is not { } stamp) return receipt;
        string path = Same(stamp.OriginalPath, media.DestinationPath) ? media.DestinationPath : stamp.OriginalPath;
        string? asset = Same(stamp.AssetId, media.CommittedAssetId) ? media.CommittedAssetId : stamp.AssetId;
        string volume = receipt.Volume == null ? receipt.Volume! : Pool(receipt.Volume);
        if (!ReferenceEquals(path, stamp.OriginalPath) || !ReferenceEquals(asset, stamp.AssetId))
            stamp = stamp with { OriginalPath = path, AssetId = asset };
        return ReferenceEquals(stamp, receipt.Stamp) && ReferenceEquals(volume, receipt.Volume)
            ? receipt : receipt with { Stamp = stamp, Volume = volume };
    }

    private static LocalOriginalReceipt? Share(LocalOriginalReceipt? receipt, MediaWork media)
    {
        if (receipt == null) return null;
        string sha256 = Same(receipt.Sha256, media.CommittedAssetId) ? media.CommittedAssetId! : receipt.Sha256;
        string profile = receipt.ProfileIdentity == null ? receipt.ProfileIdentity! : Pool(receipt.ProfileIdentity);
        string directory = receipt.DirectoryIdentity == null ? receipt.DirectoryIdentity! : Pool(receipt.DirectoryIdentity);
        return ReferenceEquals(sha256, receipt.Sha256) && ReferenceEquals(profile, receipt.ProfileIdentity)
            && ReferenceEquals(directory, receipt.DirectoryIdentity)
            ? receipt : receipt with { Sha256 = sha256, ProfileIdentity = profile, DirectoryIdentity = directory };
    }
}
