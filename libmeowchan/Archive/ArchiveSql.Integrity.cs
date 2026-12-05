using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal static partial class ArchiveSql
{
    internal static void CreateIntegritySchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        AddColumn("archive_attachments", "expected_sha1");
        AddColumn("archive_attachments", "provider_size_hint_json");
        AddColumn("media_decisions", "expected_sha1");
        AddColumn("media_decisions", "provider_size_hint_json");
        AddColumn("archive_attachments", "expected_sha256");
        AddColumn("archive_attachments", "attachment_revision_key");
        AddColumn("media_decisions", "expected_sha256");
        AddColumn("media_decisions", "acquisition_revision_key");
        AddColumn("media_decisions", "attachment_references_json");

        void AddColumn(string table, string column)
        {
            HashSet<string> existing = new(StringComparer.Ordinal);
            using (SqliteCommand columns = Command(connection, transaction, "PRAGMA table_info(" + table + ")"))
            using (SqliteDataReader reader = columns.ExecuteReader())
                while (reader.Read()) existing.Add(reader.GetString(1));
            if (existing.Contains(column)) return;
            using SqliteCommand add = Command(connection, transaction, "ALTER TABLE " + table + " ADD COLUMN " + column + " TEXT");
            add.ExecuteNonQuery();
        }
    }

    internal static string AttachmentDimensionsColumns(SqliteConnection connection, SqliteTransaction? transaction)
        => AttachmentDimensionsColumns(GetPragma(connection, "user_version", transaction));

    internal static string AttachmentDimensionsColumns(int version)
        => version >= 13 ? ",width,height" : ",NULL,NULL";

    internal static string AttachmentIntegrityColumns(SqliteConnection connection, SqliteTransaction? transaction)
        => AttachmentIntegrityColumns(GetPragma(connection, "user_version", transaction));

    internal static string AttachmentIntegrityColumns(int version)
        => (version >= 4 ? ",expected_sha256,attachment_revision_key" : ",NULL,NULL")
            + ExtensionIntegrityColumns(version);

    internal static string CandidateIntegrityColumns(SqliteConnection connection, SqliteTransaction? transaction)
        => CandidateIntegrityColumns(GetPragma(connection, "user_version", transaction));

    internal static string CandidateIntegrityColumns(int version)
        => (version >= 4
            ? ",expected_sha256,acquisition_revision_key,attachment_references_json" : ",NULL,NULL,NULL")
            + ExtensionIntegrityColumns(version);

    private static string ExtensionIntegrityColumns(int version)
        => version >= 5 ? ",expected_sha1,provider_size_hint_json" : ",NULL,NULL";

    internal static string? WriteSizeHint(MediaProviderSizeHint? hint)
    {
        MediaIntegrityValidation.ValidateSizeHint(hint);
        return hint == null ? null : JsonSerializer.Serialize(hint);
    }
    internal static MediaProviderSizeHint? ReadSizeHint(string? json)
    {
        if (json == null) return null;
        try
        {
            MediaProviderSizeHint hint = JsonSerializer.Deserialize<MediaProviderSizeHint>(json)
                ?? throw new InvalidDataException("A provider size hint contains null.");
            MediaIntegrityValidation.ValidateSizeHint(hint);
            return hint;
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid provider size hint.", error); }
    }
}
