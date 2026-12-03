using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Storage;

/// <summary>Profile journal for explicitly authorized legacy-file moves. It owns metadata, never file paths supplied by callers.</summary>
internal sealed class LegacyTrashStore(ProfileLease lease)
{
    internal const string FileName = "legacy-media-trash.db";
    private const int ApplicationId = 0x4D434C54;
    private const int SchemaVersion = 1;

    private string DatabasePath => Path.Combine(lease.ProfileDirectory, FileName);

    internal IReadOnlyList<LegacyTrashEntry> Read() => lease.RunExclusive<IReadOnlyList<LegacyTrashEntry>>(() =>
    {
        using SqliteConnection? db = Open(DatabasePath, create: false, readOnly: false);
        if (db == null) return Array.Empty<LegacyTrashEntry>();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT id,original_path,phase,entry_json FROM legacy_trash WHERE phase<>$purged ORDER BY ordinal DESC";
        command.Parameters.AddWithValue("$purged", (int)LegacyTrashPhase.Purged);
        using SqliteDataReader rows = command.ExecuteReader();
        List<LegacyTrashEntry> entries = new();
        while (rows.Read()) entries.Add(ReadEntry(rows));
        return entries.AsReadOnly();
    });

    internal LegacyTrashEntry? FindByOriginalPath(string absolutePath) => lease.RunExclusive(() =>
        Find(DatabasePath, absolutePath));

    internal static LegacyTrashEntry? FindByOriginalPath(string profileDirectory, string absolutePath) =>
        Find(Path.Combine(ProfileLease.NormalizeDirectory(profileDirectory), FileName), absolutePath);

    internal static IReadOnlySet<string> ReadReservedPaths(string profileDirectory, string? directory = null)
    {
        string path = Path.Combine(ProfileLease.NormalizeDirectory(profileDirectory), FileName);
        using SqliteConnection? db = Open(path, create: false, readOnly: true);
        if (db == null) return FrozenSet<string>.Empty;
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = directory == null ? "SELECT original_path FROM legacy_trash"
            : "SELECT original_path FROM legacy_trash WHERE original_directory=$directory";
        if (directory != null) command.Parameters.AddWithValue("$directory", Key(ProfileLease.NormalizeDirectory(directory)));
        using SqliteDataReader rows = command.ExecuteReader();
        var paths = new List<string>();
        while (rows.Read())
        {
            string originalPath = rows.GetString(0);
            if (!Path.IsPathFullyQualified(originalPath)) throw new InvalidDataException("Invalid reserved legacy path.");
            paths.Add(originalPath);
        }
        return paths.ToFrozenSet(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    private static LegacyTrashEntry? Find(string databasePath, string absolutePath)
    {
        using SqliteConnection? db = Open(databasePath, create: false, readOnly: true);
        if (db == null) return null;
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT id,original_path,phase,entry_json FROM legacy_trash WHERE original_path=$path";
        command.Parameters.AddWithValue("$path", Key(absolutePath));
        using SqliteDataReader row = command.ExecuteReader();
        return row.Read() ? ReadEntry(row) : null;
    }

    private static LegacyTrashEntry ReadEntry(SqliteDataReader row)
    {
        LegacyTrashEntry entry = JsonSerializer.Deserialize<LegacyTrashEntry>(row.GetString(3))
            ?? throw new InvalidDataException("Invalid legacy trash journal entry.");
        Validate(entry);
        if (entry.Id.ToString("N") != row.GetString(0) || Key(entry.OriginalPath) != row.GetString(1) || (int)entry.Phase != row.GetInt32(2))
            throw new InvalidDataException("Inconsistent legacy trash journal entry.");
        return entry;
    }

    internal void Insert(LegacyTrashEntry entry)
    {
        Validate(entry);
        Edit("INSERT INTO legacy_trash(id,original_path,original_directory,phase,entry_json) VALUES ($id,$path,$directory,$phase,$entry)",
            ("$id", entry.Id.ToString("N")), ("$path", Key(entry.OriginalPath)), ("$phase", (int)entry.Phase),
            ("$directory", Key(entry.Snapshot.Original.AbsoluteDirectory)),
            ("$entry", JsonSerializer.Serialize(entry)));
    }

    internal void Update(LegacyTrashEntry previous, LegacyTrashEntry next)
    {
        Validate(next);
        Edit("UPDATE legacy_trash SET phase=$phase,entry_json=$entry WHERE id=$id AND phase=$oldPhase",
            ("$phase", (int)next.Phase), ("$entry", JsonSerializer.Serialize(next)),
            ("$id", previous.Id.ToString("N")), ("$oldPhase", (int)previous.Phase));
    }

    internal void Remove(LegacyTrashEntry entry) => Edit("DELETE FROM legacy_trash WHERE id=$id AND phase=$phase",
        ("$id", entry.Id.ToString("N")), ("$phase", (int)entry.Phase));

    private void Edit(string sql, params (string Name, object Value)[] parameters)
    {
        lease.EnsureDirectoryIdentity();
        using SqliteConnection db = Open(DatabasePath, create: true, readOnly: false)!;
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("The legacy trash entry changed.");
    }

    private static SqliteConnection? Open(string path, bool create, bool readOnly)
    {
        foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" }) ProfileSnapshot.CheckProfileEntry(path + suffix);
        bool exists;
        try { using FileStream file = RegularProfileFile.OpenRead(path); exists = true; }
        catch (FileNotFoundException) { exists = false; }
        if (!exists && !create) return null;

        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : exists ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        try
        {
            db.Open();
            using SqliteCommand command = db.CreateCommand();
            if (!readOnly)
            {
                command.CommandText = "PRAGMA synchronous=FULL;";
                command.ExecuteNonQuery();
            }
            command.CommandText = "PRAGMA application_id";
            int application = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            command.CommandText = "PRAGMA user_version";
            int version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (application == ApplicationId && version == SchemaVersion) return db;
            if (application != 0 || version != 0) throw new InvalidDataException("Unknown legacy trash journal version.");
            command.CommandText = "SELECT count(*) FROM sqlite_schema";
            if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                throw new InvalidDataException("Unknown legacy trash journal owner.");
            if (!create) { db.Dispose(); return null; }

            using SqliteTransaction transaction = db.BeginTransaction();
            command.Transaction = transaction;
            command.CommandText = FormattableString.Invariant($"""
                PRAGMA application_id={ApplicationId};
                PRAGMA user_version={SchemaVersion};
                CREATE TABLE legacy_trash (
                    ordinal INTEGER PRIMARY KEY,
                    id TEXT NOT NULL UNIQUE,
                    original_path TEXT NOT NULL UNIQUE,
                    original_directory TEXT NOT NULL,
                    phase INTEGER NOT NULL CHECK(phase BETWEEN 0 AND 7),
                    entry_json TEXT NOT NULL
                );
                CREATE INDEX legacy_trash_directory ON legacy_trash(original_directory);
                """);
            command.ExecuteNonQuery();
            transaction.Commit();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static string Key(string path) => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? path.ToUpperInvariant() : path;

    private static void Validate(LegacyTrashEntry entry)
    {
        if (entry.Id == Guid.Empty || entry.Snapshot == null || string.IsNullOrWhiteSpace(entry.OwnerRevision)
            || entry.References.IsDefault || !Enum.IsDefined(entry.Phase)
            || !Enum.IsDefined(entry.RecoveryReason) || (entry.Phase is not (LegacyTrashPhase.RecoveryRequired or LegacyTrashPhase.Returning)
                && (entry.RecoveryReason != LegacyTrashRecoveryReason.None || entry.Displaced != null))
            || (entry.Phase is not (LegacyTrashPhase.Preparing or LegacyTrashPhase.RecoveryRequired)
                && string.IsNullOrWhiteSpace(entry.StageIdentity)))
            throw new InvalidDataException("Invalid legacy trash journal entry.");
        LegacyTrashService.ValidateSnapshot(entry.Snapshot);
        LegacyTrashService.ValidateRecovery(entry);
    }
}
