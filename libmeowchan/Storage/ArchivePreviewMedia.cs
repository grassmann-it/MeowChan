using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Storage;

/// <summary>
/// Shared identity and revision-key helpers for clearly marked preview-only fallback thumbnails
/// downloaded when an archived thread's original file returns HTTP 404.
/// </summary>
internal static class ArchivePreviewMedia
{
    /// <summary>Dedicated non-original variant so preview fallbacks are never treated or exported as originals.</summary>
    internal const string Variant = "archive-preview";

    /// <summary>Filename suffix between media ID and thumbnail extension so preview files are unmistakable on disk.</summary>
    internal const string FileNameSuffix = "~preview";

    internal static bool IsPreviewVariant(string? variant) =>
        string.Equals(variant, Variant, StringComparison.Ordinal);

    internal static bool IsPreviewAsset(MediaAssetReference asset) =>
        asset.PreviewOnly || IsPreviewVariant(asset.Variant);

    internal static string? JoinRevisionKeys(IEnumerable<string>? keys)
    {
        if (keys == null) return null;
        string[] normalized = keys
            .Where(static key => !string.IsNullOrWhiteSpace(key) && key.IndexOfAny(['\r', '\n']) < 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static key => key, StringComparer.Ordinal)
            .ToArray();
        return normalized.Length == 0 ? null : string.Join('\n', normalized);
    }

    internal static bool MatchesRevisionKey(string? storedKeys, string? revisionKey)
    {
        if (string.IsNullOrEmpty(storedKeys) || string.IsNullOrEmpty(revisionKey)) return false;
        ReadOnlySpan<char> remaining = storedKeys.AsSpan();
        while (remaining.Length > 0)
        {
            int separator = remaining.IndexOf('\n');
            ReadOnlySpan<char> part = separator < 0 ? remaining : remaining[..separator];
            if (part.Equals(revisionKey.AsSpan(), StringComparison.Ordinal)) return true;
            if (separator < 0) break;
            remaining = remaining[(separator + 1)..];
        }
        return false;
    }

    internal static bool OverlapsRevisionKeys(string? storedKeys, IEnumerable<string> revisionKeys)
    {
        if (string.IsNullOrEmpty(storedKeys)) return false;
        foreach (string key in revisionKeys)
            if (MatchesRevisionKey(storedKeys, key)) return true;
        return false;
    }
}
