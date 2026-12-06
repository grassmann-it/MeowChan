using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Platform;

namespace MeowChan.Desktop.Theming;

/// <summary>Owns the probed faces and their role registrations for one activation or preview.</summary>
internal sealed class ThemeFontCollection
{
    private static readonly OpenTypeTag WeightAxis = new('w', 'g', 'h', 't');
    private readonly Dictionary<(ThemeTokenTheme, FontSlot), RoleCollection> _slots = new();
    private readonly Dictionary<string, GlyphTypeface> _faces = new(StringComparer.Ordinal);
    private readonly List<ThemeTokenDiagnostic> _warnings = new();
    private FontManager? _manager;

    private readonly string _key;

    private ThemeFontCollection(bool preview) =>
        _key = (preview ? "fonts:theme-trial-" : "fonts:theme-") + Guid.NewGuid().ToString("N");

    /// <summary>Opening a preview rejects damaged faces. A previously installed package can instead degrade by slot.</summary>
    internal static ThemeFontCollection Open(ThemeTokenDocument document, ThemePackageLimits limits,
        Func<string, int, byte[]?> read, bool preview, bool fromStore = false)
    {
        bool strict = preview && !fromStore;
        var collection = new ThemeFontCollection(preview);
        var budget = new ThemePackageLimits.Budget(limits);
        var unavailable = new Dictionary<string, ThemeTokenDiagnosticCode>(StringComparer.Ordinal);
        var licenses = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var (variant, slot, reference) in ThemeFontValidator.Slots(document))
            {
                string path = ThemeFontValidator.SlotPath(document, variant, slot);
                var faces = new List<GlyphTypeface>();
                foreach (ThemeFontFace face in ThemeFontValidator.Faces(reference))
                {
                    if (TryLoadFace(face, reference.Family!, path) is { } glyphs) faces.Add(glyphs);
                }
                if (faces.Count == 0) continue;

                // Avalonia checks the real family name for composite font fallbacks. Scope lookup
                // through the URI so two variants can still use different faces with that name.
                string key = collection._key + "-" + variant.ToString().ToLowerInvariant() + "-" + slot.ToString().ToLowerInvariant();
                try
                {
#pragma warning disable CA2000 // The collection owns the role registration until Close removes it from Avalonia.
                    collection._slots.Add((variant, slot), new RoleCollection(key, path,
                        Nearest(faces, FontWeight.Normal), Nearest(faces, FontWeight.SemiBold)));
#pragma warning restore CA2000
                }
                catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
                {
                    if (strict) throw ThemeFontValidator.Error(path, ThemeTokenDiagnosticCode.FontLoad);
                    collection.Warn(path, ThemeTokenDiagnosticCode.FontLoad);
                }
            }
            if (collection._slots.Count > 0)
            {
                collection._manager = FontManager.Current;
                foreach (RoleCollection role in collection._slots.Values) collection._manager.AddFontCollection(role);
            }
            return collection;
        }
        catch
        {
            collection.Close();
            throw;
        }

        GlyphTypeface? TryLoadFace(ThemeFontFace face, string family, string path)
        {
            string? file = null;
            try
            {
                if (!ThemeFontValidator.IsFontAsset(face.Asset))
                    throw ThemeFontValidator.Error(path, ThemeTokenDiagnosticCode.FontFormat);
                if (!licenses.Contains(face.License))
                {
                    ThemeFontValidator.ValidateLicense(face.License, path, ReadLicense);
                    licenses.Add(face.License);
                }
                if (ThemeFontValidator.IsProprietaryFamily(family))
                    throw ThemeFontValidator.Error(path, ThemeTokenDiagnosticCode.FontFamily);

                file = face.Asset[5..];
                if (collection._faces.TryGetValue(file, out GlyphTypeface? existing))
                {
                    if (!MatchesFamily(existing, family)) throw ThemeFontValidator.Error(path, ThemeTokenDiagnosticCode.FontFamily);
                    return existing;
                }
                if (unavailable.TryGetValue(file, out ThemeTokenDiagnosticCode known))
                    return Unavailable(path, file, known);
                int ceiling = budget.NextFontBytes;
                byte[]? bytes = read(file, ceiling);
                if (bytes == null) return Unavailable(path, file, ThemeTokenDiagnosticCode.FontMissing);
                if (!budget.TryAdd(bytes.Length, font: true)) throw ThemePackArchive.TooLarge();
                ThemeFontValidator.ValidateSfnt(bytes, file, family, path);
                GlyphTypeface loaded = LoadNative(bytes, family, path);
                collection._faces.Add(file, loaded);
                return loaded;
            }
            catch (DirectoryNotFoundException) when (!strict)
            {
                return Unavailable(path, file, ThemeTokenDiagnosticCode.FontMissing);
            }
            catch (Exception error) when (!strict && error is ThemeFileException or IOException or UnauthorizedAccessException)
            {
                ThemeTokenDiagnosticCode code = error is ThemeFileException { Diagnostic: { } detail }
                    ? detail.Code : error is ThemeFileException { Reason: ThemeFileError.TooLarge } or MeowChan.Persistence.ProfileDocumentTooLargeException
                        ? ThemeTokenDiagnosticCode.TooLarge : ThemeTokenDiagnosticCode.FontLoad;
                return Unavailable(path, file, code);
            }
        }

        GlyphTypeface? Unavailable(string path, string? file, ThemeTokenDiagnosticCode code)
        {
            if (file != null && !collection._faces.ContainsKey(file)) unavailable.TryAdd(file, code);
            collection.Warn(path, code);
            return null;
        }

        byte[]? ReadLicense(string name)
        {
            byte[]? bytes = read(name, budget.RemainingPackBytes);
            if (bytes != null && !budget.TryAdd(bytes.Length, font: false)) throw ThemePackArchive.TooLarge();
            return bytes;
        }
    }

    private static GlyphTypeface LoadNative(byte[] bytes, string family, string path)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        IPlatformTypeface? native = null;
        GlyphTypeface? glyphs = null;
        try
        {
            var platform = AvaloniaLocator.Current.GetRequiredService<IFontManagerImpl>();
#pragma warning disable CA2000 // GlyphTypeface takes ownership on success. The finally block disposes failed creations.
            if (!platform.TryCreateGlyphTypeface(stream, FontSimulations.None, out native))
                throw ThemeFontValidator.Error(path, ThemeTokenDiagnosticCode.FontLoad);
#pragma warning restore CA2000
            glyphs = new GlyphTypeface(native);
            native = null; // GlyphTypeface owns the native face once its constructor succeeds.
            if (!MatchesFamily(glyphs, family)) throw ThemeFontValidator.Error(path, ThemeTokenDiagnosticCode.FontFamily);
            if (glyphs.Metrics is not { DesignEmHeight: > 0, Ascent: not 0, Descent: not 0 }
                || !Covers(glyphs, "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789"))
                throw ThemeFontValidator.Error(path, ThemeTokenDiagnosticCode.FontLoad);
            GlyphTypeface result = glyphs;
            glyphs = null;
            return result;
        }
        catch (Exception error) when (error is not (ThemeFileException or OutOfMemoryException or OperationCanceledException))
        {
            throw ThemeFontValidator.Error(path, ThemeTokenDiagnosticCode.FontLoad);
        }
        finally
        {
            glyphs?.Dispose();
            native?.Dispose();
        }
    }

    private static bool MatchesFamily(GlyphTypeface face, string family) =>
        ThemeTokenDocumentFile.IsFontFamily(face.FamilyName) && face.FamilyName == face.FamilyName.Trim() &&
        !ThemeFontValidator.IsProprietaryFamily(face.FamilyName) &&
        (string.Equals(face.FamilyName, family, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(face.TypographicFamilyName, family, StringComparison.OrdinalIgnoreCase) ||
         face.FamilyNames.Values.Contains(family, StringComparer.OrdinalIgnoreCase));

    private static GlyphTypeface Nearest(List<GlyphTypeface> faces, FontWeight weight)
    {
        var match = faces.Select(face =>
            {
                FontVariationAxis axis = face.VariationAxes.FirstOrDefault(axis => axis.Tag.Equals(WeightAxis));
                bool variable = axis.Tag.Equals(WeightAxis) && float.IsFinite(axis.MinimumValue) &&
                    float.IsFinite(axis.MaximumValue) && axis.MinimumValue <= axis.MaximumValue;
                float actual = variable ? Math.Clamp((float)weight, axis.MinimumValue, axis.MaximumValue) : (int)face.Weight;
                return (Face: face, Variable: variable, Weight: actual);
            })
            .OrderBy(match => match.Face.Style != FontStyle.Normal)
            .ThenBy(match => Math.Abs(match.Weight - (int)weight))
            .First();
        return match.Variable
            ? match.Face.WithVariations(new FontVariationSettings([new FontVariation(WeightAxis, match.Weight)]))
            : match.Face;
    }

    private static bool HasGlyph(GlyphTypeface face, int codepoint) =>
        face.CharacterToGlyphMap.TryGetGlyph(codepoint, out ushort glyph) && glyph != 0 && glyph < face.GlyphCount;

    private static bool Covers(GlyphTypeface face, string sample) => sample.All(c => HasGlyph(face, c));

    internal static string LanguageSample(string? language) => language?.ToLowerInvariant() switch
    {
        "cs" => "Příliš žluťoučký kůň",
        "de" => "ÄÖÜäöüß",
        "es" => "ÁÉÍÓÚÜÑáéíóúüñ¡¿",
        "fr" => "ÀÂÆÇÉÈÊËÎÏÔŒÙÛÜŸàâæçéèêëîïôœùûüÿ",
        "it" => "ÀÈÉÌÒÙàèéìòù",
        "ja" => "日本語ひらがなカタカナ",
        "ko" => "한글테마",
        "pl" => "Zażółć gęślą jaźń",
        "pt-br" => "ÁÂÃÀÇÉÊÍÓÔÕÚÜáâãàçéêíóôõúü",
        "ru" => "ПриветЁё",
        "zh-hans" => "简体中文设置",
        _ => "Theme0123"
    };

    internal IEnumerable<ThemeTokenDiagnostic> Diagnostics(string? language)
    {
        foreach (ThemeTokenDiagnostic diagnostic in _warnings.Distinct()) yield return diagnostic;
        string sample = LanguageSample(language);
        foreach (RoleCollection slot in _slots.Values)
            if (!Covers(slot.Regular, sample) || !Covers(slot.Strong, sample))
                yield return new(ThemeTokenDiagnosticSeverity.Warning, slot.Path, ThemeTokenDiagnosticCode.FontCoverage, sample);
    }

    private void Warn(string path, ThemeTokenDiagnosticCode code) =>
        _warnings.Add(new(ThemeTokenDiagnosticSeverity.Warning, path, code, code.ToString()));

    internal string? Head(ThemeTokenTheme variant, FontSlot slot) =>
        _slots.TryGetValue((variant, slot), out RoleCollection? entry) ? entry.Head : null;

    internal void Close()
    {
        if (_manager is { } manager)
            foreach (RoleCollection role in _slots.Values) manager.RemoveFontCollection(role.Key);
        _manager = null;
        _slots.Clear();
        // Avalonia owns WithVariations instances through the source face and disposes them with that face.
        foreach (GlyphTypeface face in _faces.Values) face.Dispose();
        _faces.Clear();
    }

    private sealed class RoleCollection : IFontCollection
    {
        private readonly FontFamily[] _families;
        public Uri Key { get; }
        public int Count => _families.Length;
        public FontFamily this[int index] => _families[index];
        internal string Path { get; }
        internal string Head { get; }
        internal GlyphTypeface Regular { get; }
        internal GlyphTypeface Strong { get; }

        internal RoleCollection(string key, string path, GlyphTypeface regular, GlyphTypeface strong)
        {
            Key = new Uri(key);
            Path = path;
            Regular = regular;
            Strong = strong;
            string regularHead = key + "#" + regular.FamilyName;
            if (regular.FamilyName == strong.FamilyName)
            {
                _families = [new FontFamily(regularHead)];
                Head = regularHead;
            }
            else
            {
                string strongHead = key + "#" + strong.FamilyName;
                _families = [new FontFamily(regularHead), new FontFamily(strongHead)];
                Head = regularHead + ", " + strongHead;
            }
        }

        public bool TryGetGlyphTypeface(string familyName, FontStyle style, FontWeight weight, FontStretch stretch,
            [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
        {
            GlyphTypeface face = (int)weight >= (int)FontWeight.SemiBold ? Strong : Regular;
            glyphTypeface = string.Equals(face.FamilyName, familyName, StringComparison.Ordinal) ? face : null;
            return glyphTypeface != null;
        }

        public bool TryMatchCharacter(int codepoint, FontStyle style, FontWeight weight, FontStretch stretch,
            string? familyName, CultureInfo? culture, out Typeface typeface)
        {
            typeface = default;
            if (familyName == null || !TryGetGlyphTypeface(familyName, style, weight, stretch, out GlyphTypeface? face) ||
                !HasGlyph(face, codepoint)) return false;
            FontFamily family = _families[0].Name == familyName ? _families[0] : _families[1];
            typeface = new Typeface(family, style, weight, stretch);
            return true;
        }

        public bool TryGetFamilyTypefaces(string familyName, [NotNullWhen(true)] out IReadOnlyList<Typeface>? familyTypefaces)
        {
            var matches = new List<Typeface>(2);
            if (_families[0].Name == familyName) matches.Add(new Typeface(_families[0]));
            if (_families[^1].Name == familyName) matches.Add(new Typeface(_families[^1], weight: FontWeight.SemiBold));
            familyTypefaces = matches.Count == 0 ? null : matches;
            return familyTypefaces != null;
        }

        public bool TryGetNearestMatch(string familyName, FontStyle style, FontWeight weight, FontStretch stretch,
            [NotNullWhen(true)] out GlyphTypeface? glyphTypeface) =>
            TryGetGlyphTypeface(familyName, style, weight, stretch, out glyphTypeface);

        public bool TryCreateSyntheticGlyphTypeface(GlyphTypeface glyphTypeface, FontStyle style, FontWeight weight, FontStretch stretch,
            [NotNullWhen(true)] out GlyphTypeface? syntheticGlyphTypeface)
        {
            syntheticGlyphTypeface = null;
            return false;
        }

        // The parent owns the native faces, which may be shared by multiple roles.
        public void Dispose() { }
        public IEnumerator<FontFamily> GetEnumerator() => ((IEnumerable<FontFamily>)_families).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
