using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    /// <summary>Upper bound of listed families; a machine with more still lists the first (alphabetical) ones.</summary>
    internal const int MaxFamilies = 2048;

    /// <summary>Size cap for the small Linux settings files read for the configured font.</summary>
    internal const int ConfigFileMaxBytes = 64 * 1024;

    private static readonly string[] SilentSubstitutes = ["Helvetica", "Helvetica Neue", "Arial", "Times", "Times New Roman"];

    private static readonly object Gate = new();
    private static IReadOnlyList<string>? s_families;
    private static readonly Dictionary<FontSlot, string?> s_heads = new();

    internal static bool IsSystemChoice(string? value) => string.Equals(value, SystemChoice, StringComparison.Ordinal);

    /// <summary>Whether the catalog has been read already (it is read when a picker opens, never at startup).</summary>
    internal static bool IsLoaded
    {
        get { lock (Gate) return s_families != null; }
    }

    /// <summary>Installed family names, sorted, without duplicates, hidden names and names the app cannot store. Read once.</summary>
    internal static IReadOnlyList<string> Families()
    {
        lock (Gate)
        {
            if (s_families != null) return s_families;
        }
        IReadOnlyList<string> loaded;
        try
        {
            loaded = Normalize(FontManager.Current.SystemFonts.Select(family => family.Name));
        }
        catch (Exception)
        {
            loaded = [];
        }
        lock (Gate) return s_families ??= loaded;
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
    internal static IReadOnlyList<string> Normalize(IEnumerable<string?> names) => names
        .Select(name => name?.Trim())
        .Where(IsPickableName)
        .Select(name => name!)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
        .Take(MaxFamilies)
        .ToArray();

    /// <summary>A name the picker may offer: plain, printable, not hidden (leading '.' or '@') and short enough for the profile.</summary>
    internal static bool IsPickableName(string? name) => !string.IsNullOrEmpty(name)
        && name.Length <= Theming.PersonalAppearance.FontFamilyMaxLength
        && name[0] is not ('.' or '@')
        && name.IndexOfAny(['/', '\\', ':', '#', ',', '\u2028', '\u2029']) < 0
        && !name.Any(char.IsControl);

    /// <summary>The platform's system font candidates for a slot, best first. The first one that verifies is the head.</summary>
    internal static IReadOnlyList<string> SystemCandidates(FontSlot slot, ReaderFonts.FontPlatform platform, string? configured = null)
    {
        if (slot == FontSlot.Mono)
            return configured is { Length: > 0 } ? ReaderFonts.MonoFamilies(platform).Prepend(configured).ToArray() : ReaderFonts.MonoFamilies(platform);
        return platform switch
        {
            ReaderFonts.FontPlatform.Windows => ["Segoe UI Variable Text", "Segoe UI"],
            // ".AppleSystemUIFont" is the name CoreText resolves to the current system face (SF). A missing "SF Pro" name
            // silently becomes Helvetica, which is why every candidate is verified and Helvetica is never accepted as an answer.
            ReaderFonts.FontPlatform.MacOS => [".AppleSystemUIFont", "SF Pro Text", "SF Pro"],
            _ => configured is { Length: > 0 } ? [configured] : []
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
    /// accepted when anything other than a substitute answers. Null when no candidate verifies; the built-in head then applies.
    /// </summary>
    internal static string? FirstVerified(IEnumerable<string> candidates, Func<string, string?> resolve)
    {
        foreach (string candidate in candidates)
        {
            string? resolved = resolve(candidate);
            if (IsSilentSubstitute(candidate, resolved)) continue;
            if (candidate[0] != '.' && !string.Equals(candidate, resolved, StringComparison.OrdinalIgnoreCase)) continue;
            return candidate;
        }
        return null;
    }

    /// <summary>The single verified family head of "System font" for a slot on this machine; cached for the process.</summary>
    internal static string? SystemHead(FontSlot slot)
    {
        lock (Gate)
        {
            if (s_heads.TryGetValue(slot, out string? cached)) return cached;
        }
        ReaderFonts.FontPlatform platform = ReaderFonts.CurrentPlatform;
        string? configured = platform != ReaderFonts.FontPlatform.Linux ? null
            : LinuxConfiguredFamily(slot == FontSlot.Mono) ?? (slot == FontSlot.Mono ? null : DefaultFamilyName());
        string? head = FirstVerified(SystemCandidates(slot, platform, configured), ResolveFamily);
        lock (Gate) return s_heads[slot] = head;
    }

    private static string? DefaultFamilyName()
    {
        try { return FontManager.Current.DefaultFontFamily.Name; }
        catch (Exception) { return null; }
    }

    private static string? ResolveFamily(string requested)
    {
        try
        {
            return FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily(requested)), out GlyphTypeface? glyph)
                ? glyph!.FamilyName : null;
        }
        catch (Exception)
        {
            // No Avalonia font manager (plain unit test, shutdown): trust the candidate rather than hiding the user's choice.
            return requested;
        }
    }

    /// <summary>
    /// The font a Linux desktop session is configured with: GTK 3/4 <c>gtk-font-name</c> (settings.ini) first, then KDE
    /// <c>kdeglobals</c> <c>[General] font</c>. Both are tiny files inside the user's own config directory. The portal and live
    /// following belong to the shared Linux settings service of 1.3; fontconfig's default (Avalonia's) is the last resort.
    /// </summary>
    internal static string? LinuxConfiguredFamily(bool mono, string? configHome = null, Func<string, string?>? readFile = null)
    {
        configHome ??= Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        readFile ??= ReadSmallFile;
        foreach (string gtk in new[] { "gtk-4.0", "gtk-3.0" })
        {
            string? family = mono
                ? null
                : FamilyFromGtkSettings(readFile(Path.Combine(configHome, gtk, "settings.ini")), "gtk-font-name");
            if (family != null) return family;
        }
        return FamilyFromKdeGlobals(readFile(Path.Combine(configHome, "kdeglobals")), mono ? "fixed" : "font");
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

    private static string? ReadSmallFile(string path)
    {
        try
        {
            FileInfo info = new(path);
            if (!info.Exists || info.Length > ConfigFileMaxBytes) return null;
            return File.ReadAllText(path);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
