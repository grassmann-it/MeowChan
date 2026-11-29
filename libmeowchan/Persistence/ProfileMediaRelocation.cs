using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using MeowChan.Archive;
using MeowChan.FolderSources;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>Inventories legacy write destinations and rebinds them when materializing a snapshot.</summary>
internal sealed class ProfileMediaRelocation(Dictionary<string, string> paths, Dictionary<string, string> exactFiles)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly StringComparer PathComparer = ProfileSnapshot.PathComparer;
    private static readonly string[] Documents =
        ["settings.json", "saved_urls.json", "booru-catalog.json", "private-tags.json", "local-imports.json", TagQueueStore.FileName];
    private static readonly string[] Suffixes = ["", ".bak"];
    private static readonly string[] WorkDatabases = ["work-state.sqlite", "work-state.before-prune.sqlite"];

    internal static Dictionary<string, ResolvedProfileDownloadRoot> ResolveConfiguredDownloadRoots(string source, string legacyDownloads)
    {
        var resolved = new Dictionary<string, ResolvedProfileDownloadRoot>(PathComparer);
        foreach (string suffix in Suffixes)
        {
            if (ReadDocument(Path.Combine(source, "settings.json" + suffix), "settings.json", readUtf8Bom: true) is JsonObject settings
                && SettingsDownloadRoot(settings, legacyDownloads) is { } root
                && !resolved.ContainsKey(root) && ProfileSnapshot.ResolveDownloadRoot(root, source) is { } physical)
                resolved.Add(root, physical);
        }
        return resolved;
    }

    internal static (ProfileMediaSelection[] Selections, Dictionary<string, string> SettingsDownloadRoots,
        Dictionary<string, JsonNode?> SettingsDownloadValues, string[] References, Dictionary<string, string> Aliases) ManagedRoots(
        string source, string legacyDownloads, Dictionary<string, ResolvedProfileDownloadRoot>? resolvedDownloadRoots,
        Func<string, string>? lookup, CancellationToken token)
    {
        HashSet<string> directories = new(PathComparer) { source };
        HashSet<string> files = new(PathComparer);
        Dictionary<string, string> settingsDownloadRoots = new(StringComparer.Ordinal);
        Dictionary<string, JsonNode?> settingsDownloadValues = new(StringComparer.Ordinal);
        Dictionary<string, ResolvedProfileDownloadRoot> physicalRoots = new(PathComparer);
        VisitDocuments(source, (name, fileName, document) =>
        {
            if (name == "settings.json")
            {
                bool explicitlyConfigured = document.TryGetPropertyValue("DownloadPath", out JsonNode? value);
                if (explicitlyConfigured)
                    settingsDownloadValues.Add(fileName, value?.DeepClone());
                if (SettingsDownloadRoot(document, legacyDownloads) is { } root)
                {
                    directories.Add(root);
                    settingsDownloadRoots.Add(fileName, root);
                    if (!physicalRoots.ContainsKey(root)
                        && (resolvedDownloadRoots?.GetValueOrDefault(root) ?? ProfileSnapshot.ResolveDownloadRoot(root, source)) is { } physical)
                        physicalRoots.Add(root, physical);
                }
            }
            foreach (var (row, field) in PathFields(name, document))
            {
                token.ThrowIfCancellationRequested();
                string? value = ReadString(row[field]);
                if (name == "booru-catalog.json" && value is not null && ReadString(row["localAssetId"]) is not null)
                {
                    if (!Path.IsPathFullyQualified(value))
                        throw new InvalidDataException($"The linked original '{value}' is unavailable.");
                }
                if (name == "private-tags.json" && value is not null && ReadString(row["RequestedFile"]) is { } filename)
                {
                    if (Path.GetFileName(filename) != filename) throw new InvalidDataException("Invalid occurrence filename.");
                    AddPath(files, Path.Combine(value, filename));
                }
                else AddPath(name == "booru-catalog.json" ? files : directories, value);
            }
            return false;
        });
        foreach (string name in WorkDatabases) ReadWorkPaths(Path.Combine(source, name), directories, files, token);
        ReadArchivePaths(Path.Combine(source, "archive.db"), directories, files, token);
        string[] references = directories.Concat(files).ToArray();
        Dictionary<string, string> aliases = FindDownloadRootAliases(references, physicalRoots, lookup, token);
        if (aliases.Count != 0)
        {
            directories = directories.Select(path => ApplyRootAliases(aliases, path)).ToHashSet(PathComparer);
            files = files.Select(path => ApplyRootAliases(aliases, path)).ToHashSet(PathComparer);
            foreach (string alias in aliases.Keys) physicalRoots.Remove(alias);
        }

        var trees = directories.Where(root => !PathComparer.Equals(root, source)
                && (physicalRoots.ContainsKey(root) || !HasParentIn(directories, root)))
            .Select(root => new ProfileMediaSelection(root, ResolvedRoot: physicalRoots.GetValueOrDefault(root)));
        var individual = files.Where(file => !HasParentIn(directories, file))
            .GroupBy(file => Path.GetDirectoryName(file)!, PathComparer)
            .Select(group => new ProfileMediaSelection(group.Key, group.Select(file => Path.GetFileName(file))
                .Append(".meowchan-manifest.json").Append(".ochan-manifest.json")
                .Distinct(PathComparer).Order(StringComparer.Ordinal).ToArray()));
        var selections = trees.Concat(individual).OrderBy(selection => selection.Root, StringComparer.Ordinal).ToArray();
        var roots = selections.Select(selection => selection.Root).ToHashSet(PathComparer);
        if (HasParentIn(roots, source) || roots.Any(root => Path.GetDirectoryName(root) is null))
            throw new InvalidDataException("A managed media root contains the source profile or is a filesystem root.");
        return (selections, settingsDownloadRoots, settingsDownloadValues, references, aliases);
    }

    private static Dictionary<string, string> FindDownloadRootAliases(string[] references,
        Dictionary<string, ResolvedProfileDownloadRoot> physicalRoots, Func<string, string>? lookup, CancellationToken token)
    {
        Dictionary<string, string> aliases = new(PathComparer);
        if (physicalRoots.Count == 0 || OperatingSystem.IsWindows()) return aliases;

        Dictionary<string, ResolvedProfileDownloadRoot> canonical = new(PathComparer);
        HashSet<string> checkedSpellings = new(PathComparer);
        foreach ((string root, ResolvedProfileDownloadRoot resolved) in physicalRoots)
        {
            if (!TryAddAlias(root)) canonical.Add(root, resolved);
            checkedSpellings.Add(root);
        }
        foreach (string reference in references)
        {
            token.ThrowIfCancellationRequested();
            for (string? path = reference; path is not null && checkedSpellings.Add(path); path = Path.GetDirectoryName(path))
                if (TryAddAlias(path)) break;
        }
        return aliases;

        bool TryAddAlias(string path)
        {
            foreach ((string root, ResolvedProfileDownloadRoot resolved) in canonical)
            {
                if (!string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
                    || !ProfileSnapshot.IsDownloadRootAlias(path, resolved, lookup)) continue;
                aliases.Add(path, root);
                return true;
            }
            return false;
        }
    }

    internal static string ApplyRootAliases(Dictionary<string, string> aliases, string path)
    {
        if (aliases.Count == 0) return path;
        for (string? root = path; root is not null; root = Path.GetDirectoryName(root))
            if (aliases.TryGetValue(root, out string? canonical))
                return PathComparer.Equals(root, path) ? canonical : Path.Combine(canonical, Path.GetRelativePath(root, path));
        return path;
    }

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
        ProfileExternalMedia[] media = snapshot.ManagedMedia!;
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
                    root = SettingsDownloadRoot(document, snapshot.LegacyDownloads!,
                        legacyCapture || snapshot.SettingsDownloadRoots is not null ? null : snapshot.SourceDirectory);
                }
                return root is not null && SetPath(document, "DownloadPath", relocation.Map(root));
            }
            bool changed = false;
            foreach (var (row, field) in PathFields(name, document))
            {
                operation.Token.ThrowIfCancellationRequested();
                if (ReadString(row[field]) is not { } path) continue;
                // Earlier snapshots may not have captured directories referenced only by their tagging queue.
                string mapped = relocation.Map(path, allowUncaptured: restoring && name == TagQueueStore.FileName,
                    requestedFile: name == "private-tags.json" ? ReadString(row["RequestedFile"]) : null);
                // A skipped original remains absent at its relocated path. Never rebind to the legacy link target.
                if (name == "booru-catalog.json" && ReadString(row["localAssetId"]) is not null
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
        relocation.RewriteArchive(Path.Combine(staged, "archive.db"));
        foreach (string name in WorkDatabases) relocation.RewriteWork(Path.Combine(staged, name));

        bool IsExcludedOriginal(string path)
        {
            string full = ProfileLease.NormalizeDirectory(path);
            return excludedReferences?.Contains(full) ?? IncludesPath(excludedLinks, full);
        }
    }

    internal static string[] CurrentRoots(string directory, string? downloads, string[] previous)
    {
        var roots = new HashSet<string>(previous, PathComparer);
        if (downloads is not null) roots.Add(downloads);
        roots.UnionWith(FolderRoots(directory));
        return roots.Where(root => RelativeTo(directory, root) is null).Order(StringComparer.Ordinal).ToArray();
    }

    private static bool HasParentIn(HashSet<string> roots, string path)
    {
        for (string? parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
            if (roots.Contains(parent)) return true;
        return false;
    }

    internal static bool IncludesPath(HashSet<string> roots, string path) => roots.Count != 0
        && (roots.Contains(path) || HasParentIn(roots, path));

    private static string? SettingsDownloadRoot(JsonObject settings, string fallback, string? baseDirectory = null)
    {
        if (!settings.TryGetPropertyValue("DownloadPath", out JsonNode? value)) return fallback;
        string? path = ReadString(value);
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

    private static void AddPath(HashSet<string> paths, string? value)
    {
        if (value is not null && Path.IsPathFullyQualified(value)) paths.Add(ProfileLease.NormalizeDirectory(value));
    }

    private static JsonNode? ReadDocument(string path, string name, bool readUtf8Bom)
    {
        try
        {
            using FileStream file = RegularProfileFile.OpenRead(path);
            using var bounded = name == BooruCatalogStore.FileName ? new ProfileBooruCatalogReadStream(file) : null;
            Stream contents = bounded ?? (Stream)file;
            bool detectEncoding = name is "settings.json" or "saved_urls.json";
            if (!detectEncoding && !(readUtf8Bom && name is ("booru-catalog.json" or "private-tags.json" or "local-imports.json")
                && ProfileManifest.HasUtf8Bom(file))) return JsonNode.Parse(contents);
            using StreamReader reader = new(contents, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: detectEncoding);
            return JsonNode.Parse(reader.ReadToEnd());
        }
        catch (FileNotFoundException) { return null; }
        catch (JsonException) { return null; }
    }

    private static void ReadWorkPaths(string path, HashSet<string> directories, HashSet<string> files, CancellationToken token)
    {
        if (!File.Exists(path)) return;
        using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadOnly);
        ReadDatabasePaths(connection, directories, """
            SELECT value FROM work_resources, json_each(CASE WHEN json_valid(payload) THEN payload ELSE '{}' END)
                WHERE lower(key)='outputroot';
            """, token);
        ReadDatabasePaths(connection, files, """
            SELECT target FROM work_media;
            SELECT value FROM work_media, json_each(CASE WHEN json_valid(payload) THEN payload ELSE '{}' END)
                WHERE lower(key) IN ('destinationpath','legacypath');
            """, token);
    }

    private static void ReadArchivePaths(string path, HashSet<string> directories, HashSet<string> files, CancellationToken token)
    {
        if (!File.Exists(path)) return;
        using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadOnly);
        ArchiveSql.ValidateSchema(connection);
        ReadDatabasePaths(connection, directories, """
            SELECT media_directory FROM archive_threads;
            SELECT directory FROM archive_media_directories;
            """, token);
        ReadDatabasePaths(connection, files, """
            SELECT planned_path FROM archive_attachments;
            SELECT destination_path,legacy_path FROM media_decisions;
            """, token);
        int version = ArchiveSql.GetPragma(connection, "user_version");
        if (version >= 7)
            ReadDatabasePaths(connection, directories, "SELECT operations_parent,candidate_directory FROM archive_media_import_operations", token);
        if (version >= 8)
            ReadDatabasePaths(connection, directories, """
                SELECT operations_parent,full_directory,safe_directory FROM archive_media_merge_operations;
                SELECT json_extract(value,'$.Directory') FROM archive_media_merge_operations,json_each(roots_json);
                """, token);
    }

    private static void ReadDatabasePaths(SqliteConnection connection, HashSet<string> paths, string sql, CancellationToken token)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        do
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                for (int column = 0; column < reader.FieldCount; column++)
                    if (reader.GetValue(column) is string value) AddPath(paths, value);
            }
        } while (reader.NextResult());
    }

    private static void VisitDocuments(string directory, Func<string, string, JsonObject, bool> visit, bool readUtf8Bom = true)
    {
        foreach (string name in Documents)
            foreach (string suffix in Suffixes)
            {
                string fileName = name + suffix;
                string path = Path.Combine(directory, fileName);
                if (ReadDocument(path, name, readUtf8Bom) is not JsonObject document || !visit(name, fileName, document)) continue;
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
        var (collection, field) = name switch
        {
            "booru-catalog.json" => ("posts", "localPath"),
            "private-tags.json" => ("LocalOccurrences", "Directory"),
            "local-imports.json" => ("Batches", "Directory"),
            TagQueueStore.FileName => ("Items", "Directory"),
            _ => (null, null)
        };
        if (collection is not null && document[collection] is JsonArray rows)
            foreach (JsonObject row in rows.OfType<JsonObject>()) yield return (row, field!);
    }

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
        for (string? root = full; root is not null; root = Path.GetDirectoryName(root))
            if (paths.TryGetValue(root, out string? mapped))
                return PathComparer.Equals(root, full) ? mapped : Path.Combine(mapped, Path.GetRelativePath(root, full));
        if (requestedFile is not null && exactFiles.TryGetValue(Path.Combine(full, requestedFile), out string? occurrence))
            return Path.GetDirectoryName(occurrence)!;
        if (allowUncaptured) return path;
        throw new InvalidDataException("A profile media path was not captured for relocation.");
    }

    private static string? RelativeTo(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;
        return relative == "." ? "" : relative;
    }

    private void RewriteArchive(string path)
    {
        if (!File.Exists(path)) return;
        using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadWrite);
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
        using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadWrite);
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
                if (isPath && ReadString(payload[key]) is { } path) changed |= SetPath(payload, key, Map(path));
            }
        }
        return changed ? document!.ToJsonString() : value;
    }

    private static string[] FolderRoots(string directory)
    {
        string path = Path.Combine(directory, FolderSourceCatalog.FileName);
        if (!File.Exists(path)) return [];
        try
        {
            using SqliteConnection connection = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadOnly);
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT path FROM roots";
            using SqliteDataReader rows = command.ExecuteReader();
            var roots = new List<string>();
            while (rows.Read()) roots.Add(ProfileLease.NormalizeDirectory(rows.GetString(0)));
            return roots.ToArray();
        }
        catch (SqliteException) { return []; } // The catalog owner reports damage independently of profile startup.
    }
}
