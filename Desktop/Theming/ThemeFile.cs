using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;

namespace MeowChan.Desktop.Theming;

internal enum ThemeFileError { Invalid, UnsupportedVersion, TooLarge, SchemeChoiceRequired, GtkResources }

internal sealed class ThemeFileException(ThemeFileError reason) : Exception(reason.ToString())
{
    internal ThemeFileError Reason { get; } = reason;
}

// Detached data for review. The library assigns a local identity only when the user confirms the import.
internal sealed record ThemeFileData(string Name, ThemeTokenTheme BaseTheme, ThemeColorOverrides Overrides)
{
    internal ThemeImportOrigin? Origin { get; init; }
    internal bool AdjustedForContrast { get; init; }
    internal ThemeImportReport? ImportReport { get; init; }
}

internal static class ThemeFile
{
    internal const int MaximumBytes = 32 * 1024;
    private const string Format = "meowchan-theme";
    private const int Version = 1;

    internal static Task<ThemeFileData> ReadAsync(Stream source, CancellationToken cancellationToken = default) =>
        ReadAsync(source, fileName: null, cancellationToken);

    /// <summary>
    /// Reads a theme file. MeowChan's own <c>.theme.json</c>, KDE <c>.colors</c> and Base16/Base24 <c>.yaml</c> keep the fixed
    /// <see cref="MaximumBytes"/>; a foreign JSON file (VS Code, Windows Terminal) may be as large as <paramref name="foreignLimitKiB"/>
    /// (the "foreign theme file" setting). A file with several color schemes asks <paramref name="selectScheme"/>.
    /// </summary>
    internal static async Task<ThemeFileData> ReadAsync(Stream source, string? fileName, CancellationToken cancellationToken = default,
        int foreignLimitKiB = Config.ForeignThemeFileKiBDefault, ThemeSchemeSelector? selectScheme = null, int gtkCssLimitKiB = GtkCssColorExtractor.DefaultKiB)
    {
        string? extension = Path.GetExtension(fileName)?.ToLowerInvariant();
        if (extension == ".css")
            return await GtkCssColorExtractor.ReadManualAsync(source, fileName, gtkCssLimitKiB, cancellationToken).ConfigureAwait(false);

        bool fixedFormat = extension is ".colors" or ".yaml" or ".yml";
        int foreignLimit = Math.Max(MaximumBytes,
            Math.Clamp(foreignLimitKiB, Config.ForeignThemeFileKiBMinimum, Config.ForeignThemeFileKiBMaximum) * 1024);
        // Read one byte past the fixed bound first so the same bound applies to portal and other non-seekable streams.
        var buffer = new byte[MaximumBytes + 1];
        int length = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false);
        if (length > MaximumBytes)
        {
            // Only a foreign JSON document may be larger. MeowChan's own format (it names itself near the start) stays at the fixed bound.
            if (fixedFormat || StartsAsNativeTheme(buffer))
            {
                Meter(source, length);
                throw new ThemeFileException(ThemeFileError.TooLarge);
            }
            Array.Resize(ref buffer, foreignLimit + 1);
            length += await source.ReadAtLeastAsync(buffer.AsMemory(length), buffer.Length - length, throwOnEndOfStream: false, cancellationToken)
                .ConfigureAwait(false);
            if (length > foreignLimit)
            {
                Meter(source, length);
                throw new ThemeFileException(ThemeFileError.TooLarge);
            }
        }
        Meter(source, length);
        cancellationToken.ThrowIfCancellationRequested();
        switch (extension)
        {
            case ".colors":
                return ExternalThemeFile.ReadKde(buffer.AsSpan(0, length), fileName!);
            case ".yaml" or ".yml":
                return ExternalThemeFile.ReadBase16(buffer.AsSpan(0, length));
        }

        // The content decides, not the name: a document with a "format" member is MeowChan's own strict format and keeps its 32 KiB bound.
        ThemeFileData? foreign = await ExternalJsonThemes.ReadAsync(buffer.AsMemory(0, length), fileName, selectScheme, cancellationToken)
            .ConfigureAwait(false);
        if (foreign != null) return foreign;
        if (length > MaximumBytes) throw new ThemeFileException(ThemeFileError.TooLarge);
        return Parse(buffer.AsMemory(0, length));
    }

    private static void Meter(Stream source, int bytes)
    {
        if (bytes > 0 && source is FileStream)
            Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes);
    }

    // True when the top-level object of the (possibly cut off) document has a "format" member, as MeowChan's own files do.
    private static bool StartsAsNativeTheme(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith("\uFEFF"u8)) prefix = prefix[3..];
        var reader = new Utf8JsonReader(prefix, isFinalBlock: false, new JsonReaderState(new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = ExternalJsonThemes.MaximumDepth
        }));
        try
        {
            while (reader.Read())
                if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1 && reader.ValueTextEquals("format"u8))
                    return true;
        }
        catch (JsonException) { }
        return false;
    }

    internal static byte[] Serialize(UserTheme theme)
    {
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("format", Format);
        writer.WriteNumber("version", Version);
        writer.WriteString("name", theme.Name);
        writer.WriteString("base", theme.BaseTheme == ThemeTokenTheme.Light ? ThemeColorOverrides.LightKey : ThemeColorOverrides.DarkKey);
        writer.WriteStartObject("seeds");
        foreach (var (seed, hex) in theme.Overrides.For(theme.BaseTheme).OrderBy(pair => pair.Key, StringComparer.Ordinal))
            writer.WriteString(seed, hex);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        return output.WrittenSpan.ToArray();
    }

    private static ThemeFileData Parse(ReadOnlyMemory<byte> bytes)
    {
        // Accept a UTF-8 BOM from editors, while applying the size limit to the complete file.
        if (bytes.Span.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new ThemeFileException(ThemeFileError.Invalid);

            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
                if (!fields.TryAdd(property.Name, property.Value)) throw new ThemeFileException(ThemeFileError.Invalid);

            if (StringField(fields, "format") != Format
                || !fields.TryGetValue("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out int versionNumber))
                throw new ThemeFileException(ThemeFileError.Invalid);
            if (versionNumber != Version) throw new ThemeFileException(ThemeFileError.UnsupportedVersion);
            if (fields.Count != 5 || !UserThemeLibrary.TryNormalizeName(StringField(fields, "name"), out string name)
                || !fields.TryGetValue("seeds", out JsonElement seeds) || seeds.ValueKind != JsonValueKind.Object)
                throw new ThemeFileException(ThemeFileError.Invalid);

            ThemeTokenTheme baseTheme = StringField(fields, "base") switch
            {
                ThemeColorOverrides.LightKey => ThemeTokenTheme.Light,
                ThemeColorOverrides.DarkKey => ThemeTokenTheme.Dark,
                _ => throw new ThemeFileException(ThemeFileError.Invalid)
            };

            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (JsonProperty seed in seeds.EnumerateObject())
            {
                string key = seed.Name;
                if (!ThemeTokens.Seeds.Contains(key) || seed.Value.ValueKind != JsonValueKind.String
                    || !ThemeColorOverrides.TryNormalizeOpaqueHex(seed.Value.GetString(), out string hex)
                    || !values.TryAdd(key, hex))
                    throw new ThemeFileException(ThemeFileError.Invalid);
            }
            ThemeColorOverrides overrides = baseTheme == ThemeTokenTheme.Light
                ? ThemeColorOverrides.Create(values, null)
                : ThemeColorOverrides.Create(null, values);
            return new ThemeFileData(name, baseTheme, overrides);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // JSON decoding can fail while reading a property or string, after document construction.
            throw new ThemeFileException(ThemeFileError.Invalid);
        }
    }

    private static string? StringField(Dictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
