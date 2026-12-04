namespace MeowChan.Storage;

using System;
using System.Collections.Generic;
using System.IO;
using MeowChan.Persistence;

/// <summary>In-memory evidence for the exact original and manifest file verified by the media writer.</summary>
internal sealed record VerifiedOriginalStamp(string OriginalPath, RegularProfileFileIdentity File, VerifiedManifestStamp Manifest,
    string AssetId, object? AssetVersion)
{
    internal static VerifiedOriginalStamp? Create(string path, RegularProfileFileIdentity? file, VerifiedManifestStamp? manifest, string assetId)
    {
        if (file is not { } original || manifest == null) return null;
        VerifiedOriginalStamp verified = new(path, original, manifest, assetId, manifest.AssetVersion(assetId));
        return verified.Matches() ? verified : null;
    }

    internal bool Matches() => RegularProfileFile.TryGetIdentity(OriginalPath) == File
        && Manifest.Matches(RegularProfileFile.TryGetIdentity(Path.Combine(Path.GetDirectoryName(OriginalPath)!, MediaStore.ManifestFileName)),
            AssetId, AssetVersion);
}

/// <summary>Follows this writer's own publications while retaining the proof for unchanged assets and bindings.</summary>
internal sealed class VerifiedManifestStamp(RegularProfileFileIdentity identity)
{
    private readonly object _sync = new();
    private readonly Dictionary<string, object> _changedAssets = new(StringComparer.Ordinal);
    private RegularProfileFileIdentity _identity = identity;

    internal bool IsCurrent(RegularProfileFileIdentity identity)
    {
        lock (_sync) return _identity == identity;
    }

    internal object? AssetVersion(string assetId)
    {
        lock (_sync) return _changedAssets.GetValueOrDefault(assetId);
    }

    internal bool Matches(RegularProfileFileIdentity? identity, string assetId, object? assetVersion)
    {
        lock (_sync) return _identity == identity && _changedAssets.GetValueOrDefault(assetId) == assetVersion;
    }

    internal void Advance(RegularProfileFileIdentity identity, string? changedAssetId)
    {
        lock (_sync)
        {
            if (changedAssetId != null) _changedAssets[changedAssetId] = new object();
            _identity = identity;
        }
    }
}
