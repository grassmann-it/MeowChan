using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Transfer;

namespace MeowChan.Desktop.Theming;

/// <summary>A validated, detached package. Its file paths are also the paths in the installed staging layout.</summary>
internal sealed record ThemePack(ThemeFileData Theme, IReadOnlyDictionary<string, byte[]> Files)
{
    internal bool HasReferencedAssets => Theme.Document is { } document && ThemePackArchive.AssetPaths(document).Any();
}

internal static class ThemePackArchive
{
    internal const string Extension = ".meowpack";
    internal const string Manifest = "manifest.json";
    internal const string Theme = "theme.json";
    private const int MaximumEntries = 1024;
    private const int MaximumZipOverhead = 1024 * 1024;
    private const int MaximumRatio = 20;
    private const string Format = "meowchan-theme-pack";
    private static ReadOnlySpan<byte> ManifestBytes => """{"format":"meowchan-theme-pack","version":1}"""u8;

    internal static bool IsPack(string name) => name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    internal static async Task<ThemePack> ReadAsync(Stream source, string fileName, ThemePackageLimits limits,
        CancellationToken cancellationToken = default)
    {
        if (!IsPack(fileName)) throw Invalid();
        // Take one bounded snapshot. Portal streams need not be seekable, and local inputs can change.
        int ceiling = PackBytes(limits) + MaximumZipOverhead;
        long available = source.CanSeek ? source.Length - source.Position : 0;
        if (available > ceiling) throw TooLarge();
        using var snapshot = new MemoryStream((int)Math.Max(0, available));
        var buffer = new byte[64 * 1024];
        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, ceiling + 1 - (int)snapshot.Length)),
                cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (source is FileStream) RegularProfileFile.CountLocalDiskRead(read);
            if (snapshot.Length + read > ceiling) throw TooLarge();
            snapshot.Write(buffer, 0, read);
        }

        return ReadZip(snapshot.GetBuffer(), (int)snapshot.Length, limits, cancellationToken);
    }

    private static ThemePack ReadZip(byte[] bytes, int length, ThemePackageLimits limits, CancellationToken token)
    {
        List<ZipEntry> entries = ReadDirectory(bytes.AsSpan(0, length), token);
        var budget = new ThemePackageLimits.Budget(limits);
        foreach (ZipEntry entry in entries)
        {
            if (entry.Length > (long)entry.CompressedLength * MaximumRatio) throw Invalid();
            if (!entry.Directory) Admit(budget, limits, entry.Name, entry.Length);
        }

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        // Validate metadata and its references before expanding any assets.
        foreach (ZipEntry entry in entries.Where(entry => entry.Name is Manifest or Theme))
            files.Add(entry.Name, Expand(entry));
        ThemeFileData theme = ValidateLayout(files, limits, entries.Where(entry => !entry.Directory).Select(entry => entry.Name));
        foreach (ZipEntry entry in entries)
        {
            if (entry.Name is Manifest or Theme) continue;
            byte[] content = Expand(entry);
            if (!entry.Directory) files.Add(entry.Name, content);
        }
        ValidateIconPack(theme, files, limits, token);
        return new ThemePack(theme, files);

        byte[] Expand(ZipEntry entry)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var input = new MemoryStream(bytes, entry.Offset, entry.CompressedLength, writable: false);
                using var inflater = entry.Deflated ? new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true) : null;
                Stream decoded = (Stream?)inflater ?? input;
                var content = new byte[entry.Length];
                var crc = new TransferCrc32();
                int offset = 0;
                while (offset < content.Length)
                {
                    token.ThrowIfCancellationRequested();
                    Span<byte> chunk = content.AsSpan(offset, Math.Min(64 * 1024, content.Length - offset));
                    decoded.ReadExactly(chunk);
                    crc.Add(chunk);
                    offset += chunk.Length;
                }
                // Read the raw decoder through expanded EOF. ZipArchive's entry reader can stop at the size in the header.
                if (decoded.ReadByte() != -1 || input.Position != input.Length || crc.Value != entry.Crc) throw Invalid();
                return content;
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            {
                throw Invalid();
            }
        }
    }

    internal static byte[] Serialize(ThemeTokenDocument document, IReadOnlyDictionary<string, byte[]>? installedFiles,
        ThemePackageLimits limits, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var files = installedFiles == null
            ? new Dictionary<string, byte[]>(StringComparer.Ordinal)
            : new Dictionary<string, byte[]>(installedFiles, StringComparer.Ordinal);
        files[Manifest] = ManifestBytes.ToArray();
        files[Theme] = ThemeTokenDocumentFile.SerializeV2(document);
        ValidateFiles(files, limits);

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                // Store entries so even very compressible, legitimate assets satisfy the reader's 20:1 limit.
                ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                entry.ExternalAttributes = 0;
                using Stream target = entry.Open();
                target.Write(bytes);
            }
        }
        return output.ToArray();
    }

    internal static ThemeFileData ValidateFiles(IReadOnlyDictionary<string, byte[]> files, ThemePackageLimits limits)
    {
        if (files.Count > MaximumEntries) throw TooLarge();
        var paths = new EntryPaths();
        var budget = new ThemePackageLimits.Budget(limits);
        foreach (var (name, bytes) in files)
        {
            paths.Add(name, directory: false);
            Admit(budget, limits, name, bytes.Length);
        }
        ThemeFileData theme = ValidateLayout(files, limits, files.Keys);
        ValidateIconPack(theme, files, limits, CancellationToken.None);
        return theme;
    }

    private static void ValidateIconPack(ThemeFileData theme, IReadOnlyDictionary<string, byte[]> files,
        ThemePackageLimits limits, CancellationToken token)
    {
        _ = IconPack.Read(theme.Document?.Assets?.Icons, limits, (name, _) =>
            files.TryGetValue(name, out byte[]? bytes) ? bytes : throw Invalid(), token);
    }

    internal static void Admit(ThemePackageLimits.Budget budget, ThemePackageLimits limits, string name, long length)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".json" or ".png" or ".ttf" or ".otf" or ".txt" or ".md")) throw Invalid();
        if ((name is Manifest or Theme) && length > ManifestLimit(limits)) throw TooLarge();
        if (!budget.TryAdd(length, font: extension is ".ttf" or ".otf")) throw TooLarge();
    }

    private static ThemeFileData ValidateLayout(IReadOnlyDictionary<string, byte[]> files, ThemePackageLimits limits,
        IEnumerable<string> names)
    {
        if (!files.TryGetValue(Manifest, out byte[]? manifest) || !files.TryGetValue(Theme, out byte[]? theme)) throw Invalid();
        try
        {
            using JsonDocument json = JsonDocument.Parse(RegularProfileFile.Utf8JsonMemory(manifest),
                new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out JsonElement format)
                || format.ValueKind != JsonValueKind.String || format.GetString() != Format
                || !root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out int number) || root.EnumerateObject().Count() != 2) throw Invalid();
            if (number != 1) throw new ThemeFileException(ThemeFileError.UnsupportedVersion);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { throw Invalid(); }

        ThemeFileData parsed = ThemeFile.Parse(theme, ManifestLimit(limits), limits.TokenEntries);
        if (parsed.Document is not { } document) throw Invalid();
        if (string.IsNullOrWhiteSpace(document.Meta.License)
            || !UserThemeLibrary.IsPackLicense(document.Meta.License)) throw Invalid();
        var paths = names.ToHashSet(StringComparer.Ordinal);
        foreach (var (path, directoryAllowed) in AssetPaths(document))
        {
            if (path is Manifest or Theme || !paths.Contains(path) &&
                (!directoryAllowed || !paths.Any(name => name.StartsWith(path + "/", StringComparison.Ordinal)))) throw Invalid();
        }
        return parsed;
    }

    internal static IEnumerable<(string Path, bool DirectoryAllowed)> AssetPaths(ThemeTokenDocument document)
    {
        if (document.Assets?.Icons is { } icons && icons.StartsWith("pack:", StringComparison.Ordinal))
            yield return (icons[5..], true);
        if (document.Assets?.Mascot is { } mascot && mascot.StartsWith("pack:", StringComparison.Ordinal))
            yield return (mascot[5..], true);
        foreach (ThemeVariantLayer layer in document.Variants.Values)
        {
            if (layer.Typography?.Ui?.Asset is { } ui) yield return (ui[5..], false);
            if (layer.Typography?.Reading?.Asset is { } reading) yield return (reading[5..], false);
            if (layer.Typography?.Mono?.Asset is { } mono) yield return (mono[5..], false);
        }
    }

    internal static int PackBytes(ThemePackageLimits limits) =>
        Math.Clamp(limits.PackMiB, ThemePackageLimits.PackMinimum, ThemePackageLimits.PackMaximum) * 1024 * 1024;

    private static int ManifestLimit(ThemePackageLimits limits) => Math.Clamp(limits.ManifestKiB,
        DesignTokenBounds.ThemeFileLimitKiBMinimum, DesignTokenBounds.ThemeFileLimitKiBMaximum) * 1024;

    internal static ThemeFileException Invalid() => new(ThemeFileError.Invalid);
    internal static ThemeFileException TooLarge() => new(ThemeFileError.TooLarge);

    private sealed record ZipEntry(string Name, int LocalOffset, int Offset, int End, int CompressedLength,
        int Length, uint Crc, bool Deflated, bool Directory);

    private static List<ZipEntry> ReadDirectory(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        const int eocdLength = 22;
        int footer = bytes.Length - eocdLength;
        while (footer >= Math.Max(0, bytes.Length - eocdLength - ushort.MaxValue) &&
               (U32(bytes, footer) != 0x06054b50 || U16(bytes, footer + 20) != bytes.Length - footer - eocdLength))
            footer--;
        if (footer < Math.Max(0, bytes.Length - eocdLength - ushort.MaxValue) || U32(bytes, footer + 4) != 0)
            throw Invalid();

        int count = U16(bytes, footer + 10);
        if (count > MaximumEntries) throw TooLarge();
        uint directoryLength = U32(bytes, footer + 12), directoryOffset = U32(bytes, footer + 16);
        if (directoryLength > MaximumZipOverhead) throw TooLarge();
        if (count < 2 || U16(bytes, footer + 8) != count || directoryOffset + (long)directoryLength != footer)
            throw Invalid();

        var paths = new EntryPaths();
        var entries = new List<ZipEntry>(count);
        int cursor = (int)directoryOffset;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (footer - cursor < 46 || U32(bytes, cursor) != 0x02014b50) throw Invalid();
            int flags = U16(bytes, cursor + 8), method = U16(bytes, cursor + 10);
            uint crc = U32(bytes, cursor + 16), compressed = U32(bytes, cursor + 20), length = U32(bytes, cursor + 24);
            int nameLength = U16(bytes, cursor + 28), extra = U16(bytes, cursor + 30), comment = U16(bytes, cursor + 32);
            uint attributes = U32(bytes, cursor + 38), offset = U32(bytes, cursor + 42);
            if ((flags & ~0x80e) != 0 || method is not (0 or 8) || U16(bytes, cursor + 34) != 0
                || (method == 0 && compressed != length) || length > int.MaxValue || compressed > int.MaxValue
                || nameLength is 0 or > 201 || nameLength + extra + comment > footer - cursor - 46
                || offset + 30L + nameLength > directoryOffset) throw Invalid();
            ReadOnlySpan<byte> rawName = bytes.Slice(cursor + 46, nameLength);
            if (rawName.IndexOfAnyInRange((byte)128, byte.MaxValue) >= 0) throw Invalid();
            string name = Encoding.ASCII.GetString(rawName);
            bool directory = name.EndsWith('/');
            uint kind = (attributes >> 16) & 0xf000;
            if ((attributes & 0x400) != 0 || (kind != 0 && kind != (directory ? 0x4000u : 0x8000u))
                || (directory ? length != 0 : (attributes & 0x10) != 0)) throw Invalid();
            paths.Add(directory ? name[..^1] : name, directory);
            CheckExtra(bytes.Slice(cursor + 46 + nameLength, extra));

            int local = (int)offset;
            int localExtra = U16(bytes, local + 28);
            int data = local + 30 + nameLength + localExtra;
            if (U32(bytes, local) != 0x04034b50 || U16(bytes, local + 6) != flags || U16(bytes, local + 8) != method
                || U16(bytes, local + 26) != nameLength || data + (long)compressed > directoryOffset
                || !bytes.Slice(local + 30, nameLength).SequenceEqual(rawName)) throw Invalid();
            CheckExtra(bytes.Slice(local + 30 + nameLength, localExtra));
            int end = data + (int)compressed;
            if ((flags & 8) == 0)
            {
                if (U32(bytes, local + 14) != crc || U32(bytes, local + 18) != compressed || U32(bytes, local + 22) != length)
                    throw Invalid();
            }
            else
            {
                if (U32(bytes, local + 14) != 0 || U32(bytes, local + 18) != 0 || U32(bytes, local + 22) != 0
                    || directoryOffset - (long)end < 12) throw Invalid();
                if (U32(bytes, end) == 0x08074b50 && crc != 0x08074b50) end += 4;
                if (directoryOffset - (long)end < 12 || U32(bytes, end) != crc
                    || U32(bytes, end + 4) != compressed || U32(bytes, end + 8) != length) throw Invalid();
                end += 12;
            }
            entries.Add(new(name, local, data, end, (int)compressed, (int)length, crc, method == 8, directory));
            cursor += 46 + nameLength + extra + comment;
        }

        if (cursor != footer) throw Invalid();
        int boundary = 0;
        foreach (ZipEntry entry in entries.OrderBy(entry => entry.LocalOffset))
        {
            // No hidden local records, overlapping payloads, prefixes or gaps.
            if (entry.LocalOffset != boundary) throw Invalid();
            boundary = entry.End;
        }
        if (boundary != directoryOffset) throw Invalid();
        return entries;
    }

    private static void CheckExtra(ReadOnlySpan<byte> extra)
    {
        while (!extra.IsEmpty)
        {
            if (extra.Length < 4) throw Invalid();
            int kind = U16(extra, 0), length = U16(extra, 2);
            // Common timestamps / UID-GID metadata are ignored. Alternate names, link metadata and ZIP64 are excluded.
            if (kind is not (0x000a or 0x5455 or 0x7875) || length > extra.Length - 4) throw Invalid();
            extra = extra[(4 + length)..];
        }
    }

    private static int U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    internal sealed class EntryPaths
    {
        private readonly Dictionary<string, string> _directories = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(string name, bool directory)
        {
            if (_entries.Count >= MaximumEntries) throw TooLarge();
            if (name.Length is 0 or > 200 || !_entries.Add(name)) throw Invalid();
            int end = 0;
            foreach (string part in name.Split('/'))
            {
                if (part.Length == 0 || part.EndsWith('.') || part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
                    || IsDeviceName(part)) throw Invalid();
                end += part.Length;
                string prefix = name[..end];
                if (directory || end != name.Length)
                {
                    if (_files.Contains(prefix)) throw Invalid();
                    if (!_directories.TryAdd(prefix, prefix) && _directories[prefix] != prefix) throw Invalid();
                }
                else
                {
                    if (_directories.ContainsKey(prefix)) throw Invalid();
                    _files.Add(prefix);
                }
                end++;
            }
            if (_files.Count + _directories.Count > MaximumEntries) throw TooLarge();
        }

        private static bool IsDeviceName(string part)
        {
            string stem = part.Split('.', 2)[0].ToUpperInvariant();
            return stem is "CON" or "PRN" or "AUX" or "NUL" ||
                stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && char.IsAsciiDigit(stem[3]);
        }
    }
}
