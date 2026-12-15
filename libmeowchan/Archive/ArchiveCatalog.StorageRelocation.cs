using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

public sealed partial class ArchiveCatalog
{
    private long _storageRelocationRevision;
    internal long StorageRelocationRevision => Volatile.Read(ref _storageRelocationRevision);
    internal void NotifyStorageRelocation() => Interlocked.Increment(ref _storageRelocationRevision);

    internal System.Threading.Tasks.Task<string> ResolveRelocatedDirectoryAsync(ResourceId id, string directory,
        CancellationToken cancellationToken = default) =>
        ReadAsync(connection => RelocatedRegistrationDirectory(connection, null, id, directory), cancellationToken);

    private static CapturedPost KeepRelocatedAttachmentPaths(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, CapturedPost previous, CapturedPost next)
    {
        if (previous.Attachments is not { Count: > 0 } old || next.Attachments is not { Count: > 0 } observed) return next;
        var byPosition = old.ToDictionary(attachment => attachment.Position);
        CapturedAttachment[]? changed = null;
        for (int i = 0; i < observed.Count; i++)
        {
            CapturedAttachment attachment = observed[i];
            if (attachment.PlannedPath is not { } oldPath || !byPosition.TryGetValue(attachment.Position, out var saved)
                || saved.PlannedPath is not { } newPath || oldPath == newPath
                || saved.MediaId != attachment.MediaId || saved.Variant != attachment.Variant || saved.Url != attachment.Url
                || saved.AttachmentRevisionKey != attachment.AttachmentRevisionKey
                || Path.GetFileName(oldPath) != Path.GetFileName(newPath)
                || Path.GetDirectoryName(oldPath) is not { } oldDirectory
                || RelocatedRegistrationDirectory(connection, transaction, id, oldDirectory) != Path.GetDirectoryName(newPath)) continue;
            (changed ??= observed.ToArray())[i] = attachment with { PlannedPath = newPath };
        }
        return changed == null ? next : next with { Attachments = Array.AsReadOnly(changed) };
    }

    // Receipts are consulted when a restored watch submits its previously assigned
    // directory. They are separate from archive_media_directories, the live inventory.
    internal static void EnsureStorageRelocationSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
            CREATE TABLE IF NOT EXISTS storage_relocation_directories (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL,
                previous TEXT NOT NULL, current TEXT NOT NULL,
                PRIMARY KEY(source,board,thread,previous),
                FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread) ON DELETE CASCADE);
            """);
        command.ExecuteNonQuery();
    }

    private static string RelocatedRegistrationDirectory(SqliteConnection connection, SqliteTransaction? transaction,
        ResourceId id, string directory)
    {
        using SqliteCommand lookup = ArchiveSql.Command(connection, transaction, """
            SELECT current FROM storage_relocation_directories
            WHERE source=$source AND board=$board AND thread=$thread AND previous=$path;
            """);
        ArchiveSql.AddId(lookup, id);
        lookup.Parameters.AddWithValue("$path", directory);
        return lookup.ExecuteScalar() as string ?? directory;
    }

    internal static void SwitchStorageDirectory(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, RelocationStage stage, string destination, IReadOnlySet<string> names)
    {
        string source = stage.Source;
        // The switch (including replay) uses a verified copy. Transfer only proof
        // for its exact source identity and manifest, before deleting the old directory row.
        RelocationFile? manifest = stage.Files.FirstOrDefault(file => file.Name == MediaStore.ManifestFileName)
            ?? stage.Files.FirstOrDefault(file => file.Name == ".ochan-manifest.json");
        connection.CreateFunction("relocated_media_path", (string? path) =>
        {
            if (path == null || !Path.IsPathFullyQualified(path)) return path;
            string full = Path.GetFullPath(path);
            string name = Path.GetFileName(full);
            return StorageRelocationPaths.Equal(Path.GetDirectoryName(full), source) && names.Contains(name)
                ? Path.Combine(destination, name) : path;
        });
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
            UPDATE archive_threads SET media_directory=CASE WHEN media_directory=$old THEN $new ELSE media_directory END,
                revision=revision+1
                WHERE source=$source AND board=$board AND thread=$thread AND
                    (media_directory=$old OR EXISTS(SELECT 1 FROM archive_media_directories AS d
                    WHERE d.source=$source AND d.board=$board AND d.thread=$thread AND d.directory=$old));
            INSERT INTO archive_media_directories(source,board,thread,directory)
                SELECT source,board,thread,$new FROM archive_media_directories
                WHERE source=$source AND board=$board AND thread=$thread AND directory=$old ON CONFLICT DO NOTHING;
            INSERT INTO archive_export_media_registrations(source,board,thread,directory,directory_identity,manifest_generation)
                SELECT source,board,thread,$new,$targetIdentity,manifest_generation FROM archive_export_media_registrations
                WHERE source=$source AND board=$board AND thread=$thread AND directory=$old
                    AND directory_identity=$sourceIdentity AND manifest_generation=$generation ON CONFLICT DO NOTHING;
            DELETE FROM archive_media_directories
                WHERE source=$source AND board=$board AND thread=$thread AND directory=$old;
            UPDATE archive_attachments SET planned_path=relocated_media_path(planned_path)
                WHERE source=$source AND board=$board AND thread=$thread AND planned_path IS NOT relocated_media_path(planned_path);
            UPDATE media_decisions SET destination_path=relocated_media_path(destination_path),
                legacy_path=relocated_media_path(legacy_path)
                WHERE source_id=$source AND board_id=$board AND thread_id=$thread AND
                    (destination_path IS NOT relocated_media_path(destination_path) OR legacy_path IS NOT relocated_media_path(legacy_path));
            UPDATE storage_relocation_directories SET current=$new
                WHERE source=$source AND board=$board AND thread=$thread AND current=$old;
            INSERT INTO storage_relocation_directories(source,board,thread,previous,current)
                SELECT $source,$board,$thread,$old,$new FROM archive_threads
                WHERE source=$source AND board=$board AND thread=$thread
                ON CONFLICT(source,board,thread,previous) DO UPDATE SET current=excluded.current;
            """);
        ArchiveSql.AddId(command, id);
        command.Parameters.AddWithValue("$old", source);
        command.Parameters.AddWithValue("$new", destination);
        command.Parameters.AddWithValue("$sourceIdentity", stage.SourceIdentity);
        command.Parameters.AddWithValue("$targetIdentity", stage.TargetIdentity);
        command.Parameters.AddWithValue("$generation", (object?)manifest?.Sha256.ToLowerInvariant() ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
