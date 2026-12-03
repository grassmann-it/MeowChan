using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.FolderSources;
using MeowChan.Import;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

internal sealed record ProfilePartFormat(int Version, string MinimumReader, string MinimumWriter);

internal sealed record ProfileManifest(int Version, Guid ProfileId, Guid Generation, string State,
    Dictionary<string, ProfilePartFormat> Parts, string[] ExternalMediaRoots)
{
    internal const string FileName = "profile.json";
    internal const string Preparing = "preparing";
    internal const string Ready = "ready";
    private const string Legacy = "1.1.3";
    private const string Current = "1.2.0";
    private const int ManifestVersion = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false };

    private static readonly Dictionary<string, (int Minimum, int Maximum, int LegacyMaximum)> Formats =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["settings.json"] = (1, 1, 1),
            [ProfileInstanceIdentity.FileName] = (1, 1, 1),
            [BooruTabDocument.FileName] = (1, BooruTabDocument.Version, 1),
            [BooruCatalogStore.FileName] = (1, 2, 1),
            [BooruContentProfileStore.FileName] = (1, BooruContentProfileStore.SchemaVersion, 0),
            ["archive.db"] = (1, ArchiveSql.SchemaVersion, 13),
            [FolderSourceCatalog.FileName] = (1, 1, 1),
            ["work-state.sqlite"] = (0, 1, 1),
            ["work-state.before-prune.sqlite"] = (0, 1, 1),
            ["saved_urls.json"] = (1, 1, 1),
            ["private-tags.json"] = (1, 4, 3),
            ["tag-queue.json"] = (1, TagQueueStore.MaximumReadableVersion, 3),
            ["tag-suggestions.json"] = (1, 2, 2),
            ["post-bookmarks.json"] = (1, 4, 2),
            ["post-filters.json"] = (1, 1, 1),
            ["reader-groups.json"] = (1, 1, 1),
            ["archive-searches.json"] = (1, 1, 1),
            ["media_rules.json"] = (1, 1, 1),
            [ManualImportCatalogStore.FileName] = (1, ManualImportCatalogStore.CurrentVersion, 1),
            ["export-history.json"] = (1, 1, 1),
            ["collection-export-history.json"] = (1, 1, 1),
        };

    internal static ProfileManifest New(Guid id, string state, Dictionary<string, ProfilePartFormat> parts,
        string[] externalMediaRoots) => new(ManifestVersion, id, Guid.NewGuid(), state, parts, externalMediaRoots);

    internal static ProfileManifest? Read(string directory)
    {
        string? contents = RegularProfileFile.ReadBoundedText(Path.Combine(directory, FileName), 1024 * 1024);
        if (contents is null) return null;
        ProfileManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<ProfileManifest>(contents, Json); }
        catch (JsonException error) { throw new InvalidDataException("The profile manifest is damaged.", error); }
        if (manifest is null || manifest.Version != ManifestVersion || manifest.ProfileId == Guid.Empty
            || manifest.Generation == Guid.Empty || manifest.State is not (Preparing or Ready)
            || manifest.Parts is null || manifest.ExternalMediaRoots is null
            || manifest.ExternalMediaRoots.Any(root => root is null || !Path.IsPathFullyQualified(root)))
            throw new InvalidDataException("The profile manifest has an unsupported format.");
        foreach ((string name, ProfilePartFormat format) in manifest.Parts)
        {
            if (format is null || !TryLimits(name, out var limits)
                || format.Version < limits.Minimum || format.Version > limits.Maximum
                || !Supports(format.MinimumReader) || !Supports(format.MinimumWriter))
                throw new InvalidDataException($"The profile requires a newer reader or writer for '{name}'.");
        }
        return manifest;
    }

    internal void Write(string directory) =>
        ProfileSnapshot.PublishJson(Path.Combine(directory, FileName), this, Json);

    internal static Dictionary<string, ProfilePartFormat> Inspect(string directory, CancellationToken cancellationToken = default)
    {
        Dictionary<string, ProfilePartFormat> parts = new(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            if (!TryLimits(name, out var limits)) continue;
            int? version;
            try { version = Database(name) ? InspectDatabase(path) : InspectDocument(path, name, cancellationToken); }
            catch (SqliteException) when (name.Equals(FolderSourceCatalog.FileName, StringComparison.OrdinalIgnoreCase)) { continue; }
            // A malformed file has no declared format. The existing owner on the
            // working copy still decides whether its backup or recovery is usable.
            if (version is null) continue;
            if (version < limits.Minimum || version > limits.Maximum)
                throw new InvalidDataException($"The profile file '{name}' uses unsupported format {version}.");
            string minimum = version <= limits.LegacyMaximum ? Legacy : Current;
            parts.Add(name, new(version.Value, minimum, minimum));
        }
        return parts;
    }

    private static bool Supports(string minimum) =>
        System.Version.TryParse(minimum, out Version? requirement) && requirement <= new Version(1, 2, 0);

    private static bool TryLimits(string name, out (int Minimum, int Maximum, int LegacyMaximum) limits)
    {
        string primary = name.EndsWith(".bak", StringComparison.Ordinal) ? name[..^4] : name;
        return Formats.TryGetValue(primary, out limits);
    }

    private static bool Database(string name) =>
        name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase);

    private static int? InspectDocument(string path, string name, CancellationToken cancellationToken)
    {
        string primary = name.EndsWith(".bak", StringComparison.Ordinal) ? name[..^4] : name;
        bool optionalTabs = primary.Equals(BooruTabDocument.FileName, StringComparison.OrdinalIgnoreCase);
        try
        {
            using FileStream stream = RegularProfileFile.OpenRead(path);
            if (primary.Equals(BooruCatalogStore.FileName, StringComparison.OrdinalIgnoreCase))
            {
                using var bounded = new ProfileBooruCatalogReadStream(stream);
                return InspectBooruCatalog(bounded, path, cancellationToken);
            }
            bool detectEncoding = primary is "settings.json" or "saved_urls.json";
            bool readUtf8Bom = primary.ToLowerInvariant() is ("private-tags.json" or "local-imports.json" or "booru-search-tabs.json")
                && HasUtf8Bom(stream);
            using StreamReader reader = new(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: detectEncoding);
            using JsonDocument contents = detectEncoding || readUtf8Bom
                ? JsonDocument.Parse(reader.ReadToEnd()) : JsonDocument.Parse(stream);
            JsonElement root = contents.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            int? result = null;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!property.Name.Equals("version", StringComparison.OrdinalIgnoreCase)
                    && !property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase)) continue;
                if (result is not null || property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out int value))
                    throw new InvalidDataException($"The profile file '{Path.GetFileName(path)}' has an invalid format marker.");
                result = value;
            }
            return result;
        }
        catch (JsonException) { return null; }
        catch (Exception error) when (optionalTabs && error is IOException or UnauthorizedAccessException
            && error is not ProfileLinkedEntryException)
        {
            // An unreadable optional tab cache must not make an otherwise readable archive unreachable.
            return null;
        }
    }

    internal static bool HasUtf8Bom(FileStream stream)
    {
        Span<byte> prefix = stackalloc byte[3];
        int count = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        return prefix[..count].SequenceEqual(System.Text.Encoding.UTF8.Preamble);
    }

    private static int? InspectBooruCatalog(Stream stream, string path, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            JsonReaderState state = default;
            int buffered = 0;
            int? version = null;
            bool first = true;
            bool hasUtf8Bom = false;
            bool marker = false;
            bool invalidMarker = false;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Span<byte> free = buffer.AsSpan(buffered);
                bool final;
                if (free.IsEmpty)
                {
                    // A token can span the entire byte budget. Check EOF before parsing it as final.
                    final = stream.ReadByte() == -1;
                }
                else
                {
                    int read = stream.ReadAtLeast(free, free.Length, throwOnEndOfStream: false);
                    final = read < free.Length;
                    buffered += read;
                }
                ReadOnlySpan<byte> data = buffer.AsSpan(0, buffered);
                if (first && data.StartsWith(Encoding.UTF8.Preamble))
                {
                    hasUtf8Bom = true;
                    data = data[Encoding.UTF8.Preamble.Length..];
                }
                first = false;
                Utf8JsonReader reader = new(data, final, state);
                while (reader.Read())
                {
                    if (marker)
                    {
                        if (version is not null || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out int value))
                            invalidMarker = true;
                        else
                            version = value;
                        marker = false;
                    }
                    else if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
                        marker = IsFormatMarker(ref reader, hasUtf8Bom);
                }
                if (final) break;
                state = reader.CurrentState;
                ReadOnlySpan<byte> remainder = data[(int)reader.BytesConsumed..];
                buffered = remainder.Length;
                if (buffered == buffer.Length && buffer.Length < BooruCatalogStore.MaximumDocumentBytes)
                {
                    byte[] larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                    remainder.CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }
                else
                    remainder.CopyTo(buffer);
            }

            // Judge markers only after valid JSON, as with the other profile documents.
            if (invalidMarker)
                throw new InvalidDataException($"The profile file '{Path.GetFileName(path)}' has an invalid format marker.");
            return version;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or DecoderFallbackException)
        {
            return null;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static bool IsFormatMarker(ref Utf8JsonReader reader, bool hasUtf8Bom)
    {
        try
        {
            string name = reader.GetString()!;
            return name.Equals("version", StringComparison.OrdinalIgnoreCase)
                || name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException error) when (hasUtf8Bom && error.InnerException is DecoderFallbackException)
        {
            // StreamReader replaced invalid UTF-8 in BOM documents. Such names cannot match a format marker.
            return false;
        }
    }

    private static int InspectDatabase(string path)
    {
        // This is used on verified copies for upgrades. Read-only access also
        // lets the current profile reject a newer database before its owner opens.
        using (RegularProfileFile.OpenRead(path)) { }
        using SqliteConnection connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        return checked((int)(long)command.ExecuteScalar()!);
    }
}

// The caller owns the validated file handle. Count bytes even if the file grows after opening.
internal sealed class ProfileBooruCatalogReadStream : Stream
{
    private readonly FileStream _file;
    private int _remaining = BooruCatalogStore.MaximumDocumentBytes;

    internal ProfileBooruCatalogReadStream(FileStream file)
    {
        CheckLength(file.Length);
        _file = file;
    }

    internal static void CheckLength(long length)
    {
        if (length > BooruCatalogStore.MaximumDocumentBytes)
            throw new InvalidDataException("The Booru catalog exceeds its bounded size.");
    }

    public override int Read(Span<byte> buffer)
    {
        int read = _file.Read(buffer[..Math.Min(buffer.Length, _remaining + 1)]);
        CheckLength(BooruCatalogStore.MaximumDocumentBytes - _remaining + (long)read);
        _remaining -= read;
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
