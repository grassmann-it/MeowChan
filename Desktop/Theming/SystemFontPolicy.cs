using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Pure rules for the opt-in "Use system font" option (UIX-16): turns what each desktop reports (GNOME Pango description,
/// KDE Qt font string, the platform default) into a safe comma list of font families for <see cref="ReaderFonts.UiFamily(string?, string?)"/>.
/// Inter and the CJK fallbacks always stay behind the system families, so no glyph goes missing.
/// </summary>
internal static class SystemFontPolicy
{
    internal const int MaximumFamilyLength = 64;
    internal const string WindowsFamilies = "Segoe UI Variable Text, Segoe UI";

    private static readonly HashSet<string> StyleWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "regular", "book", "normal", "bold", "semibold", "semi-bold", "demibold", "demi-bold", "extrabold", "extra-bold", "ultrabold",
        "black", "heavy", "medium", "light", "semilight", "semi-light", "extralight", "extra-light", "ultralight", "thin",
        "italic", "oblique", "condensed", "semi-condensed", "expanded", "roman",
    };

    /// <summary>One safe family name, or null: no commas, quotes, control characters or path-like names, at most 64 characters.</summary>
    internal static string? SanitizeFamily(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string trimmed = name.Trim().Trim('\'', '"').Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaximumFamilyLength) return null;
        foreach (char c in trimmed)
            if (char.IsControl(c) || c is ',' or '\'' or '"' or '/' or '\\' or '#' or ':' or ';') return null;
        return trimmed;
    }

    /// <summary>Family of a GNOME <c>font-name</c> value such as <c>Cantarell 11</c> or <c>Adwaita Sans Bold 11</c>.</summary>
    internal static string? ParseGnomeFont(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        List<string> words = value.Trim().Trim('\'', '"').Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (words.Count > 1 && double.TryParse(words[^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            words.RemoveAt(words.Count - 1);
        while (words.Count > 1 && StyleWords.Contains(words[^1])) words.RemoveAt(words.Count - 1);
        return SanitizeFamily(string.Join(' ', words));
    }

    /// <summary>Family of a KDE <c>font</c> value: the first comma field of <c>Noto Sans,10,-1,5,400,0,0,0,0,0,0,0,0,0,0,1</c>.</summary>
    internal static string? ParseKdeFont(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        int comma = value.IndexOf(',');
        return SanitizeFamily(comma < 0 ? value : value[..comma]);
    }

    /// <summary>
    /// The system families to put before Inter for <paramref name="desktop"/>, or null when nothing usable is known (the bundled font stays).
    /// <paramref name="gnomeFont"/> / <paramref name="kdeFont"/> are the raw portal values (Linux only); <paramref name="platformDefault"/> is
    /// the platform's default UI family as the font manager reports it.
    /// </summary>
    internal static string? Families(PlatformDesktop desktop, string? gnomeFont, string? kdeFont, string? platformDefault)
    {
        string? gnome = ParseGnomeFont(gnomeFont), kde = ParseKdeFont(kdeFont), fallback = SanitizeFamily(platformDefault);
        return desktop switch
        {
            PlatformDesktop.Windows => WindowsFamilies,
            PlatformDesktop.MacOS => fallback,
            PlatformDesktop.LinuxGnome => gnome ?? kde ?? fallback,
            PlatformDesktop.LinuxKde => kde ?? gnome ?? fallback,
            _ => gnome ?? kde ?? fallback,
        };
    }
}
