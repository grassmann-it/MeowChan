using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Media;

namespace MeowChan.Desktop;

/// <summary>The three font roles a user can pick a family for.</summary>
internal enum FontSlot { Ui, Reading, Mono }

/// <summary>
/// TS-23b: the installed font families for the UI/Reader/Mono pickers and the platform-specific meaning of "System font".
/// The catalog is read lazily, when a picker opens for the first time, and cached for the process. "System font" is stored as
/// the sentinel <see cref="SystemChoice"/> (it contains ':', so it can never be a real family name) and resolved on every theme
/// publish to one verified family head: Segoe UI Variable Text on Windows, the CoreText system font on macOS, the GTK/KDE
/// configured font or the fontconfig default on Linux. Only the primary head is replaced; the Inter / Noto Sans / CJK / emoji
/// chain of <see cref="ReaderFonts"/> always stays behind it.
/// </summary>
internal static class SystemFontCatalog
{
    /// <summary>Profile value for "follow the platform's system font". Not a family name (':' is rejected as one).</summary>
    internal const string SystemChoice = "system:default";

    internal const int FamilyLimitDefault = 2048, FamilyLimitMinimum = 128, FamilyLimitMaximum = 4096;
    internal const int ConfigKiBDefault = 64, ConfigKiBMinimum = 16, ConfigKiBMaximum = 256;

    private static readonly string[] SilentSubstitutes = ["Helvetica", "Helvetica Neue", "Arial", "Times", "Times New Roman"];

    private static readonly object Gate = new();
    private static IReadOnlyList<string>? s_families;
    private static int s_familyLimit;
    private static readonly Dictionary<FontSlot, (int LimitKiB, string Head)> s_heads = new();

    internal static bool IsSystemChoice(string? value) => string.Equals(value, SystemChoice, StringComparison.Ordinal);

    /// <summary>Whether the catalog has been read already (it is read when a picker opens, never at startup).</summary>
    internal static bool IsLoaded(int limit)
    {
        lock (Gate) return s_families != null && s_familyLimit == limit;
    }

    /// <summary>Installed family names, sorted, without duplicates, hidden names and names the app cannot store. Read once.</summary>
    internal static IReadOnlyList<string> Families(int limit)
    {
        lock (Gate)
        {
            if (s_families != null && s_familyLimit == limit) return s_families;
            try
            {
                s_families = Normalize(FontManager.Current.SystemFonts.Select(family => family.Name), limit);
                s_familyLimit = limit;
                return s_families;
            }
            catch (Exception)
            {
                return [];
            }
        }
    }

    /// <summary>Forget the cached catalog and system heads, for the next picker opening (fonts installed while the app runs).</summary>
    internal static void Invalidate()
    {
        lock (Gate)
        {
            s_families = null;
            s_heads.Clear();
        }
    }

    /// <summary>Sorted, de-duplicated (case-insensitive) family names that the profile can store and Avalonia reads as a plain name.</summary>
    internal static IReadOnlyList<string> Normalize(IEnumerable<string?> names, int limit = FamilyLimitDefault) => names
        .Select(name => name?.Trim())
        .Where(IsPickableName)
        .Select(name => name!)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
        .Take(Math.Clamp(limit, FamilyLimitMinimum, FamilyLimitMaximum))
        .ToArray();

    /// <summary>A name the picker may offer: plain, printable, not hidden (leading '.' or '@') and short enough for the profile.</summary>
    internal static bool IsPickableName(string? name) => !string.IsNullOrEmpty(name)
        && name.Length <= Theming.PersonalAppearance.FontFamilyMaxLength
        && name[0] is not ('.' or '@')
        && name.IndexOfAny(['/', '\\', ':', '#', ',', '\u2028', '\u2029']) < 0
        && !name.Any(char.IsControl);

    /// <summary>The platform's system font candidates for a slot, best first. The first one that verifies is the head.</summary>
    internal static IReadOnlyList<string> SystemCandidates(FontSlot slot, ReaderFonts.FontPlatform platform)
    {
        if (slot == FontSlot.Mono)
            return ReaderFonts.MonoFamilies(platform);
        return platform switch
        {
            ReaderFonts.FontPlatform.Windows => ["Segoe UI Variable Text", "Segoe UI"],
            // ".AppleSystemUIFont" is the name CoreText resolves to the current system face (SF). A missing "SF Pro" name
            // silently becomes Helvetica, which is why every candidate is verified and Helvetica is never accepted as an answer.
            ReaderFonts.FontPlatform.MacOS => [".AppleSystemUIFont", "SF Pro Text", "SF Pro"],
            _ => []
        };
    }

    /// <summary>
    /// True when the platform answered a request for <paramref name="requested"/> with a different, generic face. This is the
    /// macOS "Helvetica trap": an unknown family name resolves to Helvetica without any error.
    /// </summary>
    internal static bool IsSilentSubstitute(string requested, string? resolved)
    {
        if (string.IsNullOrWhiteSpace(resolved)) return true;
        if (string.Equals(requested, resolved, StringComparison.OrdinalIgnoreCase)) return false;
        return SilentSubstitutes.Any(name => string.Equals(name, resolved, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The first candidate the platform really has. <paramref name="resolve"/> maps a requested name to the family name that
    /// answered; a name that comes back as Helvetica (or another generic face) is rejected, a '.'-prefixed system name is
    /// accepted when CoreText returns the system face. Null when no candidate verifies; the built-in head then applies.
    /// </summary>
    internal static string? FirstVerified(IEnumerable<string> candidates, Func<string, string?> resolve)
    {
        foreach (string candidate in candidates)
        {
            string? resolved;
            try { resolved = resolve(candidate); }
            catch (Exception) { continue; }
            if (IsSilentSubstitute(candidate, resolved)) continue;
            if (string.Equals(candidate, resolved, StringComparison.OrdinalIgnoreCase)) return candidate;
            if (candidate == ".AppleSystemUIFont" && resolved is { } family
                && (family.StartsWith(".SF", StringComparison.OrdinalIgnoreCase)
                    || family.StartsWith("SF Pro", StringComparison.OrdinalIgnoreCase)
                    || family.StartsWith("San Francisco", StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
        return null;
    }

    /// <summary>The single verified family head of "System font" for a slot on this machine; cached for the process.</summary>
    internal static string? SystemHead(FontSlot slot, int configLimitKiB = ConfigKiBDefault)
    {
        lock (Gate)
        {
            if (s_heads.TryGetValue(slot, out var cached) && cached.LimitKiB == configLimitKiB) return cached.Head;
        }
        ReaderFonts.FontPlatform platform = ReaderFonts.CurrentPlatform;
        IEnumerable<string> candidates = platform == ReaderFonts.FontPlatform.Linux
            ? LinuxCandidates(slot, configLimitKiB, DefaultFamilyName)
            : SystemCandidates(slot, platform);
        string? head = FirstVerified(candidates, ResolveFamily);
        if (head != null)
            lock (Gate) s_heads[slot] = (configLimitKiB, head);
        return head;
    }

    private static string? DefaultFamilyName()
    {
        try { return FontManager.Current.DefaultFontFamily.Name; }
        catch (Exception) { return null; }
    }

    private static string? ResolveFamily(string requested) =>
        FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily(requested)), out GlyphTypeface? glyph)
            ? glyph.FamilyName : null;

    /// <summary>
    /// The font a Linux desktop session is configured with: GTK 3/4 <c>gtk-font-name</c> (settings.ini) first, then KDE
    /// <c>kdeglobals</c> <c>[General] font</c>. Both are tiny files inside the user's own config directory. The portal and live
    /// following belong to the shared Linux settings service of 1.3; fontconfig's default (Avalonia's) is the last resort.
    /// </summary>
    internal static IEnumerable<string> LinuxCandidates(FontSlot slot, int limitKiB, Func<string?> defaultFamily,
        string? configHome = null, Func<string, string?>? readFile = null)
    {
        bool mono = slot == FontSlot.Mono;
        configHome ??= Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        readFile ??= path => ReadSmallFile(path, limitKiB);
        if (!mono)
            foreach (string gtk in new[] { "gtk-4.0", "gtk-3.0" })
                if (FamilyFromGtkSettings(readFile(Path.Combine(configHome, gtk, "settings.ini")), "gtk-font-name") is { } family)
                    yield return family;
        if (FamilyFromKdeGlobals(readFile(Path.Combine(configHome, "kdeglobals")), mono ? "fixed" : "font") is { } kde)
            yield return kde;
        if (mono)
            foreach (string family in ReaderFonts.MonoFamilies(ReaderFonts.FontPlatform.Linux)) yield return family;
        else if (defaultFamily() is { } fallback && IsPickableName(fallback))
            yield return fallback;
    }

    /// <summary><c>gtk-font-name=Cantarell 11</c> or <c>Noto Sans Bold Italic 10</c> to the bare family name.</summary>
    internal static string? FamilyFromGtkSettings(string? ini, string key)
    {
        string? value = IniValue(ini, "Settings", key);
        if (value == null) return null;
        string[] words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int end = words.Length;
        if (end > 0 && double.TryParse(words[end - 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) end--;
        string[] styles = ["Bold", "Italic", "Oblique", "Light", "Medium", "Regular", "Semi-Bold", "Semibold", "Condensed", "Heavy"];
        while (end > 1 && styles.Contains(words[end - 1], StringComparer.OrdinalIgnoreCase)) end--;
        string family = string.Join(' ', words.Take(end));
        return IsPickableName(family) ? family : null;
    }

    /// <summary><c>font=Noto Sans,10,-1,5,50,0,0,0,0,0</c> in <c>[General]</c> to the family name.</summary>
    internal static string? FamilyFromKdeGlobals(string? ini, string key)
    {
        string? value = IniValue(ini, "General", key);
        string? family = value?.Split(',')[0].Trim();
        return IsPickableName(family) ? family : null;
    }

    private static string? IniValue(string? ini, string section, string key)
    {
        if (string.IsNullOrEmpty(ini)) return null;
        bool inSection = false;
        foreach (string raw in ini.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[')
            {
                inSection = string.Equals(line, "[" + section + "]", StringComparison.Ordinal);
                continue;
            }
            int equals = line.IndexOf('=');
            if (!inSection || equals <= 0 || !string.Equals(line[..equals].Trim(), key, StringComparison.Ordinal)) continue;
            return line[(equals + 1)..].Trim().Trim('"');
        }
        return null;
    }

    internal static string? ReadSmallFile(string path, int limitKiB)
    {
        try
        {
            int limit = Math.Clamp(limitKiB, ConfigKiBMinimum, ConfigKiBMaximum) * 1024;
            using FileStream file = File.OpenRead(path);
            long length = file.Length;
            if (length > limit) return null;
            byte[] data = new byte[(int)length];
            file.ReadExactly(data);
            if (file.ReadByte() != -1) return null;
            using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
