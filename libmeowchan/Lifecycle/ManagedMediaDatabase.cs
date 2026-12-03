using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Lifecycle;

internal enum ManagedMediaLegacyState { None, TrashV1, TrashAndCompressionV2, Unrecognized }

internal static class ManagedMediaDatabase
{
    internal const string FileName = "managed-media.sqlite";
    internal const int NewDatabasePageSize = 4096;
    internal const string LegacyFileName = "library-lifecycle.db";
    internal const int Version = 1;
    internal const int ApplicationId = 0x4D434D4D;
    private const int LegacyApplicationId = 0x4D434C43;
    private const string StagingPrefix = ".managed-media.sqlite.pending-";
    private const string ProfileTable = """
        CREATE TABLE managed_profile (
            singleton INTEGER PRIMARY KEY CHECK(singleton=1), profile_id TEXT NOT NULL CHECK(length(profile_id)=32)
        ) STRICT
        """;
    private const string ImportsTable = """
        CREATE TABLE managed_imports (
            id TEXT PRIMARY KEY NOT NULL CHECK(length(id)=32), request_hash TEXT NOT NULL CHECK(length(request_hash)=64)
        ) STRICT
        """;
    private const string MediaTable = """
        CREATE TABLE managed_media (
            id TEXT PRIMARY KEY NOT NULL REFERENCES managed_imports(id),
            display_name TEXT NOT NULL CHECK(length(display_name) BETWEEN 1 AND 255),
            media_type TEXT NOT NULL CHECK(length(media_type) BETWEEN 1 AND 127),
            source_reference TEXT CHECK(length(source_reference) BETWEEN 1 AND 2048),
            sha256 TEXT NOT NULL CHECK(length(sha256)=64),
            original_length INTEGER NOT NULL CHECK(original_length BETWEEN 1 AND 33554432),
            payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 33554432),
            codec INTEGER NOT NULL CHECK(codec IN (0,1)),
            revision INTEGER NOT NULL CHECK(revision>0), trashed INTEGER NOT NULL CHECK(trashed IN (0,1)),
            imported_at INTEGER NOT NULL,
            CHECK(codec=0 AND length(payload)=original_length OR codec=1 AND length(payload)<original_length)
        ) STRICT
        """;
    private static readonly Dictionary<string, string> Schema = new(StringComparer.Ordinal)
    {
        ["managed_profile"] = ProfileTable, ["managed_imports"] = ImportsTable, ["managed_media"] = MediaTable
    };

    internal static SqliteConnection? Open(string profile, bool write)
    {
        string path = Path.Combine(profile, FileName);
        if (!RegularProfileFile.HasSqliteApplicationId(path, ApplicationId))
        {
            if (Exists(path) || Exists(path + "-journal") || Exists(path + "-wal") || Exists(path + "-shm"))
                throw new InvalidDataException("The managed media database name is already in use.");
            return null;
        }
        if (ReadHeader(path) != (ApplicationId, Version)) throw Invalid();
        bool hotJournal = CheckSidecars(path);
        Guid owner = ProfileInstanceIdentity.TryRead(profile)?.Id ?? throw Invalid();
        SqliteConnection db = OpenFile(path, write || hotJournal ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly);
        try
        {
            if (Number(db, "PRAGMA application_id") != ApplicationId || Number(db, "PRAGMA user_version") != Version
                || Number(db, "PRAGMA auto_vacuum") is not (1 or 2)
                || !string.Equals(Scalar(db, "PRAGMA journal_mode") as string, "delete", StringComparison.OrdinalIgnoreCase))
                throw Invalid();
            RequireSchema(db);
            if (Scalar(db, "SELECT profile_id FROM managed_profile WHERE singleton=1") is not string id
                || id != owner.ToString("N"))
                throw new InvalidDataException("The managed media database belongs to another profile.");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal static void Create(ProfileLease lease, Guid owner, Action? checkSpaceBeforeCommit = null)
    {
        string path = Path.Combine(lease.ProfileDirectory, FileName);
        if (CheckSidecars(path)) throw Invalid();
        string staging = Path.Combine(lease.ProfileDirectory, StagingPrefix + Guid.NewGuid().ToString("N"));
        bool created = false;
        try
        {
            FileStreamOptions createFile = new() { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) createFile.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (new FileStream(staging, createFile)) { created = true; }
            using (SqliteConnection db = OpenFile(staging, SqliteOpenMode.ReadWrite))
            {
                using SqliteCommand setup = db.CreateCommand();
                setup.CommandText = FormattableString.Invariant($"PRAGMA page_size={NewDatabasePageSize}; PRAGMA auto_vacuum=INCREMENTAL;");
                setup.ExecuteNonQuery();
                using SqliteTransaction tx = db.BeginTransaction();
                using SqliteCommand command = db.CreateCommand();
                command.Transaction = tx;
                command.CommandText = FormattableString.Invariant($"""
                    PRAGMA application_id={ApplicationId};
                    PRAGMA user_version={Version};
                    {ProfileTable};
                    {ImportsTable};
                    {MediaTable};
                    INSERT INTO managed_profile VALUES(1,$owner);
                    """);
                command.Parameters.AddWithValue("$owner", owner.ToString("N"));
                command.ExecuteNonQuery();
                checkSpaceBeforeCommit?.Invoke();
                tx.Commit();
            }
            lease.EnsureDirectoryIdentity();
            if (CheckSidecars(path)) throw Invalid();
            File.Move(staging, path, overwrite: false);
        }
        finally
        {
            // Only a name created by this invocation is eligible for cleanup.
            if (created)
            {
                lease.EnsureDirectoryIdentity();
                File.Delete(staging);
            }
        }
    }

    internal static void PrepareProfileCopy(string profile, bool recover)
    {
        string path = Path.Combine(profile, FileName);
        if (!RegularProfileFile.HasSqliteApplicationId(path, ApplicationId)) return;
        if (!recover && CheckSidecars(path))
            throw new InvalidDataException("Open the managed media profile to recover its database before copying it.");
        using (Open(profile, write: false)) { }
        if (CheckSidecars(path))
            throw new InvalidDataException("The managed media rollback journal is still present.");
    }

    internal static bool IsStagingFile(string name, string path, FileStream file)
    {
        if (!name.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        ReadOnlySpan<char> id = name.AsSpan(StagingPrefix.Length);
        bool journal = id.EndsWith("-journal", StringComparison.OrdinalIgnoreCase);
        if (journal) id = id[..^8];
        return Guid.TryParseExact(id, "N", out _) && (journal
            ? RegularProfileFile.HasSqliteApplicationId(path[..^8], ApplicationId)
            : RegularProfileFile.HasSqliteApplicationId(file, ApplicationId));
    }

    internal static ManagedMediaLegacyState ReadLegacyState(string profile)
    {
        string path = Path.Combine(profile, LegacyFileName);
        try
        {
            if (ReadHeader(path) is not { } header) return ManagedMediaLegacyState.None;
            if (header.Application != LegacyApplicationId || header.Version is not (1 or 2) || CheckSidecars(path))
                return ManagedMediaLegacyState.Unrecognized;
            using SqliteConnection db = OpenFile(path, SqliteOpenMode.ReadOnly);
            string[] tables = Tables(db);
            if (!tables.Contains("trash_entries", StringComparer.Ordinal) || !tables.Contains("trash_preferences", StringComparer.Ordinal))
                return ManagedMediaLegacyState.Unrecognized;
            if (!Columns(db, "trash_entries").SequenceEqual(
                ["id", "owner_source", "owner_board", "owner_thread", "root", "relative_directory", "asset_id", "file_name",
                 "display_name", "sha256", "byte_length", "deleted_at", "expires_at", "phase"])
                || !Columns(db, "trash_preferences").SequenceEqual(["id", "retention_days"]))
                return ManagedMediaLegacyState.Unrecognized;
            if (header.Version == 1 && tables.Length == 2) return ManagedMediaLegacyState.TrashV1;
            if (header.Version == 2 && tables.Length == 3 && tables.Contains("compression_backups", StringComparer.Ordinal)
                && Columns(db, "compression_backups").SequenceEqual(
                ["id", "owner_source", "owner_board", "owner_thread", "batch_id", "item_id", "root", "relative_directory",
                 "asset_id", "file_name", "pack_file_name", "sha256", "byte_length", "pack_length", "owner_bytes", "created_at", "phase"]))
                return ManagedMediaLegacyState.TrashAndCompressionV2;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException) { }
        return ManagedMediaLegacyState.Unrecognized;
    }

    // Before allowing SQLite to run hot-journal recovery, verify the filename is
    // an ordinary app DB of this format. An inherited arbitrary file is kept.
    private static (int Application, int Version)? ReadHeader(string path)
    {
        ProfileSnapshot.CheckProfileEntry(path);
        try
        {
            using FileStream stream = RegularProfileFile.OpenRead(path);
            Span<byte> header = stackalloc byte[100];
            if (!RegularProfileFile.HasSingleLink(stream.SafeFileHandle)
                || stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length
                || !header.StartsWith("SQLite format 3\0"u8) || header[18] != 1 || header[19] != 1)
                throw Invalid();
            return (BinaryPrimitives.ReadInt32BigEndian(header[68..]), BinaryPrimitives.ReadInt32BigEndian(header[60..]));
        }
        catch (FileNotFoundException) { return null; }
    }

    private static bool CheckSidecars(string path)
    {
        if (Exists(path + "-wal") || Exists(path + "-shm")) throw Invalid();
        string journal = path + "-journal";
        ProfileSnapshot.CheckProfileEntry(journal);
        try
        {
            using FileStream stream = RegularProfileFile.OpenRead(journal);
            if (!RegularProfileFile.HasSingleLink(stream.SafeFileHandle)) throw Invalid();
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    private static bool Exists(string path)
    {
        try { _ = RegularProfileFile.GetEntryAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
    }

    private static SqliteConnection OpenFile(string path, SqliteOpenMode mode)
    {
        SqliteConnection db = new(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, Cache = SqliteCacheMode.Private, ForeignKeys = true, DefaultTimeout = 5
        }.ToString());
        try
        {
            db.Open();
            using SqliteCommand options = db.CreateCommand();
            options.CommandText = mode == SqliteOpenMode.ReadOnly ? "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;"
                : "PRAGMA trusted_schema=OFF; PRAGMA synchronous=EXTRA; PRAGMA secure_delete=ON; PRAGMA cache_spill=OFF;";
            options.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static void RequireSchema(SqliteConnection db)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT type,name,sql FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
        using SqliteDataReader entries = command.ExecuteReader();
        int count = 0;
        while (entries.Read())
        {
            if (entries.GetString(0) != "table" || !Schema.TryGetValue(entries.GetString(1), out string? sql)
                || entries.IsDBNull(2) || NormalizeLines(entries.GetString(2)) != NormalizeLines(sql))
                throw Invalid();
            count++;
        }
        if (count != Schema.Count) throw Invalid();
    }

    private static string NormalizeLines(string sql) => sql.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string[] Tables(SqliteConnection db) =>
        ReadNames(db, "SELECT name FROM sqlite_schema WHERE type='table' AND name NOT GLOB 'sqlite_*'", 0);

    private static string[] Columns(SqliteConnection db, string table) =>
        ReadNames(db, "PRAGMA table_info(" + table + ")", 1);

    private static string[] ReadNames(SqliteConnection db, string sql, int ordinal)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader rows = command.ExecuteReader();
        List<string> names = new();
        while (rows.Read()) names.Add(rows.GetString(ordinal));
        return names.ToArray();
    }

    private static long Number(SqliteConnection db, string sql) =>
        Convert.ToInt64(Scalar(db, sql), CultureInfo.InvariantCulture);

    private static object? Scalar(SqliteConnection db, string sql)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static InvalidDataException Invalid() => new("The managed media database has an unknown or damaged format.");
}
