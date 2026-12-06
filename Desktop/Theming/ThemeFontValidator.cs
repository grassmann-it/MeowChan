using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using System.Threading;
using MeowChan.Desktop.Distribution;

namespace MeowChan.Desktop.Theming;

/// <summary>Checks package declarations and the SFNT envelope before a native font parser sees any bytes.</summary>
internal static class ThemeFontValidator
{
    private static readonly Encoding Utf16Be = new UnicodeEncoding(true, false, true);
    private static readonly string[] ProprietaryFamilies = ["Segoe", "SFPro", "SFMono", "SFCompact", "SFNS", "SanFrancisco",
        "AppleSystemUIFont", "Arial", "Calibri", "Cambria", "Consolas", "Tahoma", "Helvetica", "TimesNewRoman", "Aptos",
        "Verdana", "CourierNew", "MSUI", "Menlo", "PingFang", "Hiragino"];

    private static readonly string[] ProprietaryFallbackFamilies = new[] { ReaderFonts.FontPlatform.Windows, ReaderFonts.FontPlatform.MacOS }
        .SelectMany(platform => Enum.GetValues<CjkScript>().SelectMany(script => ReaderFonts.FamilyNames(script, platform))
            .Concat(ReaderFonts.EmojiFamilies(platform)))
        .Select(FamilyIdentifier).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static bool IsFontAsset([NotNullWhen(true)] string? asset) =>
        asset?.StartsWith("pack:fonts/", StringComparison.Ordinal) == true && IsRelativePath(asset[5..]) && IsFontFile(asset);

    internal static bool IsFontFile(string path) => path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase);

    internal static bool IsLicenseReference([NotNullWhen(true)] string? license) => license != null && UserThemeLibrary.IsPackLicense(license)
        && (IsLicenseFile(license) ? IsRelativePath(license) : SpdxLicenseIds.Contains(license));

    internal static bool IsLicenseFile(string path) => path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    private static bool IsRelativePath(string path) => path.Split('/').All(segment =>
        segment.Length > 0 && segment is not ("." or "..") &&
        segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));

    internal static IEnumerable<(ThemeTokenTheme Variant, FontSlot Slot, ThemeFontReference Font)> Slots(ThemeTokenDocument? document)
    {
        if (document == null) yield break;
        foreach (var (variant, layer) in document.Variants)
        {
            if (layer.Typography?.Ui is { Source: "bundled" } ui) yield return (variant, FontSlot.Ui, ui);
            if (layer.Typography?.Reading is { Source: "bundled" } reading) yield return (variant, FontSlot.Reading, reading);
            if (layer.Typography?.Mono is { Source: "bundled" } mono) yield return (variant, FontSlot.Mono, mono);
        }
    }

    internal static string SlotPath(ThemeTokenDocument document, ThemeTokenTheme variant, FontSlot slot) =>
        (document.Variants.Count == 2 ? "variants." + variant + "." : "") + "type." + slot.ToString().ToLowerInvariant();

    internal static IEnumerable<ThemeFontFace> Faces(ThemeFontReference font)
    {
        yield return new(font.Asset!, font.License!);
        if (font.Faces != null)
            foreach (ThemeFontFace face in font.Faces) yield return face;
    }

    internal static void ValidatePack(ThemeTokenDocument document, IReadOnlyDictionary<string, byte[]> files, CancellationToken token)
    {
        var declarations = new Dictionary<string, (string Family, string License)>(StringComparer.Ordinal);
        var licenses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (variant, slot, font) in Slots(document))
        {
            string path = SlotPath(document, variant, slot);
            foreach (ThemeFontFace face in Faces(font))
            {
                token.ThrowIfCancellationRequested();
                if (!IsFontAsset(face.Asset)) throw Error(path, ThemeTokenDiagnosticCode.FontFormat);
                string name = face.Asset[5..];
                new ThemePackArchive.EntryPaths().Add(name, directory: false);
                var declaration = (font.Family!, face.License);
                if (declarations.TryGetValue(name, out var previous))
                {
                    if (declaration != previous) throw Error(path, ThemeTokenDiagnosticCode.FontFamily);
                    continue;
                }
                declarations.Add(name, declaration);
                if (licenses.Add(face.License))
                    ValidateLicense(face.License, path, license => files.GetValueOrDefault(license));
                if (IsProprietaryFamily(font.Family!)) throw Error(path, ThemeTokenDiagnosticCode.FontFamily);
                if (files.TryGetValue(name, out byte[]? bytes)) ValidateSfnt(bytes, name, font.Family!, path);
            }
        }
        foreach (string name in files.Keys)
            if (IsFontFile(name) && !declarations.ContainsKey(name))
                throw Error("type", ThemeTokenDiagnosticCode.FontLicense);
    }

    internal static void ValidateLicense(string? license, string path, Func<string, byte[]?> read)
    {
        if (!IsLicenseReference(license)) throw Error(path, ThemeTokenDiagnosticCode.FontLicense);
        if (!IsLicenseFile(license)) return;
        new ThemePackArchive.EntryPaths().Add(license, directory: false);
        ReadOnlySpan<byte> bytes = read(license);
        if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        bool hasText = false;
        while (!bytes.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(bytes, out Rune rune, out int consumed) != OperationStatus.Done)
                throw Error(path, ThemeTokenDiagnosticCode.FontLicense);
            hasText |= !Rune.IsWhiteSpace(rune);
            bytes = bytes[consumed..];
        }
        if (!hasText) throw Error(path, ThemeTokenDiagnosticCode.FontLicense);
    }

    internal static void ValidateSfnt(ReadOnlySpan<byte> bytes, string name, string family, string path)
    {
        ThemeFileException Bad() => Error(path, ThemeTokenDiagnosticCode.FontFormat);

        bool ttf = name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase);
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual(ttf ? "\0\x01\0\0"u8 : "OTTO"u8)
            || !ttf && !name.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)) throw Bad();
        int count = U16(bytes, 4);
        int directoryEnd = 12 + count * 16;
        if (count is < 5 or > 64 || directoryEnd > bytes.Length) throw Bad();

        var tables = new Dictionary<uint, (int Offset, int Length)>(count);
        for (int i = 12; i < directoryEnd; i += 16)
        {
            uint tag = U32(bytes, i);
            uint offset = U32(bytes, i + 8);
            uint size = U32(bytes, i + 12);
            if (offset < directoryEnd || offset > bytes.Length || (offset & 3) != 0 ||
                size > bytes.Length - offset || !tables.TryAdd(tag, ((int)offset, (int)size))) throw Bad();
        }
        int end = directoryEnd;
        foreach (var (offset, length) in tables.Values.Where(table => table.Length > 0).OrderBy(table => table.Offset))
        {
            if (offset < end) throw Bad();
            end = offset + length;
        }

        ReadOnlySpan<byte> head = Table(bytes, tables, "head"u8);
        ReadOnlySpan<byte> hhea = Table(bytes, tables, "hhea"u8);
        ReadOnlySpan<byte> maxp = Table(bytes, tables, "maxp"u8);
        ReadOnlySpan<byte> hmtx = Table(bytes, tables, "hmtx"u8);
        if (head.Length < 54 || U32(head, 12) != 0x5F0F3CF5 || U16(head, 18) is < 16 or > 16384 ||
            hhea.Length < 36 || maxp.Length < (ttf ? 32 : 6) ||
            U32(maxp, 0) != (ttf ? 0x00010000u : 0x00005000u)) throw Bad();
        int glyphCount = U16(maxp, 4);
        int metricsCount = U16(hhea, 34);
        if (metricsCount == 0 || metricsCount > glyphCount || hmtx.Length < metricsCount * 4 + (glyphCount - metricsCount) * 2)
            throw Bad();
        if (ttf)
        {
            ReadOnlySpan<byte> glyf = Table(bytes, tables, "glyf"u8);
            ReadOnlySpan<byte> loca = Table(bytes, tables, "loca"u8);
            int format = U16(head, 50);
            int stride = format == 0 ? 2 : 4;
            if (glyf.IsEmpty || format > 1 || loca.Length != (glyphCount + 1) * stride) throw Bad();
            uint previous = 0;
            for (int i = 0; i < loca.Length; i += stride)
            {
                uint offset = format == 0 ? (uint)U16(loca, i) * 2 : U32(loca, i);
                if (offset < previous || offset > glyf.Length) throw Bad();
                previous = offset;
            }
        }
        else
        {
            ReadOnlySpan<byte> cff = Table(bytes, tables, "CFF "u8);
            ReadOnlySpan<byte> cff2 = Table(bytes, tables, "CFF2"u8);
            if (cff.IsEmpty == cff2.IsEmpty || !(cff.IsEmpty ? ValidCff(cff2, cff2: true) : ValidCff(cff, cff2: false)))
                throw Bad();
        }

        if (!ValidCmap(Table(bytes, tables, "cmap"u8))) throw Bad();
        ValidateNames(Table(bytes, tables, "name"u8), family, path);
    }

    private static bool ValidCmap(ReadOnlySpan<byte> cmap)
    {
        if (cmap.Length < 4 || U16(cmap, 0) != 0) return false;
        int count = U16(cmap, 2);
        int indexEnd = 4 + count * 8;
        if (count is 0 or > 256 || cmap.Length < indexEnd) return false;
        bool unicode = false;
        for (int i = 4; i < indexEnd; i += 8)
        {
            uint offset = U32(cmap, i + 4);
            if (offset < indexEnd || offset > cmap.Length - 4) return false;
            ReadOnlySpan<byte> subtable = cmap[(int)offset..];
            int format = U16(subtable, 0);
            (int minimum, int lengthOffset, bool wide) = format switch
            {
                0 => (262, 2, false), 2 => (518, 2, false), 4 => (16, 2, false), 6 => (10, 2, false),
                8 => (8208, 4, true), 10 => (20, 4, true), 12 or 13 => (16, 4, true), 14 => (10, 2, true),
                _ => (0, 0, false)
            };
            if (minimum == 0 || subtable.Length < minimum) return false;
            uint length = wide ? U32(subtable, lengthOffset) : (uint)U16(subtable, lengthOffset);
            if (length < minimum || length > subtable.Length) return false;
            int segmentCountTwice = format == 4 ? U16(subtable, 6) : 0;
            long recordsEnd = format switch
            {
                4 when segmentCountTwice > 0 && segmentCountTwice % 2 == 0 => 16 + 4 * segmentCountTwice,
                4 => long.MaxValue,
                6 => 10 + 2 * U16(subtable, 8),
                8 => 8208 + 12L * U32(subtable, 8204),
                10 => 20 + 2L * U32(subtable, 16),
                12 or 13 => 16 + 12L * U32(subtable, 12),
                14 => 10 + 11L * U32(subtable, 6),
                _ => minimum
            };
            if (recordsEnd > length) return false;
            int platform = U16(cmap, i);
            int encoding = U16(cmap, i + 2);
            unicode |= format != 14 && (platform == 0 || platform == 3 && encoding is 1 or 10);
        }
        return unicode;
    }

    private static bool ValidCff(ReadOnlySpan<byte> cff, bool cff2)
    {
        int headerSize = cff2 ? 5 : 4;
        if (cff.Length < headerSize || cff[0] != (cff2 ? 2 : 1) || cff[2] < headerSize) return false;
        int next = cff[2];
        if (cff2)
        {
            next += U16(cff, 3); // The top dictionary precedes the global subroutine INDEX.
            return SkipIndex(cff, ref next, wideCount: true);
        }

        if (cff[3] is < 1 or > 4) return false;
        // A standalone OpenType face has one name and one top dictionary.
        return SkipIndex(cff, ref next, wideCount: false, one: true)
            && SkipIndex(cff, ref next, wideCount: false, one: true)
            && SkipIndex(cff, ref next, wideCount: false)
            && SkipIndex(cff, ref next, wideCount: false);
    }

    private static bool SkipIndex(ReadOnlySpan<byte> cff, ref int next, bool wideCount, bool one = false)
    {
        int countBytes = wideCount ? 4 : 2;
        if (next > cff.Length - countBytes) return false;
        uint count = wideCount ? U32(cff, next) : (uint)U16(cff, next);
        next += countBytes;
        if (one && count != 1) return false;
        if (count == 0) return true;
        if (next == cff.Length) return false;
        int width = cff[next++];
        long offsetEnd = next + (count + 1L) * width;
        if (width is < 1 or > 4 || offsetEnd > cff.Length) return false;
        int dataStart = (int)offsetEnd;
        uint previous = 1;
        for (int i = next; i < dataStart; i += width)
        {
            uint offset = 0;
            for (int j = 0; j < width; j++) offset = (offset << 8) | cff[i + j];
            if (offset < previous || (i == next && offset != 1) || offset - 1 > cff.Length - dataStart)
                return false;
            previous = offset;
        }
        next = dataStart + (int)(previous - 1);
        return true;
    }

    private static void ValidateNames(ReadOnlySpan<byte> names, string family, string path)
    {
        ThemeFileException Bad() => Error(path, ThemeTokenDiagnosticCode.FontFormat);
        if (names.Length < 6 || U16(names, 0) > 1) throw Bad();
        int count = U16(names, 2), store = U16(names, 4), recordsEnd = 6 + count * 12;
        if (count is 0 or > 1024 || store < recordsEnd || store > names.Length) throw Bad();
        if (U16(names, 0) == 1)
        {
            if (store - recordsEnd < 2) throw Bad();
            int tags = U16(names, recordsEnd);
            if (2 + tags * 4 > store - recordsEnd) throw Bad();
            for (int i = recordsEnd + 2; i < recordsEnd + 2 + tags * 4; i += 4)
                if (U16(names, i) + U16(names, i + 2) > names.Length - store) throw Bad();
        }

        bool match = false;
        for (int i = 6; i < recordsEnd; i += 12)
        {
            int length = U16(names, i + 8), offset = U16(names, i + 10);
            if (offset + length > names.Length - store) throw Bad();
            int id = U16(names, i + 6), platform = U16(names, i);
            if (id is not (1 or 16) || length == 0) continue;
            ReadOnlySpan<byte> raw = names.Slice(store + offset, length);
            string? value = null;
            try
            {
                if (platform is 0 or 3) value = Utf16Be.GetString(raw);
                else if (platform == 1 && U16(names, i + 2) == 0 && Ascii.IsValid(raw)) value = Encoding.ASCII.GetString(raw);
            }
            catch (DecoderFallbackException) { throw Bad(); }
            if (value == null) continue;
            if (IsProprietaryFamily(value)) throw Error(path, ThemeTokenDiagnosticCode.FontFamily);
            match |= string.Equals(value, family, StringComparison.OrdinalIgnoreCase);
        }

        if (!match || IsProprietaryFamily(family)) throw Error(path, ThemeTokenDiagnosticCode.FontFamily);
    }

    internal static bool IsProprietaryFamily(string name)
    {
        string family = FamilyIdentifier(name);
        return ProprietaryFamilies.Concat(ProprietaryFallbackFamilies)
            .Any(prefix => family.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static string FamilyIdentifier(string name) => string.Concat(name.Where(char.IsLetterOrDigit));

    internal static ThemeFileException Error(string path, ThemeTokenDiagnosticCode code) =>
        new(ThemeFileError.Invalid, new(ThemeTokenDiagnosticSeverity.Error, path, code, code.ToString()));

    private static ReadOnlySpan<byte> Table(ReadOnlySpan<byte> bytes, Dictionary<uint, (int Offset, int Length)> tables,
        ReadOnlySpan<byte> tag) => tables.TryGetValue(U32(tag, 0), out var table)
            ? bytes.Slice(table.Offset, table.Length) : default;

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
    private static int U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
}
