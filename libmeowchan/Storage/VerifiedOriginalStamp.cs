namespace MeowChan.Storage;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using MeowChan.Persistence;

internal sealed record VerifiedMediaReceipt(VerifiedOriginalStamp Stamp, string Volume, DateTimeOffset VerifiedAt,
    DateTimeOffset? ProvisionalUntil = null)
{
    internal bool IsFresh(DateTimeOffset now, int hours) => now >= VerifiedAt
        && now - VerifiedAt < TimeSpan.FromHours(hours) && (ProvisionalUntil == null || now < ProvisionalUntil);
}

/// <summary>
/// Evidence for the exact original and manifest file verified by the media writer. The file versions come from
/// <see cref="MediaReceiptFile.Capture"/>: the USN on Windows, the statx identity with status-change time and metadata
/// digest on local Linux filesystems. Either is a strong change detector; bit rot without a metadata change is found
/// when the receipt expires and the file is hashed again. The persisted part names the
/// manifest revision that was current at verification. While the writing watch is live, its publication record
/// additionally vouches for later manifest revisions this writer published without changing the verified asset.
/// </summary>
internal sealed record VerifiedOriginalStamp(string OriginalPath, RegularProfileFileIdentity File, RegularProfileFileIdentity Manifest,
    string? AssetId = null,
    bool LegacyManifest = false)
{
    /// <summary>In-memory only; never serialized and not part of the stamp's value.</summary>
    [JsonIgnore]
    internal VerifiedManifestStamp? Publications { get; init; }

    internal static VerifiedOriginalStamp? Create(string path, RegularProfileFileIdentity? file, VerifiedManifestStamp? manifest, string? assetId)
    {
        if (file is not { } original || manifest == null || assetId == null) return null;
        VerifiedOriginalStamp verified = new(path, original, manifest.Identity, assetId) { Publications = manifest };
        return verified.Matches() ? verified : null;
    }

    internal bool Matches() => Matches(null, out _);

    internal bool Matches(VerifiedManifestStamp? publications, out bool originalMismatch)
    {
        originalMismatch = false;
        if (File.ChangeJournal == null || File.ChangeSequence == null
            || Manifest.ChangeJournal == null || Manifest.ChangeSequence == null
            || File.ChangeJournal != Manifest.ChangeJournal || File.Device != Manifest.Device) return false;
        // Keep both handles open until the decision. On Windows neither path can be written or replaced between the
        // original check and the manifest check; on Unix the status-change times in both versions reveal such a change.
        using FileStream? original = MediaReceiptFile.TryOpen(OriginalPath);
        originalMismatch = original == null || !MediaReceiptFile.StillNames(OriginalPath, original, File);
        if (originalMismatch) return false;
        string directory = Path.GetDirectoryName(OriginalPath)!;
        if (LegacyManifest && RegularProfileFile.TryGetEntryAttributes(Path.Combine(directory, MediaStore.ManifestFileName), out _))
            return false;
        string manifestPath = Path.Combine(directory, LegacyManifest ? MediaStore.LegacyManifestFileName : MediaStore.ManifestFileName);
        using FileStream? manifest = MediaReceiptFile.TryOpen(manifestPath);
        if (manifest == null) return false;
        RegularProfileFileIdentity? current = MediaReceiptFile.Capture(manifest);
        originalMismatch = !MediaReceiptFile.StillNames(OriginalPath, original!, File);
        return !originalMismatch && ManifestMatches(current, publications)
            && MediaReceiptFile.StillNames(manifestPath, manifest, current);
    }

    /// <summary>
    /// True when the manifest is still the verified revision, or when the live publication record (this stamp's own or
    /// the one supplied by the writer for a stamp read back from the journal) proves that only this writer's own
    /// publications followed and none of them changed the verified asset.
    /// </summary>
    private bool ManifestMatches(RegularProfileFileIdentity? current, VerifiedManifestStamp? publications)
    {
        if (current == null) return false;
        if (current == Manifest) return true;
        if (current.Value.ChangeJournal != Manifest.ChangeJournal || current.Value.Device != Manifest.Device) return false;
        publications ??= Publications;
        return publications != null && AssetId != null && publications.Vouches(Manifest, current, AssetId);
    }

    public bool Equals(VerifiedOriginalStamp? other) =>
        other is not null && string.Equals(OriginalPath, other.OriginalPath, StringComparison.Ordinal)
        && LegacyManifest == other.LegacyManifest && File == other.File && Manifest == other.Manifest && string.Equals(AssetId, other.AssetId, StringComparison.Ordinal);

    public override int GetHashCode() => HashCode.Combine(StringComparer.Ordinal.GetHashCode(OriginalPath), File, Manifest, LegacyManifest,
        AssetId is null ? 0 : StringComparer.Ordinal.GetHashCode(AssetId));
}

/// <summary>Follows this writer's own publications while retaining the proof for unchanged assets and bindings.</summary>
internal sealed class VerifiedManifestStamp(RegularProfileFileIdentity identity)
{
    private readonly object _sync = new();
    internal const int HistoryDefault = 4096, HistoryMinimum = 1, HistoryMaximum = 65_536;

    // Recent revisions of the unbroken chain of own publications, with their publication positions.
    private readonly Dictionary<RegularProfileFileIdentity, long> _revisions = new() { [identity] = 0 };
    // The position of the latest own publication that changed an asset's entry.
    private readonly Dictionary<string, long> _changedAssets = new(StringComparer.Ordinal);
    private RegularProfileFileIdentity _identity = identity;
    private long _position;
    private bool _historyExhausted;

    internal RegularProfileFileIdentity Identity
    {
        get { lock (_sync) return _identity; }
    }

    internal bool IsCurrent(RegularProfileFileIdentity identity)
    {
        lock (_sync) return _identity == identity;
    }

    /// <summary>
    /// The manifest is at this record's latest revision, the verified revision belongs to the same unbroken chain,
    /// and no publication after the verified revision changed the asset.
    /// </summary>
    internal bool Vouches(RegularProfileFileIdentity verified, RegularProfileFileIdentity? current, string assetId)
    {
        lock (_sync)
            return _identity == current && _revisions.TryGetValue(verified, out long at)
                && (!_changedAssets.TryGetValue(assetId, out long changed) || changed <= at);
    }

    internal void Advance(RegularProfileFileIdentity identity, string? changedAssetId, int historyLimit)
    {
        lock (_sync)
        {
            _identity = identity;
            if (_historyExhausted) return;
            if (++_position >= historyLimit)
            {
                // Fall back to exact-revision receipts for the rest of this chain. Starting a new history
                // here could treat a repeated identity as newer than an asset change we just forgot.
                _revisions.Clear();
                _revisions.TrimExcess();
                _changedAssets.Clear();
                _changedAssets.TrimExcess();
                _historyExhausted = true;
                return;
            }
            if (changedAssetId != null) _changedAssets[changedAssetId] = _position;
            _revisions.TryAdd(identity, _position); // a repeated identity keeps its earliest position in this chain
        }
    }
}
