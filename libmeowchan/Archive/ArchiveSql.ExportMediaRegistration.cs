using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal sealed record ArchiveExportMediaRegistration(string DirectoryIdentity, string ManifestGeneration);

internal static partial class ArchiveSql
{
    // Older catalogs have paths but no proof of the directory originally registered at those paths.
    internal static void EnsureExportMediaRegistrationSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = Command(connection, transaction, """
            CREATE TABLE IF NOT EXISTS archive_export_media_registrations (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, directory TEXT NOT NULL,
                directory_identity TEXT NOT NULL, manifest_generation TEXT NOT NULL,
                PRIMARY KEY(source,board,thread,directory),
                FOREIGN KEY(source,board,thread,directory) REFERENCES archive_media_directories(source,board,thread,directory)
                    ON DELETE CASCADE);
            """);
        command.ExecuteNonQuery();
    }

    internal static bool HasExportMediaRegistrationSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE type='table' AND name='archive_export_media_registrations');
            """);
        return command.ExecuteScalar() is 1L;
    }

    internal static void WriteExportMediaRegistration(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, string directory, ArchiveExportMediaRegistration registration)
    {
        using SqliteCommand command = Command(connection, transaction, """
            INSERT INTO archive_export_media_registrations(source,board,thread,directory,directory_identity,manifest_generation)
            VALUES($source,$board,$thread,$directory,$identity,$generation);
            """);
        AddId(command, id);
        command.Parameters.AddWithValue("$directory", directory);
        command.Parameters.AddWithValue("$identity", registration.DirectoryIdentity);
        command.Parameters.AddWithValue("$generation", registration.ManifestGeneration);
        command.ExecuteNonQuery();
    }

    internal static Dictionary<string, ArchiveExportMediaRegistration> ReadExportMediaRegistrations(SqliteConnection connection,
        SqliteTransaction transaction, ResourceId id, CancellationToken token)
    {
        using SqliteCommand command = Command(connection, transaction, """
            SELECT directory,directory_identity,manifest_generation FROM archive_export_media_registrations
            WHERE source=$source AND board=$board AND thread=$thread ORDER BY directory;
            """);
        AddId(command, id);
        using SqliteDataReader rows = command.ExecuteReader();
        var registrations = new Dictionary<string, ArchiveExportMediaRegistration>(StringComparer.Ordinal);
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            registrations.Add(rows.GetString(0), new(rows.GetString(1), rows.GetString(2)));
        }
        return registrations;
    }
}
