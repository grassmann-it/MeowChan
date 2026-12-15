using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.Storage;

internal sealed record RelocationArchiveOwner(ResourceId Id, string Url, string Directory);
internal sealed record RelocationWorkEntry(WorkResource Resource, IReadOnlyList<MediaWork> Media);
internal sealed record RelocationReferences(RelocationArchiveOwner[] Archives, RelocationWorkEntry[] Work,
    BooruPostRecord[] Booru, ManualImportBatch[] Imports, string[] ExternalRoots, string[] ProfileRoots);
internal sealed record RelocationSwitchUpdates(PrivateTagStoreSnapshot? PrivateTags, TagQueueSnapshot? TagQueue, MediaPersonSnapshot? Persons,
    string? GalleryMetadataRecoveryIssue, string? CatalogRecoveryIssue);
internal sealed record RelocatedWorkOriginal(MediaAssetReference Asset, IReadOnlySet<AttachmentRevisionReference> Bindings);

internal sealed class StorageRelocationReferences(ProfileLease lease, ArchiveCatalog archive, WorkStateStore work,
    BooruCatalogStore booru, ManualImportCatalogStore imports, PrivateTagStore? privateTags = null, TagQueueStore? tagQueue = null,
    Func<string, string?>? readTargetVolume = null, MediaPersonStore? persons = null)
{
    private readonly PrivateTagStore _privateTags = privateTags ?? new(lease.ProfileDirectory, lease);
    private readonly MediaPersonStore _persons = persons ?? new(lease.ProfileDirectory, lease);
    private readonly TagQueueStore _tagQueue = tagQueue ?? new(lease.ProfileDirectory, lease);
    internal RelocationReferences Read(CancellationToken token) => lease.RunExclusive(() =>
    {
        token.ThrowIfCancellationRequested();
        List<RelocationArchiveOwner> owners = new();
        string[] profileRoots;
        using (lease.DrainDatabaseSessions())
        {
            using SqliteConnection connection = OpenArchive(SqliteOpenMode.ReadOnly);
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
            using (SqliteCommand command = ArchiveSql.Command(connection, transaction, """
                SELECT source,board,thread,url,media_directory FROM archive_threads
                UNION SELECT t.source,t.board,t.thread,t.url,d.directory FROM archive_media_directories d
                    JOIN archive_threads t USING(source,board,thread);
                """))
            using (SqliteDataReader rows = command.ExecuteReader())
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    owners.Add(new(new(rows.GetString(0), rows.GetString(1), rows.GetString(2)),
                        rows.GetString(3), StorageRelocationPaths.Normalize(rows.GetString(4))));
                }

            // Native transfer payloads have operation receipts tied to their profile-local
            // directory/manifest pairs. Include both published and preparing operation roots.
            profileRoots = QueryPaths(connection, transaction, """
                SELECT operations_parent FROM archive_media_import_operations
                UNION SELECT candidate_directory FROM archive_media_import_operations
                UNION SELECT operations_parent FROM archive_media_merge_operations
                UNION SELECT full_directory FROM archive_media_merge_operations
                UNION SELECT safe_directory FROM archive_media_merge_operations;
                """, token);
            transaction.Commit();
        }
        string folderPath = Path.Combine(lease.ProfileDirectory, FolderSourceCatalog.FileName);
        ProfileSnapshot.CheckProfileEntry(folderPath);
        string[] external = new FolderSourceCatalog(lease.ProfileDirectory, lease).ReadRoots().Select(root => root.Path).ToArray();
        RelocationWorkEntry[] entries = work.LoadResources().Select(resource =>
        {
            token.ThrowIfCancellationRequested();
            return new RelocationWorkEntry(resource, work.LoadMedia(resource.Url, resource.Generation));
        }).ToArray();
        return new RelocationReferences(owners.ToArray(), entries, booru.ReadStorageRelocationSnapshot().Posts.ToArray(),
            imports.Read(token).Batches.ToArray(), external, profileRoots);
    });

    internal static IReadOnlyList<string> ReadForeignArchiveDirectories(string profileDirectory, CancellationToken token)
    {
        string path = Path.Combine(profileDirectory, "archive.db");
        RequireNoSidecars();
        if (!RegularProfileFile.TryGetEntryAttributes(path, out _)) return [];
        using var file = RegularProfileFile.OpenForeignProfileRead(path);
        var before = Stamp();
        using SqliteConnection connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(path).AbsoluteUri + "?immutable=1", Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private, Pooling = false
        }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='archive_media_directories'";
        bool hasHistoricalDirectories = command.ExecuteScalar() != null;
        command.CommandText = hasHistoricalDirectories
            ? "SELECT media_directory FROM archive_threads UNION SELECT directory FROM archive_media_directories LIMIT 4097"
            : "SELECT DISTINCT media_directory FROM archive_threads LIMIT 4097";
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> directories = new();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            string directory = reader.GetString(0);
            if (!Path.IsPathFullyQualified(directory) || directories.Count == 4096)
                throw new InvalidDataException("The archive media directories could not be verified.");
            directories.Add(Path.GetFullPath(directory));
        }
        RequireNoSidecars();
        if (before != Stamp() || file.Length != before.Length)
            throw new InvalidDataException("The foreign archive catalog changed during inspection.");
        return directories;

        (long Length, DateTime WriteTime) Stamp()
        {
            FileInfo info = new(path);
            return (info.Length, info.LastWriteTimeUtc);
        }

        void RequireNoSidecars()
        {
            if (RegularProfileFile.TryGetEntryAttributes(path + "-journal", out _)
                || RegularProfileFile.TryGetEntryAttributes(path + "-wal", out _)
                || RegularProfileFile.TryGetEntryAttributes(path + "-shm", out _))
                throw new InvalidDataException("The foreign archive catalog needs a stable snapshot.");
        }
    }

    internal RelocationSwitchUpdates Switch(ProfileAdmissionToken admission, RelocationStage stage, string target,
        Action beforeWrite, bool recovering)
    {
        HashSet<string> allowed = stage.RequestedNames.Concat(stage.Files.Select(file => file.Name))
            .ToHashSet(StorageRelocationPaths.Comparer);
        // Prepare the exact catalog publications before Switching. Legacy replay can keep
        // a rejected catalog and its associated metadata at the source while completing the
        // other publications, some of which may already have committed.
        Action? publishBooru = null;
        Action? publishImports = null;
        bool retainedBooru = false;
        Guid[] retainedImports = [];
        string? importRecoveryIssue = null;
        var (targetVolume, copiedWorkOriginals) = ReadVerifiedTarget(stage, target);
        if (stage.Booru.Length != 0)
        {
            Dictionary<string, string> files = stage.Files.ToDictionary(file => Path.Combine(stage.Source, file.Name),
                file => Path.Combine(target, file.Name), StorageRelocationPaths.Comparer);
            publishBooru = booru.PrepareStoragePathSwitch(admission, files, stage.Booru.ToHashSet(), Path.GetDirectoryName(target),
                recovering, out retainedBooru);
        }
        if (stage.Imports.Length != 0)
            publishImports = imports.PrepareStorageDirectorySwitch(stage.Imports.ToHashSet(), stage.Source, target, targetVolume,
                recovering, out retainedImports, out importRecoveryIssue);
        HashSet<ResourceId> switchedThreads = stage.Threads
            .Concat(stage.Imports.Except(retainedImports).Select(ManualImportIdentity.Thread))
            .Concat(retainedBooru ? [] : stage.Booru.Select(BooruMediaIdentity.Thread))
            .ToHashSet();
        List<string> catalogIssues = [];
        if (retainedBooru) catalogIssues.Add(BooruCatalogStore.FullMessage);
        if (importRecoveryIssue != null) catalogIssues.Add(importRecoveryIssue);
        // The caller holds the profile write lock. Check document changes before
        // recording Switching or updating the archive. Replay uses the same checks
        // and prepares only the references that still name the source.
        Func<PrivateTagStoreSnapshot>? publishTags = null;
        Func<MediaPersonSnapshot>? publishPersons = null;
        Func<TagQueueSnapshot>? publishQueue = null;
        if (switchedThreads.Count != 0)
        {
            publishTags = _privateTags.PrepareStorageDirectorySwitch(switchedThreads, stage.Source, target, allowed);
            // Replay may find that the file was committed just before a previous failure
            // skipped publication. Re-adopt that durable snapshot even when no path changes.
            publishPersons = _persons.PrepareStorageDirectorySwitch(switchedThreads, stage.Source, target, allowed)
                ?? _persons.ReadSnapshot;
            publishQueue = _tagQueue.PrepareStorageDirectorySwitch(switchedThreads, stage.Source, target, allowed);
        }
        Action? publishGallery = null;
        string? galleryIssue = null;
        try { publishGallery = new GalleryFileMetadataStore(lease).PrepareStorageDirectorySwitch(stage.Source, target, switchedThreads, stage.Files); }
        catch (GalleryMetadataRelocationException error) when (recovering)
        {
            // Older checkpoints could already have published other references before
            // failing this check. Finish replay and retain the metadata and its source.
            galleryIssue = error.Message;
        }
        beforeWrite();
        // Each store commits separately after the durable marker. Repeating any
        // prefix converges to the same paths.
        using (SqliteConnection connection = OpenArchive(SqliteOpenMode.ReadWrite))
        using (SqliteTransaction transaction = connection.BeginTransaction(deferred: false))
        {
            foreach (ResourceId id in stage.Threads)
                ArchiveCatalog.SwitchStorageDirectory(connection, transaction, id, stage, target, allowed);
            transaction.Commit();
        }
        if (stage.Threads.Length != 0) archive.NotifyStorageRelocation();
        work.SwitchCompletedStoragePaths(admission, stage.WorkUrls.ToHashSet(StringComparer.Ordinal),
            stage.Source, target, allowed, targetVolume, copiedWorkOriginals);
        publishBooru?.Invoke();
        publishImports?.Invoke();
        publishGallery?.Invoke();
        return new(publishTags?.Invoke(), publishQueue?.Invoke(), publishPersons?.Invoke(), galleryIssue,
            catalogIssues.Count == 0 ? null : string.Join(" ", catalogIssues));
    }

    private (string? Volume, IReadOnlyDictionary<string, RelocatedWorkOriginal> Originals) ReadVerifiedTarget(
        RelocationStage stage, string target)
    {
        Dictionary<string, RelocatedWorkOriginal> originals = new(StringComparer.Ordinal);
        if (stage.WorkUrls.Length == 0 && stage.Imports.Length == 0) return (null, originals);

        ProfileDirectoryIdentity identity = StorageRelocationPaths.DirectoryIdentity(target);
        if (identity.RelocationToken != stage.TargetIdentity)
            throw new IOException("The verified relocation directory changed.");
        using var root = identity.OpenMatchingDirectory(target);
        string? volume = readTargetVolume == null
            ? DownloadVolumeIdentity.Read(target, requireExistingDirectory: true) : readTargetVolume(target);
        StorageRelocationPaths.VerifyDirectory(target, stage.TargetIdentity);
        if (volume == null || stage.WorkUrls.Length == 0) return (volume, originals);

        // Read the exact manifest from the pinned target to distinguish requested names from published files.
        RelocationFile? copiedManifest = stage.Files.FirstOrDefault(file => file.Name == MediaStore.ManifestFileName)
            ?? stage.Files.FirstOrDefault(file => file.Name == MediaStore.LegacyManifestFileName);
        if (copiedManifest == null) return (volume, originals);
        var snapshot = MediaAssetReader.OpenInDirectoryAsync(target, root, CancellationToken.None).GetAwaiter().GetResult();
        if (snapshot.Status != MediaManifestStatus.Available
            || !string.Equals(snapshot.Generation, copiedManifest.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The copied manifest changed before the download references could be switched.");

        var files = stage.Files.ToDictionary(file => file.Name, StorageRelocationPaths.Comparer);
        var bindings = snapshot.AttachmentBindings.Values.ToLookup(binding => binding.AssetId, StringComparer.Ordinal);
        for (int offset = 0; offset < snapshot.Count; offset += 500)
            foreach (MediaAssetReference asset in snapshot.GetPage(offset, 500))
            {
                if (files.TryGetValue(Path.GetFileName(asset.Path), out var copied)
                    && copied.Length == asset.Length
                    && string.Equals(copied.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                    originals.Add(asset.AssetId, new(asset, bindings[asset.AssetId].Select(item => item.Reference).ToHashSet()));
            }

        StorageRelocationPaths.VerifyDirectory(target, stage.TargetIdentity);
        return (volume, originals);
    }

    internal string? FindProtection(RelocationStage stage, CancellationToken token)
    {
        string source = stage.Source;
        ProfileDirectoryIdentity identity = StorageRelocationPaths.DirectoryIdentity(source);
        var nameChecks = new Dictionary<string, bool>(StorageRelocationPaths.Comparer);
        RelocationReferences current = Read(token);
        if (current.Archives.Any(owner => NamesSource(owner.Directory))
            || current.Imports.Any(batch => NamesSource(batch.Directory))
            || current.Booru.Any(post => NamesSource(post.LocalPath))
            || current.ExternalRoots.Any(NamesSource)
            || current.ProfileRoots.Any(NamesSource))
            return "A live archive, catalog, transfer operation or folder source still references this directory.";
        if (current.Work.Any(entry => entry.Media.Any(media => NamesSource(media.DestinationPath) || NamesSource(media.LegacyPath))))
            return "A current durable transfer or retry still references this directory.";
        foreach (string manifest in new[] { MediaStore.ManifestFileName, ".ochan-manifest.json" })
            if (!stage.Files.Any(file => file.Name == manifest) && StorageRelocationPaths.Exists(Path.Combine(source, manifest)))
                return "An additional source manifest remains outside the verified copy.";
        using (lease.DrainDatabaseSessions())
        using (SqliteConnection connection = OpenArchive(SqliteOpenMode.ReadOnly))
        {
            string[] paths = QueryPaths(connection, null, """
                SELECT planned_path FROM archive_attachments WHERE planned_path IS NOT NULL
                UNION SELECT destination_path FROM media_decisions
                UNION SELECT legacy_path FROM media_decisions WHERE legacy_path IS NOT NULL;
                """, token);
            if (paths.Any(NamesSource)) return "A stored attachment or acquisition still references this directory.";
            // Prepared and committed merges may pin the old manifest generation even
            // when their own published folders are elsewhere.
            foreach (string roots in QueryPaths(connection, null, "SELECT roots_json FROM archive_media_merge_operations", token))
            {
                using JsonDocument document = JsonDocument.Parse(roots);
                if (document.RootElement.EnumerateArray().Any(root => NamesSource(root.GetProperty("Directory").GetString())))
                    return "A native media merge still references this directory.";
            }
        }
        if (HasDocumentReference(source, PrivateTagStore.FileName, "LocalOccurrences", "Directory", token)
            || HasDocumentReference(source, MediaPersonStore.FileName, "LocalOccurrences", "Directory", token)
            || HasDocumentReference(source, TagQueueStore.FileName, "Items", "Directory", token)
            || HasDocumentReference(source, "private-tags.v1.bak", "LocalOccurrences", "Directory", token))
            return "A local tag or tagging job still references this directory.";
        if (HasDocumentReference(source, ManualImportCatalogStore.FileName, "Batches", "Directory", token, backupOnly: true)
            || HasDocumentReference(source, BooruCatalogStore.FileName, "posts", "localPath", token, backupOnly: true)
            || HasDocumentReference(source, PrivateTagStore.PreKindBackupFileName, "LocalOccurrences", "Directory", token)
            || HasWorkBackupReference(source, token))
            return "A profile recovery copy still references this directory.";
        foreach (ProfileSnapshotEntry entry in ProfileSnapshotRequest.ReadStatus(lease.ProfileDirectory).Entries)
        {
            token.ThrowIfCancellationRequested();
            ProfileSnapshot snapshot = ProfileSnapshot.Read(entry.Path);
            if ((snapshot.ManagedMedia ?? []).Any(media => Overlap(source, media.Root))
                || snapshot.ExternalMedia is { } external && Overlap(source, external.Root)
                || snapshot.LegacyDownloads is { } downloads && Overlap(source, downloads)
                || snapshot.ExcludedMediaReferences?.Keys.Any(NamesSource) == true
                || SnapshotReferences(source, entry.Path, token))
                return "A profile snapshot can still reference this directory.";
        }
        return null;

        bool NamesSource(string? path)
        {
            if (path == null) return false;
            path = StorageRelocationPaths.Normalize(path);
            if (nameChecks.TryGetValue(path, out bool known)) return known;
            string recorded = path;
            bool referencesSource = Overlap(source, path);
            if (!referencesSource && ProfileSnapshot.FindLinkedEntry(path) is { } linked)
            {
                // Refuse to infer absence of an owner from an unresolved link.
                FileSystemInfo entry = (RegularProfileFile.GetEntryAttributes(linked) & FileAttributes.Directory) != 0
                    ? new DirectoryInfo(linked) : new FileInfo(linked);
                string target = entry.ResolveLinkTarget(returnFinalTarget: true)?.FullName
                    ?? throw new InvalidDataException("A linked reference could not be resolved for source release.");
                if (!StorageRelocationPaths.Exists(target))
                    throw new InvalidDataException("A linked reference has an unavailable target.");
                string suffix = Path.GetRelativePath(linked, path);
                path = StorageRelocationPaths.Normalize(Path.Combine(target, suffix == "." ? "" : suffix));
                referencesSource = Overlap(source, path);
            }
            if (!referencesSource)
                for (string? parent = path; parent != null; parent = Path.GetDirectoryName(parent))
                    if (identity.Matches(parent)) { referencesSource = true; break; }
            nameChecks[recorded] = referencesSource;
            return referencesSource;
        }
    }

    private bool HasDocumentReference(string source, string file, string collection, string field, CancellationToken token,
        bool backupOnly = false, string? profile = null)
    {
        foreach (string name in backupOnly ? new[] { file + ".bak" } : new[] { file, file + ".bak" })
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(profile ?? lease.ProfileDirectory, name);
            ProfileSnapshot.CheckProfileEntry(path);
            if (!StorageRelocationPaths.Exists(path)) continue;
            if (file == MediaPersonStore.FileName)
            {
                var persons = MediaPersonStore.ParseDocumentBytes(PrivateTagStore.ReadDocumentBytes(path));
                if (persons.LocalRegistry.Occurrences.Any(o => Overlap(source, StorageRelocationPaths.Normalize(o.Locator.Directory))))
                    return true;
                continue;
            }
            using FileStream stream = RegularProfileFile.OpenRead(path);
            if (stream.Length > 256L * 1024 * 1024) throw new InvalidDataException("A recovery document is too large to inspect.");
            if (ProfileManifest.HasUtf8Bom(stream)) stream.Position = 3;
            using JsonDocument document = ParseRecoveryDocument(stream);
            if (document.RootElement.TryGetProperty(collection, out JsonElement rows))
                foreach (JsonElement row in rows.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (row.TryGetProperty(field, out JsonElement value) && value.GetString() is { } recorded
                        && Overlap(source, StorageRelocationPaths.Normalize(recorded))) return true;
                }
        }
        return false;
    }

    private static JsonDocument ParseRecoveryDocument(FileStream stream)
    {
        long start = stream.Position;
        try { return JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false }); }
        finally { RegularProfileFile.CountLocalDiskRead(stream.Position - start); }
    }

    private bool HasWorkBackupReference(string source, CancellationToken token, string? profile = null,
        string file = "work-state.before-prune.sqlite")
    {
        string path = Path.Combine(profile ?? lease.ProfileDirectory, file);
        ProfileSnapshot.CheckProfileEntry(path);
        if (!StorageRelocationPaths.Exists(path)) return false;
        using (RegularProfileFile.OpenRead(path)) { }
        using SqliteConnection db = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadOnly);
        return QueryPaths(db, null, """
            SELECT target FROM work_media
            UNION SELECT json_extract(payload,'$.legacyPath') FROM work_media
            UNION SELECT json_extract(payload,'$.outputRoot') FROM work_resources;
            """, token).Any(value => Overlap(source, StorageRelocationPaths.Normalize(value)));
    }

    private bool SnapshotReferences(string source, string snapshot, CancellationToken token)
    {
        string profile = Path.Combine(snapshot, ProfileSnapshot.DataName);
        if (HasDocumentReference(source, BooruCatalogStore.FileName, "posts", "localPath", token, profile: profile)
            || HasDocumentReference(source, ManualImportCatalogStore.FileName, "Batches", "Directory", token, profile: profile)
            || HasDocumentReference(source, PrivateTagStore.FileName, "LocalOccurrences", "Directory", token, profile: profile)
            || HasDocumentReference(source, PrivateTagStore.PreKindBackupFileName, "LocalOccurrences", "Directory", token, profile: profile)
            || HasDocumentReference(source, MediaPersonStore.FileName, "LocalOccurrences", "Directory", token, profile: profile)
            || HasDocumentReference(source, TagQueueStore.FileName, "Items", "Directory", token, profile: profile)
            || HasWorkBackupReference(source, token, profile, "work-state.sqlite")
            || HasWorkBackupReference(source, token, profile)) return true;

        string path = Path.Combine(profile, "archive.db");
        ProfileSnapshot.CheckProfileEntry(path);
        if (!StorageRelocationPaths.Exists(path)) return false;
        using (RegularProfileFile.OpenRead(path)) { }
        using SqliteConnection db = ArchiveSql.OpenConnection(path, SqliteOpenMode.ReadOnly);
        int version = ArchiveSql.GetPragma(db, "user_version");
        using (SqliteCommand identity = db.CreateCommand())
        {
            identity.CommandText = "PRAGMA application_id";
            if (Convert.ToInt64(identity.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != ArchiveSql.ApplicationId)
                throw new InvalidDataException("A profile snapshot contains an unrecognized archive database.");
        }
        // Earlier archives recorded their primary directory only.
        string additional = version >= 3 ? " UNION SELECT directory FROM archive_media_directories" : "";
        return QueryPaths(db, null, """
            SELECT media_directory FROM archive_threads
            UNION SELECT planned_path FROM archive_attachments
            UNION SELECT destination_path FROM media_decisions
            UNION SELECT legacy_path FROM media_decisions
            """ + additional, token).Any(value => Overlap(source, StorageRelocationPaths.Normalize(value)));
    }

    private SqliteConnection OpenArchive(SqliteOpenMode mode)
    {
        // The caller owns the exclusive database drain through connection disposal.
        if (!lease.DatabaseGate.IsDrainingOnCurrentThread)
            throw new InvalidOperationException("Relocation requires exclusive database admission.");
        foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" })
            ProfileSnapshot.CheckProfileEntry(archive.DatabasePath + suffix);
        using (RegularProfileFile.OpenRead(archive.DatabasePath)) { }
        return ArchiveSql.OpenConnection(archive.DatabasePath, mode);
    }

    internal static bool Overlap(string a, string b) =>
        StorageRelocationPaths.Inside(a, b) || StorageRelocationPaths.Inside(b, a);

    private static string[] QueryPaths(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        CancellationToken token)
    {
        List<string> paths = new();
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, sql);
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            if (!rows.IsDBNull(0)) paths.Add(rows.GetString(0));
        }
        return paths.ToArray();
    }
}
