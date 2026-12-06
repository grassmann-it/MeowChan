using System;
using System.Collections.Generic;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// FX-06 accent source preference (<c>Config.AccentColorMode</c>).
/// <list type="bullet">
/// <item><b>System</b> (default): uses the active theme's standard accent (or saved theme colors); no media sampling.</item>
/// <item><b>Media</b>: derives a contrast-clamped accent from the image or video thumbnail shown in the gallery viewer.</item>
/// <item><b>Custom</b>: pins the accent to the user's saved theme colors from “Customize colors…” without media adaptation.</item>
/// </list>
/// </summary>
internal static class AccentColorMode
{
    internal const string System = "System";
    internal const string Media = "Media";
    internal const string Custom = "Custom";

    internal static IReadOnlyList<string> All { get; } = [System, Media, Custom];

    internal static string Normalize(string? value)
    {
        string? trimmed = value?.Trim();
        if (string.Equals(trimmed, Media, StringComparison.OrdinalIgnoreCase)) return Media;
        if (string.Equals(trimmed, Custom, StringComparison.OrdinalIgnoreCase)) return Custom;
        return System;
    }

    internal static bool IsFromMedia(string? value) => Normalize(value) == Media;
}
