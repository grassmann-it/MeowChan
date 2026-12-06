using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.FolderSources;
using MeowChan.Http;
using MeowChan.Storage;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>Reads configured media paths and restores relocated media from earlier upgrade snapshots.</summary>
internal sealed class ProfileMediaRelocation(Dictionary<string, string> paths, Dictionary<string, string> exactFiles)
{
    private const string OriginalOutputRoot = "originalOutputRoot";
    private const string OriginalOutputVolume = "originalOutputVolume";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly StringComparer PathComparer = ProfileSnapshot.PathComparer;
    private static readonly string[] Documents =
        ["settings.json", "saved_urls.json", "booru-catalog.json", "private-tags.json", MediaPersonStore.FileName, "local-imports.json", TagQueueStore.FileName];
    private static readonly string[] Suffixes = ["", ".bak"];
    private static readonly string[] DatabaseSidecars = ["-journal", "-wal", "-shm"];
    private static readonly string[] LeaseMetadata =
        [".meowchan-profile.lock", ".ochan-profile.lock", ".meowchan-profile.protocol", ProfileLease.DiscardMarkerName];
    private static readonly string[] WorkDatabases = ["work-state.sqlite", "work-state.before-prune.sqlite"];

    internal static void Apply(ProfileSnapshot snapshot, string snapshotDirectory, string staged, string target, ProfileCopyOperation operation,
        bool restoring = false)
    {
        var excludedLinks = snapshot.VerifyMediaExclusions();
        HashSet<string>? excludedReferences = snapshot.ExcludedMediaReferences?.Keys.ToHashSet(PathComparer);
        Dictionary<string, string> paths = new(PathComparer) { [snapshot.SourceDirectory] = target };
        Dictionary<string, string> exactFiles = new(PathComparer);
        string container = "upgrade-downloads";
        string candidate = Path.Combine(staged, container);
        if (Directory.Exists(candidate) || File.Exists(candidate))
            container += "-" + snapshot.Profile.Generation.ToString("N");
        ProfileExternalMedia[] media = snapshot.ManagedMedia ?? [];
        if (snapshot.ExternalMedia is { } external) paths.TryAdd(external.Root, external.Root);
        for (int index = 0; index < media.Length; index++)
        {
            string relative = Path.Combine(container, (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            string destination = Path.Combine(target, relative);
            if (media[index].SelectedNames is { } names)
            {
                foreach (string name in names)
                    exactFiles.Add(Path.Combine(media[index].Root, name), Path.Combine(destination, name));
            }
            else paths.Add(media[index].Root, destination);
            snapshot.CopyMedia(snapshotDirectory, index, Path.Combine(staged, relative), operation);
        }
        if (snapshot.MediaRootAliases is { } aliases)
            foreach ((string alias, string root) in aliases)
                if (!paths.TryGetValue(root, out string? destination) || !paths.TryAdd(alias, destination))
                    throw new InvalidDataException("The snapshot contains an invalid download-root alias.");
        HashSet<string> linkedRoots = media.Where(item => item.PhysicalRoot is not null).Select(item => item.Root).ToHashSet(PathComparer);
        if (snapshot.MediaRootAliases is { } recordedAliases) linkedRoots.UnionWith(recordedAliases.Keys);
        var relocation = new ProfileMediaRelocation(paths, exactFiles);
        HashSet<string>? capturedProfileDirectories = null;
        // Earlier captures used the process directory and skipped UTF-8 BOM media documents.
        bool legacyCapture = snapshot.MediaRelocationVersion == 0;
        VisitDocuments(staged, (name, fileName, document) =>
        {
            operation.Token.ThrowIfCancellationRequested();
            if (name == "settings.json")
            {
                string? root;
                if (snapshot.SettingsDownloadRoots is { } roots && snapshot.SettingsDownloadValues is { } values)
                {
                    bool hadValue = values.TryGetValue(fileName, out JsonNode? capturedValue);
                    bool hasValue = document.TryGetPropertyValue("DownloadPath", out JsonNode? copiedValue);
                    if (hadValue != hasValue || !JsonNode.DeepEquals(capturedValue, copiedValue))
                        throw new InvalidDataException($"DownloadPath in '{fileName}' changed during the profile snapshot.");
                    root = roots.GetValueOrDefault(fileName);
                }
                else
                {
                    // Captures with roots but without raw values also resolved paths against the process directory.
                    root = SettingsDownloadRoot(document, snapshot.LegacyDownloads ?? snapshot.ExternalMedia?.Root,
                        legacyCapture || snapshot.SettingsDownloadRoots is not null ? null : snapshot.SourceDirectory);
                }
                return root is not null && SetPath(document, "DownloadPath", relocation.Map(root));
            }
            bool changed = false;
            foreach (var (row, field) in PathFields(name, document))
            {
                operation.Token.ThrowIfCancellationRequested();
                if (ReadString(row[field]) is not { } path) continue;
                if (name == BooruCatalogStore.FileName && field == OriginalOutputRoot)
                {
                    changed |= RelocateOriginalOutput(row, path);
                    continue;
                }
                // Earlier snapshots may not have captured directories referenced only by their tagging queue.
                string mapped = relocation.Map(path, allowUncaptured: restoring && name == TagQueueStore.FileName,
                    requestedFile: name is "private-tags.json" or MediaPersonStore.FileName ? ReadString(row["RequestedFile"]) : null);
                // A skipped original remains absent at its relocated path. Never rebind to the legacy link target.
                if (name == BooruCatalogStore.FileName && field == "localPath" && ReadString(row["localAssetId"]) is not null
                    && !IsExcludedOriginal(path))
                {
                    string? relative = RelativeTo(target, mapped);
                    if (relative is null || !File.Exists(ProfileSnapshot.Child(staged, relative)))
                    {
                        InvalidDataException error = new($"The linked original '{path}' is missing from the profile snapshot.");
                        if (IncludesPath(linkedRoots, ProfileLease.NormalizeDirectory(path)))
                            throw new ProfileDownloadRootUnavailableException(path, error);
                        throw error;
                    }
                }
                changed |= SetPath(row, field, mapped);
            }
            return changed;
        }, readUtf8Bom: !legacyCapture);
        relocation.RewriteGalleryFileMetadata(staged, operation.Token);
        relocation.RewriteArchive(Path.Combine(staged, "archive.db"));
        foreach (string name in WorkDatabases) relocation.RewriteWork(Path.Combine(staged, name));

        bool RelocateOriginalOutput(JsonObject row, string path)
        {
            // Older snapshots can contain copies of linked external media. Their pending bindings are not profile-local.
            if (!Path.IsPathFullyQualified(path) || NormalizeRoot(path) is not { } full
                || RelativeTo(snapshot.SourceDirectory, full) is not { Length: > 0 } sourceRelative
                || IncludesPath(linkedRoots, full) || IncludesPath(excludedLinks, full)
                || relocation.MapDirectory(full, out string? sourceRoot) is not { } mapped
                || PathComparer.Equals(full, mapped)
                || RelativeTo(target, mapped) is not { Length: > 0 } targetRelative) return false;

            // Managed media can create staging directories that were absent from the source profile tree.
            if (PathComparer.Equals(sourceRoot, snapshot.SourceDirectory)
                && !(capturedProfileDirectories ??= snapshot.Directories.ToHashSet(PathComparer)).Contains(sourceRelative)) return false;
            string stagedRoot = ProfileSnapshot.Child(staged, targetRelative);
            if (!Directory.Exists(stagedRoot)) return false;

            if (!string.IsNullOrWhiteSpace(ReadString(row[OriginalOutputVolume])))
            {
                // The published directory does not exist yet. Its staged copy is renamed on the same filesystem.
                var readVolume = operation.ReadDownloadVolume ?? DownloadVolumeIdentity.Read;
                row[OriginalOutputVolume] = readVolume(stagedRoot)
                    ?? throw new InvalidDataException($"The volume for the copied Booru original output '{mapped}' could not be identified.");
            }
            return SetPath(row, OriginalOutputRoot, mapped);
        }

        bool IsExcludedOriginal(string path)
        {
            string full = ProfileLease.NormalizeDirectory(path);
            return excludedReferences?.Contains(full) ?? IncludesPath(excludedLinks, full);
        }
    }

    internal static string[] CurrentRoots(string directory, string? downloads, string[] previous,
        string? sourceDirectory = null, string? legacyDownloads = null)
    {
        var roots = ConfiguredRoots(directory, legacyDownloads);
        foreach (string? path in previous.Append(downloads))
            if (NormalizeRoot(path) is { } root) roots.Add(root);
        return roots.Where(root => RelativeTo(sourceDirectory ?? directory, root) is null)
            .Order(StringComparer.Ordinal).ToArray();
    }

    internal static HashSet<string> ProfileMediaDirectories(string directory, string? legacyDownloads = null,
        Dictionary<string, JsonElement>? settingsValues = null, CancellationToken token = default)
    {
        var roots = ConfiguredRoots(directory, legacyDownloads, settingsValues, includeSavedTargets: true, token);
        roots.RemoveWhere(root => !IsStrictDescendant(directory, root));
        foreach (string name in LeaseMetadata) roots.Remove(Path.Combine(directory, name));
        return roots;
    }

    private static bool IsStrictDescendant(string directory, string path)
    {
        string prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        if (path.Length <= prefix.Length) return false;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.StartsWith(prefix, comparison) || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && ProfileDirectoryIdentity.TryCapture(directory)?.Matches(path[..directory.Length]) == true;
    }

    internal static Dictionary<string, JsonElement> ReadDownloadValues(string directory) =>
        ReadDownloadValues(directory, out _);

    private static Dictionary<string, JsonElement> ReadDownloadValues(string directory, out bool useLegacyDefault)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        bool hasSettings = false;
        useLegacyDefault = false;
        foreach (string suffix in Suffixes)
        {
            string name = "settings.json" + suffix;
            string path = Path.Combine(directory, name);
            ProfileSnapshot.CheckProfileEntry(path);
            try
            {
                using FileStream file = RegularProfileFile.OpenRead(path);
                try
                {
                    using StreamReader reader = new(file, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                    using JsonDocument document = JsonDocument.Parse(reader.ReadToEnd());
                    JsonElement settings = document.RootElement;
                    if (settings.ValueKind != JsonValueKind.Object) continue;
                    hasSettings = true;
                    if (settings.TryGetProperty("DownloadPath", out JsonElement value)) values.Add(name, value.Clone());
                    else useLegacyDefault = true;
                }
                finally
                {
                    long read = file.Position;
                    if (read > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
                }
            }
            catch (FileNotFoundException) { }
            catch (JsonException) { } // The settings store owns recovery of unreadable documents.
        }
        useLegacyDefault |= !hasSettings;
        return values;
    }

    private static HashSet<string> ConfiguredRoots(string directory, string? legacyDownloads,
        Dictionary<string, JsonElement>? settingsValues = null, bool includeSavedTargets = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var roots = new HashSet<string>(PathComparer);
        var values = ReadDownloadValues(directory, out bool useLegacyDefault);
        foreach ((string name, JsonElement value) in values)
        {
            settingsValues?.Add(name, value);
            try
            {
                if (value.ValueKind == JsonValueKind.String && NormalizeRoot(value.GetString()) is { } root) roots.Add(root);
            }
            catch (InvalidOperationException) { } // A malformed string can fail during decoding.
        }
        if (useLegacyDefault && NormalizeRoot(legacyDownloads) is { } fallback) roots.Add(fallback);
        ReadDatabaseRoots(directory, FolderSourceCatalog.FileName, "SELECT path FROM roots", roots, token);
        if (!includeSavedTargets) return roots;

        foreach (string name in Documents)
        {
            if (name == "settings.json") continue;
            foreach (string suffix in Suffixes)
                ReadDocumentRoots(directory, name, suffix, roots, token);
        }

        // A watch can keep its original work root while individual finds are routed elsewhere.
        ReadDatabaseRoots(directory, "archive.db", """
            SELECT directory, source, board, thread FROM archive_media_directories;
            """, roots, token, ReadThreadDownloadRoot);
        foreach (string name in WorkDatabases)
            ReadDatabaseRoots(directory, name, """
                SELECT value FROM work_resources, json_each(CASE WHEN json_valid(payload) THEN payload ELSE '{}' END)
                    WHERE lower(key)='outputroot' AND type='text';
                """, roots, token);
        return roots;

        string? ReadThreadDownloadRoot(SqliteDataReader row)
        {
            if (row.GetValue(0) is not string path || !Path.IsPathFullyQualified(path)
                || NormalizeRoot(path) is not { } threadDirectory || !IsStrictDescendant(directory, threadDirectory)
                || row.GetValue(1) is not string source || string.IsNullOrWhiteSpace(source)
                || row.GetValue(2) is not string boardCode || string.IsNullOrWhiteSpace(boardCode)
                || row.GetValue(3) is not string thread || string.IsNullOrWhiteSpace(thread))
                return null;
            var id = new ResourceId(source, boardCode, thread);
            // Catalog entries can also describe imported media. Only the download layout identifies a root.
            if (StorageLayout.FindBoardDirectory(threadDirectory, id) is not { } board) return null;
            string root = Path.GetDirectoryName(Path.GetDirectoryName(board)!)!;
            return IsStrictDescendant(directory, root) ? root : threadDirectory;
        }
    }

    private static void ReadDocumentRoots(string directory, string name, string suffix, HashSet<string> roots, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.Combine(directory, name + suffix);
        ProfileSnapshot.CheckProfileEntry(path);
        try
        {
            if (name == MediaPersonStore.FileName)
            {
                var persons = MediaPersonStore.ParseDocumentBytes(PrivateTagStore.ReadDocumentBytes(path));
                foreach (var occurrence in persons.LocalRegistry.Occurrences)
                {
                    token.ThrowIfCancellationRequested();
                    roots.Add(occurrence.Locator.Directory);
                }
                return;
            }
            using FileStream file = RegularProfileFile.OpenRead(path);
            using var bounded = name == BooruCatalogStore.FileName ? new ProfileBooruCatalogReadStream(file) : null;
            try
            {
                bool detectEncoding = name == "saved_urls.json";
                if (!detectEncoding && ProfileManifest.HasUtf8Bom(file))
                    file.Position = System.Text.Encoding.UTF8.Preamble.Length;
                using StreamReader? reader = detectEncoding ? new StreamReader(file, System.Text.Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true, leaveOpen: true) : null;
                using JsonDocument document = reader is null
                    ? JsonDocument.Parse(bounded ?? (Stream)file) : JsonDocument.Parse(reader.ReadToEnd());
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;

                if (name == "saved_urls.json")
                {
                    if ((root.TryGetProperty("DownloadDirectories", out JsonElement assignments)
                        || root.TryGetProperty("downloadDirectories", out assignments)) && assignments.ValueKind == JsonValueKind.Object)
                        foreach (JsonProperty assignment in assignments.EnumerateObject()) AddRoot(assignment.Value);
                    return;
                }

                var (collection, field) = PathField(name);
                if (collection is not null && root.TryGetProperty(collection, out JsonElement rows) && rows.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement row in rows.EnumerateArray())
                    {
                        if (row.ValueKind != JsonValueKind.Object) continue;
                        if (row.TryGetProperty(field!, out JsonElement value)) AddRoot(value);
                        // Bound originals can outlive both copies of the configured download path.
                        if (name == BooruCatalogStore.FileName && row.TryGetProperty(OriginalOutputRoot, out JsonElement outputRoot))
                            AddRoot(outputRoot);
                    }
            }
            finally
            {
                if (bounded is null)
                {
                    long read = file.Position;
                    if (read > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
                }
            }
        }
        catch (FileNotFoundException) { }
        catch (JsonException) { } // The store owns document recovery.
        catch (InvalidDataException) { } // The store owns its size limit.

        void AddRoot(JsonElement value)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } target
                    || !Path.IsPathFullyQualified(target) || NormalizeRoot(target) is not { } root) return;
                if (name == BooruCatalogStore.FileName && (IncludesPath(roots, root) || !IsStrictDescendant(directory, root)
                    || ProfileSnapshot.FindLinkedEntry(root) is not null || ProfileDirectoryIdentity.TryCapture(root) is null))
                    return;
                roots.Add(root);
            }
            catch (InvalidOperationException) { } // A malformed string can fail during decoding.
        }
    }

    private static bool HasParentIn(HashSet<string> roots, string path)
    {
        for (string? parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
            if (roots.Contains(parent)) return true;
        return false;
    }

    internal static bool IncludesPath(HashSet<string> roots, string path) => roots.Count != 0
        && (roots.Contains(path) || HasParentIn(roots, path));

    private static string? SettingsDownloadRoot(JsonObject settings, string? fallback, string? baseDirectory = null) =>
        settings.TryGetPropertyValue("DownloadPath", out JsonNode? value)
            ? NormalizeRoot(ReadString(value), baseDirectory) : fallback;

    private static string? NormalizeRoot(string? path, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return baseDirectory is null ? ProfileLease.NormalizeDirectory(path)
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, baseDirectory));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static string? ReadString(JsonNode? value) =>
        value is JsonValue scalar && scalar.TryGetValue(out string? path) ? path : null;

    private static JsonNode? ReadDocument(string path, string name, bool readUtf8Bom)
    {
        try
        {
            if (name == MediaPersonStore.FileName)
            {
                byte[] bytes = PrivateTagStore.ReadDocumentBytes(path);
                MediaPersonStore.ParseDocumentBytes(bytes);
                ReadOnlySpan<byte> json = bytes;
                if (json.StartsWith(System.Text.Encoding.UTF8.Preamble)) json = json[System.Text.Encoding.UTF8.Preamble.Length..];
                return JsonNode.Parse(json);
            }
            using FileStream file = RegularProfileFile.OpenRead(path);
            using var bounded = name == BooruCatalogStore.FileName ? new ProfileBooruCatalogReadStream(file) : null;
            try
            {
                Stream contents = bounded ?? (Stream)file;
                bool detectEncoding = name is "settings.json" or "saved_urls.json";
                if (!detectEncoding && !(readUtf8Bom && name is ("booru-catalog.json" or "private-tags.json" or "local-imports.json")
                    && ProfileManifest.HasUtf8Bom(file))) return JsonNode.Parse(contents);
                using StreamReader reader = new(contents, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: detectEncoding, leaveOpen: true);
                return JsonNode.Parse(reader.ReadToEnd());
            }
            finally
            {
                if (bounded is null)
                {
                    long read = file.Position;
                    if (read > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
                }
            }
        }
        catch (FileNotFoundException) { return null; }
        catch (InvalidDataException) when (name == MediaPersonStore.FileName) { return null; }
        catch (JsonException) { return null; }
    }

    private static void VisitDocuments(string directory, Func<string, string, JsonObject, bool> visit, bool readUtf8Bom = true)
    {
        foreach (string name in Documents)
            foreach (string suffix in Suffixes)
            {
                string fileName = name + suffix;
                string path = Path.Combine(directory, fileName);
                if (ReadDocument(path, name, readUtf8Bom) is not JsonObject document || !visit(name, fileName, document)) continue;
                if (name == MediaPersonStore.FileName)
                    MediaPersonStore.ParseDocumentBytes(JsonSerializer.SerializeToUtf8Bytes(document, Json));
                ProfileSnapshot.PublishJson(path, document, Json);
                if (name == BooruCatalogStore.FileName)
                    ProfileBooruCatalogReadStream.CheckLength(new FileInfo(path).Length);
            }
    }

    private static IEnumerable<(JsonObject Row, string Field)> PathFields(string name, JsonObject document)
    {
        if (name == "saved_urls.json" && (document["DownloadDirectories"] ?? document["downloadDirectories"]) is JsonObject assignments)
        {
            foreach (string key in assignments.Select(pair => pair.Key).ToArray()) yield return (assignments, key);
        }
        var (collection, field) = PathField(name);
        if (collection is not null && document[collection] is JsonArray rows)
            foreach (JsonObject row in rows.OfType<JsonObject>())
            {
                yield return (row, field!);
                if (name == BooruCatalogStore.FileName) yield return (row, OriginalOutputRoot);
            }
    }

    private static (string? Collection, string? Field) PathField(string name) => name switch
    {
        "booru-catalog.json" => ("posts", "localPath"),
        "private-tags.json" or MediaPersonStore.FileName => ("LocalOccurrences", "Directory"),
        "local-imports.json" => ("Batches", "Directory"),
        TagQueueStore.FileName => ("Items", "Directory"),
        _ => (null, null)
    };

    private static bool SetPath(JsonObject row, string field, string path)
    {
        if (ReadString(row[field]) == path) return false;
        row[field] = path;
        return true;
    }

    private string Map(string path, bool allowUncaptured = false, string? requestedFile = null)
    {
        if (!Path.IsPathFullyQualified(path)) return path;
        string full = ProfileLease.NormalizeDirectory(path);
        if (exactFiles.TryGetValue(full, out string? file)) return file;
        if (MapDirectory(full, out _) is { } mapped) return mapped;
        if (requestedFile is not null && exactFiles.TryGetValue(Path.Combine(full, requestedFile), out string? occurrence))
            return Path.GetDirectoryName(occurrence)!;
        if (allowUncaptured) return path;
        throw new InvalidDataException("A profile media path was not captured for relocation.");
    }

    private string? MapDirectory(string full, out string? sourceRoot)
    {
        for (sourceRoot = full; sourceRoot is not null; sourceRoot = Path.GetDirectoryName(sourceRoot))
            if (paths.TryGetValue(sourceRoot, out string? mapped))
                return PathComparer.Equals(sourceRoot, full) ? mapped : Path.Combine(mapped, Path.GetRelativePath(sourceRoot, full));
        return null;
    }

    private static string? RelativeTo(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;
        return relative == "." ? "" : relative;
    }

    private void RewriteGalleryFileMetadata(string staged, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.Combine(staged, ProfileSnapshot.GalleryFileMetadataName);
        JsonNode? metadata;
        try
        {
            byte[]? bytes = RegularProfileFile.ReadBoundedBytes(path, ProfileSnapshot.GalleryFileMetadataMaximumBytes);
            if (bytes is null) return;
            if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
            using MemoryStream input = new(bytes, writable: false);
            using StreamReader reader = new(input, System.Text.Encoding.UTF8);
            string text = reader.ReadToEnd();
            using JsonDocument parsed = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            metadata = JsonNode.Parse(parsed.RootElement.GetRawText());
        }
        catch (JsonException) { return; } // The gallery store reports invalid metadata when opened.
        catch (Exception error) when (error is InvalidDataException or ProfileDocumentTooLargeException) { return; }

        if (metadata is not JsonObject document
            || document["schemaVersion"] is not JsonValue version || !version.TryGetValue(out int number)
            || number != 1 || document["entries"] is not JsonArray entries)
            return;

        bool changed = false;
        foreach (JsonObject entry in entries.OfType<JsonObject>())
        {
            token.ThrowIfCancellationRequested();
            if (entry["file"] is not JsonObject file || ReadString(file["directory"]) is not { } directory
                || !Path.IsPathFullyQualified(directory) || NormalizeRoot(directory) is not { } fullPath)
                continue;
            string mapped = Map(fullPath, allowUncaptured: true, requestedFile: ValidPublishedName(file["publishedName"]));
            changed |= SetPath(file, "directory", mapped);
        }
        if (changed) ProfileSnapshot.PublishJson(path, document, JsonSerializerOptions.Default);

        static string? ValidPublishedName(JsonNode? value) =>
            ReadString(value) is { Length: > 0 } name && Path.GetFileName(name) == name ? name : null;
    }

    private void RewriteArchive(string path)
    {
        if (!File.Exists(path)) return;
        using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadWrite,
            role: ProfileSqliteConnectionRole.TransientMaintenance);
        ArchiveSql.ValidateSchema(connection);
        int version = ArchiveSql.GetPragma(connection, "user_version");
        connection.CreateFunction("upgrade_path", (string? value) => value is null ? null : Map(value));
        connection.CreateFunction<string, string>("upgrade_payload", value => RewritePayload(value, "roots"));
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE archive_threads SET media_directory=upgrade_path(media_directory)
                WHERE media_directory IS NOT upgrade_path(media_directory);
            UPDATE archive_media_directories SET directory=upgrade_path(directory)
                WHERE directory IS NOT upgrade_path(directory);
            UPDATE archive_attachments SET planned_path=upgrade_path(planned_path)
                WHERE planned_path IS NOT upgrade_path(planned_path);
            UPDATE media_decisions SET destination_path=upgrade_path(destination_path),legacy_path=upgrade_path(legacy_path)
                WHERE destination_path IS NOT upgrade_path(destination_path) OR legacy_path IS NOT upgrade_path(legacy_path);
            """;
        command.ExecuteNonQuery();
        using (SqliteCommand aliases = ArchiveSql.Command(connection, transaction,
            "SELECT 1 FROM sqlite_master WHERE type='table' AND name='storage_relocation_directories'"))
            if (aliases.ExecuteScalar() != null)
            {
                command.CommandText = "UPDATE storage_relocation_directories SET current=upgrade_path(current);";
                command.ExecuteNonQuery();
            }
        if (version >= 7)
        {
            command.CommandText = """
                UPDATE archive_media_import_operations SET operations_parent=upgrade_path(operations_parent),
                    candidate_directory=upgrade_path(candidate_directory)
                    WHERE operations_parent IS NOT upgrade_path(operations_parent)
                    OR candidate_directory IS NOT upgrade_path(candidate_directory);
                """;
            command.ExecuteNonQuery();
        }
        if (version >= 8)
        {
            command.CommandText = """
                UPDATE archive_media_merge_operations SET operations_parent=upgrade_path(operations_parent),
                    full_directory=upgrade_path(full_directory),safe_directory=upgrade_path(safe_directory),roots_json=upgrade_payload(roots_json)
                    WHERE operations_parent IS NOT upgrade_path(operations_parent) OR full_directory IS NOT upgrade_path(full_directory)
                    OR safe_directory IS NOT upgrade_path(safe_directory) OR roots_json IS NOT upgrade_payload(roots_json);
                """;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private void RewriteWork(string path)
    {
        if (!File.Exists(path)) return;
        using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadWrite,
            role: ProfileSqliteConnectionRole.TransientMaintenance);
        connection.CreateFunction("upgrade_path", (string value) => Map(value));
        connection.CreateFunction<string, string>("upgrade_resource", value => RewritePayload(value, "resource"));
        connection.CreateFunction<string, string>("upgrade_media", value => RewritePayload(value, "media"));
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE work_resources SET payload=upgrade_resource(payload) WHERE payload IS NOT upgrade_resource(payload);
            UPDATE work_media SET target=upgrade_path(target),payload=upgrade_media(payload)
                WHERE target IS NOT upgrade_path(target) OR payload IS NOT upgrade_media(payload);
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private string RewritePayload(string value, string kind)
    {
        JsonNode? document;
        try { document = JsonNode.Parse(value); }
        catch (JsonException) { return value; } // The owners retain unreadable entries for recovery.
        bool changed = false;
        if (kind == "roots" && document is JsonArray roots)
        {
            foreach (JsonObject row in roots.OfType<JsonObject>())
                if (ReadString(row["Directory"]) is { } path) changed |= SetPath(row, "Directory", Map(path));
        }
        else if (document is JsonObject payload)
        {
            foreach (string key in payload.Select(pair => pair.Key).ToArray())
            {
                bool isPath = kind == "resource" ? key.Equals("outputRoot", StringComparison.OrdinalIgnoreCase)
                    : key.Equals("destinationPath", StringComparison.OrdinalIgnoreCase) || key.Equals("legacyPath", StringComparison.OrdinalIgnoreCase);
                if (!isPath || ReadString(payload[key]) is not { } path || !SetPath(payload, key, Map(path))) continue;
                changed = true;
                if (kind == "media" && key.Equals("destinationPath", StringComparison.OrdinalIgnoreCase))
                    payload.Remove("localOriginal");
            }
        }
        return changed ? document!.ToJsonString() : value;
    }

    private static void ReadDatabaseRoots(string directory, string name, string query, HashSet<string> roots,
        CancellationToken token, Func<SqliteDataReader, string?>? readPath = null)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.Combine(directory, name);
        ProfileSnapshot.CheckProfileEntry(path);
        if (!File.Exists(path)) return;
        foreach (string suffix in DatabaseSidecars)
            ProfileSnapshot.CheckProfileEntry(path + suffix);
        try
        {
            using (RegularProfileFile.OpenRead(path)) { }
            using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadOnly,
                role: ProfileSqliteConnectionRole.TransientMaintenance);
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = query;
            using SqliteDataReader rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string? value = readPath is null ? rows.GetValue(0) as string : readPath(rows);
                if (value is not null && Path.IsPathFullyQualified(value) && NormalizeRoot(value) is { } root)
                    roots.Add(root);
            }
        }
        catch (SqliteException) { } // The catalog owner reports damage independently of profile startup.
    }
}
