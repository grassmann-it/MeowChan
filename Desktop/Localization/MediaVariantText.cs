using System;

namespace MeowChan.Desktop.Localization;

/// <summary>
/// Maps stored media variant tokens (<c>original</c>, <c>preview</c>) to their localized display words
/// via <see cref="Texts"/>. Unknown tokens pass through unchanged; standalone resolvers without the
/// shared catalog keep the incoming token rather than surfacing a raw resource key.
/// </summary>
internal static class MediaVariantText
{
    internal const string OriginalKey = "booru.mediaRole.Original";
    internal const string PreviewKey = "booru.mediaRole.Preview";

    internal static string? KeyOf(string? variant) => variant?.Trim().ToLowerInvariant() switch
    {
        "original" => OriginalKey,
        "preview" => PreviewKey,
        _ => null
    };

    internal static string Label(string? variant) => Label(variant, static (key, args) => Texts.T(key, args));

    internal static string Label(string? variant, Func<string, object?[], string> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(variant)) return variant ?? string.Empty;
        string? key = KeyOf(variant);
        if (key == null) return variant;
        string resolved = text(key, Array.Empty<object?>());
        return string.IsNullOrWhiteSpace(resolved) || string.Equals(resolved, key, StringComparison.Ordinal)
            ? variant
            : resolved;
    }
}
