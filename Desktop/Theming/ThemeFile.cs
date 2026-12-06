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

internal enum ThemeFileError { Invalid, UnsupportedVersion, TooLarge }

internal sealed class ThemeFileException(ThemeFileError reason, ThemeTokenDiagnostic? diagnostic = null) : Exception(reason.ToString())
{
    internal ThemeFileError Reason { get; } = reason;
    internal ThemeTokenDiagnostic? Diagnostic { get; } = diagnostic;
}

// Detached data for review. The library assigns a local identity only when the user confirms the import.
internal sealed record ThemeFileData(string Name, ThemeTokenTheme BaseTheme, ThemeColorOverrides Overrides)
{
    internal ThemeTokenDocument? Document { get; init; }
    internal ThemePack? Pack { get; init; }
    internal IReadOnlyList<ThemeTokenDiagnostic> Diagnostics { get; init; } = [];
    internal ThemeImportOrigin? Origin { get; init; }
    internal bool AdjustedForContrast { get; init; }
}

internal static class ThemeFile
{
    internal const int MaximumBytes = 32 * 1024;
    private const string Format = DesignTokenContract.FormatName;
    private const int Version = DesignTokenContract.FormatVersionV1;

    internal static Task<ThemeFileData> ReadAsync(Stream source, CancellationToken cancellationToken = default) =>
        ReadAsync(source, fileName: null, cancellationToken);

    internal static async Task<ThemeFileData> ReadAsync(Stream source, string? fileName, CancellationToken cancellationToken = default,
        int manifestLimitKiB = DesignTokenBounds.ThemeFileLimitKiBDefault, int tokenLimit = DesignTokenBounds.ThemeTokenMaxEntriesDefault)
    {
        // Read one byte past the limit so the same bound applies to portal and other non-seekable streams.
        string? extension = Path.GetExtension(fileName)?.ToLowerInvariant();
        bool external = extension is ".colors" or ".yaml" or ".yml";
        int manifestBytes = Math.Clamp(manifestLimitKiB, DesignTokenBounds.ThemeFileLimitKiBMinimum, DesignTokenBounds.ThemeFileLimitKiBMaximum) * 1024;
        int firstLimit = external ? MaximumBytes : Math.Min(MaximumBytes, manifestBytes);
        var buffer = new byte[firstLimit + 1];
        int length = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false);
        Meter(source, length);
        if (!external && length == buffer.Length && MaximumBytes != manifestBytes)
        {
            int limit = ReadVersionPrefix(buffer) switch
            {
                Version => MaximumBytes,
                DesignTokenContract.FormatVersionV2 => manifestBytes,
                _ => Math.Max(MaximumBytes, manifestBytes),
            };
            if (limit > firstLimit)
            {
                Array.Resize(ref buffer, limit + 1);
                int extra = await source.ReadAtLeastAsync(buffer.AsMemory(length), buffer.Length - length,
                    throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                Meter(source, extra);
                length += extra;
            }
        }
        if (length == buffer.Length) throw new ThemeFileException(ThemeFileError.TooLarge);
        cancellationToken.ThrowIfCancellationRequested();
        return extension switch
        {
            ".colors" => ExternalThemeFile.ReadKde(buffer.AsSpan(0, length), fileName!),
            ".yaml" or ".yml" => ExternalThemeFile.ReadBase16(buffer.AsSpan(0, length)),
            _ => Parse(buffer.AsMemory(0, length), manifestBytes, tokenLimit)
        };
    }

    private static void Meter(Stream source, int bytes)
    {
        if (bytes > 0 && source is FileStream)
            Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes);
    }

    private static int? ReadVersionPrefix(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith("\uFEFF"u8)) prefix = prefix[3..];
        var reader = new Utf8JsonReader(prefix, isFinalBlock: false, state: default);
        try
        {
            while (reader.Read())
                if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("version"u8))
                    return reader.Read() && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int version)
                        ? version : null;
        }
        catch (JsonException) { }
        return null;
    }

    internal static byte[] Serialize(UserTheme theme)
    {
        if (theme.Document is { } document) return ThemeTokenDocumentFile.SerializeV2(document);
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

    internal static ThemeFileData Parse(ReadOnlyMemory<byte> bytes,
        int manifestBytes = DesignTokenBounds.ThemeFileLimitKiBDefault * 1024, int tokenLimit = DesignTokenBounds.ThemeTokenMaxEntriesDefault)
    {
        ThemeTokenParseResult result = ThemeTokenDocumentFile.Parse(bytes, tokenLimit, manifestBytes);
        if (!result.Success || result.Document is not { } document)
        {
            ThemeTokenDiagnostic? error = result.Errors.FirstOrDefault();
            throw new ThemeFileException(error?.Code switch
            {
                ThemeTokenDiagnosticCode.UnsupportedFormatVersion or ThemeTokenDiagnosticCode.UnsupportedTokenCatalogVersion => ThemeFileError.UnsupportedVersion,
                ThemeTokenDiagnosticCode.TooLarge or ThemeTokenDiagnosticCode.TooManyEntries => ThemeFileError.TooLarge,
                _ => ThemeFileError.Invalid
            }, error);
        }

        return new ThemeFileData(document.Meta.Name, document.DefaultBase, ThemeTokenResolver.ColorOverrides(document))
        {
            Document = document.SourceFormatVersion == DesignTokenContract.FormatVersionV2 ? document : null,
            Diagnostics = result.Diagnostics.Count == 0 ? [] : result.Diagnostics
        };
    }

    internal static ThemeFileData ParseV1(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaximumBytes) throw new ThemeFileException(ThemeFileError.TooLarge);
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
