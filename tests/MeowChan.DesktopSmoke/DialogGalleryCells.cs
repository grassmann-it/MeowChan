using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

// Parses MEOWCHAN_DIALOG_GALLERY_CELLS for the dialog gallery. Supports explicit cells ("ru:Dark,ja:Dark"),
// the shorthand "packs" / "packs:Light" / "packs:Dark" for all ten bundled language packs, and "all" / "all:Light" /
// "all:Dark" for all twelve built-in and bundled languages.
internal static class DialogGalleryCells
{
    internal const string EnvironmentVariable = "MEOWCHAN_DIALOG_GALLERY_CELLS";

    internal static readonly (string Language, string Theme)[] DefaultCells =
    [
        ("en", "Light"),
        ("en", "Dark"),
        ("de", "Light"),
        ("de", "Dark")
    ];

    internal static (string Language, string Theme)[] Parse(string? configured, IReadOnlyList<string>? bundledPacks = null)
    {
        if (string.IsNullOrWhiteSpace(configured)) return [.. DefaultCells];

        IReadOnlyList<string> packs = bundledPacks ?? Texts.BundledPackCodes();
        List<(string Language, string Theme)> result = [];
        HashSet<(string Language, string Theme)> seen = new(CellComparer.Instance);

        foreach (string token in configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = token.Split(':', 2, StringSplitOptions.TrimEntries);
            string code = parts[0];
            if (code.Length == 0) continue;
            string theme = parts.Length > 1 && parts[1].Equals("Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";

            if (code.Equals("packs", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string pack in packs) Add(pack, theme);
            }
            else if (code.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                Add("en", theme);
                Add("de", theme);
                foreach (string pack in packs) Add(pack, theme);
            }
            else
            {
                Add(code, theme);
            }
        }

        return result.Count > 0 ? [.. result] : [.. DefaultCells];

        void Add(string language, string theme)
        {
            var cell = (language, theme);
            if (seen.Add(cell)) result.Add(cell);
        }
    }

    /// <summary>Builds a comma-separated <c>MEOWCHAN_DIALOG_GALLERY_CELLS</c> value covering all ten bundled packs.</summary>
    internal static string AllTenPacksSpec(string theme = "Dark", IReadOnlyList<string>? bundledPacks = null)
    {
        string normalizedTheme = theme.Equals("Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        IReadOnlyList<string> packs = bundledPacks ?? Texts.BundledPackCodes();
        return string.Join(",", packs.Select(code => code + ":" + normalizedTheme));
    }

    private sealed class CellComparer : IEqualityComparer<(string Language, string Theme)>
    {
        internal static readonly CellComparer Instance = new();

        public bool Equals((string Language, string Theme) x, (string Language, string Theme) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Language, y.Language)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Theme, y.Theme);

        public int GetHashCode((string Language, string Theme) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Language),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Theme));
    }
}
