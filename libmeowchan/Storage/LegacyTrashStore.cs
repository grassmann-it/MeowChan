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
internal sealed partial class LegacyTrashStore(ProfileLease lease)
{
    internal const string FileName = "legacy-media-trash.db";
    private const int ApplicationId = 0x4D434C54;
    private const int SchemaVersion = 2;

    private string DatabasePath => Path.Combine(lease.ProfileDirectory, FileName);

    internal IReadOnlyList<LegacyTrashEntry> Read() => lease.RunExclusive<IReadOnlyList<LegacyTrashEntry>>(() =>
    {
        lease.EnsureDirectoryIdentity();
        using SqliteConnection? db = Open(DatabasePath, migrate: false, readOnly: false, out bool bound);
        if (db == null || !bound) return Array.Empty<LegacyTrashEntry>();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT id,original_path,phase,entry_json FROM legacy_trash
            WHERE owner_profile=$profile AND phase<>$purged ORDER BY ordinal DESC
            """;
        command.Parameters.AddWithValue("$profile", ProfileOwner(lease.ProfileDirectory));
        command.Parameters.AddWithValue("$purged", (int)LegacyTrashPhase.Purged);
        using SqliteDataReader rows = command.ExecuteReader();
        List<LegacyTrashEntry> entries = new();
        while (rows.Read()) entries.Add(ReadEntry(rows));
        return entries.AsReadOnly();
    });

    internal LegacyTrashEntry? FindByOriginalPath(string absolutePath) => lease.RunExclusive(() =>
        FindByOriginalPath(lease.ProfileDirectory, absolutePath));

    internal static LegacyTrashEntry? FindByOriginalPath(string profileDirectory, string absolutePath)
    {
        string path = Path.Combine(ProfileLease.NormalizeDirectory(profileDirectory), FileName);
        using SqliteConnection? db = Open(path, migrate: false, readOnly: true, out bool bound);
        if (db == null || !bound) return null;
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT id,original_path,phase,entry_json FROM legacy_trash WHERE original_path=$path AND owner_profile=$profile
            """;
        command.Parameters.AddWithValue("$path", Key(absolutePath));
        command.Parameters.AddWithValue("$profile", ProfileOwner(profileDirectory));
        using SqliteDataReader row = command.ExecuteReader();
        return row.Read() ? ReadEntry(row) : null;
    }

    internal void RequireUnreserved(string absolutePath) => lease.RunExclusive(() =>
    {
        using SqliteConnection? db = Open(DatabasePath, migrate: false, readOnly: true, out _);
        if (db != null)
        {
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = "SELECT 1 FROM legacy_trash WHERE original_path=$path";
            command.Parameters.AddWithValue("$path", Key(absolutePath));
            if (command.ExecuteScalar() != null) throw new LegacyTrashRecoveryRequiredException();
        }
        return true;
    });

    internal static IReadOnlySet<string> ReadReservedPaths(string profileDirectory, string? directory = null)
    {
        string path = Path.Combine(ProfileLease.NormalizeDirectory(profileDirectory), FileName);
        // Reservations carry over to copies so their producers leave the original names alone.
        // They confer no access to the staged file.
        using SqliteConnection? db = Open(path, migrate: false, readOnly: true, out _);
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

    internal static void PrepareProfileCopy(string profile)
    {
        string path = Path.Combine(profile, FileName);
        // A legacy profile can contain an unrelated file at the same name.
        // Let the regular snapshot inventory retain it as ordinary profile data.
        if (!RegularProfileFile.HasSqliteApplicationId(path, ApplicationId)) return;
        if (SidecarExists(path + "-journal"))
            throw new InvalidDataException("Open the legacy media recycle bin to recover its journal before copying this profile.");
        using SqliteConnection? db = Open(path, migrate: false, readOnly: true, out bool bound);
        if (db == null || !bound) return;
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT id,original_path,phase,entry_json FROM legacy_trash
            WHERE owner_profile=$profile AND phase NOT IN ($preparing,$parked,$purged)
            """;
        command.Parameters.AddWithValue("$profile", ProfileOwner(profile));
        command.Parameters.AddWithValue("$preparing", (int)LegacyTrashPhase.Preparing);
        command.Parameters.AddWithValue("$parked", (int)LegacyTrashPhase.Parked);
        command.Parameters.AddWithValue("$purged", (int)LegacyTrashPhase.Purged);
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            LegacyTrashEntry entry = ReadEntry(rows);
            if (entry.Phase != LegacyTrashPhase.RecoveryRequired
                || entry.RecoveryReason is not (LegacyTrashRecoveryReason.Returned or LegacyTrashRecoveryReason.MismatchReturned))
                throw new InvalidDataException("Resolve unfinished legacy media moves before copying this profile.");
        }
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
        Edit("""
            INSERT INTO legacy_trash(id,original_path,original_directory,phase,entry_json,owner_profile)
            VALUES ($id,$path,$directory,$phase,$entry,$profile)
            """,
            ("$id", entry.Id.ToString("N")), ("$path", Key(entry.OriginalPath)), ("$phase", (int)entry.Phase),
            ("$directory", Key(entry.Snapshot.Original.AbsoluteDirectory)),
            ("$entry", JsonSerializer.Serialize(entry)));
    }

    internal void Update(LegacyTrashEntry previous, LegacyTrashEntry next)
    {
        Validate(next);
        Edit("UPDATE legacy_trash SET phase=$phase,entry_json=$entry WHERE id=$id AND phase=$oldPhase AND owner_profile=$profile",
            ("$phase", (int)next.Phase), ("$entry", JsonSerializer.Serialize(next)),
            ("$id", previous.Id.ToString("N")), ("$oldPhase", (int)previous.Phase));
    }

    internal void Remove(LegacyTrashEntry entry) => Edit("DELETE FROM legacy_trash WHERE id=$id AND phase=$phase AND owner_profile=$profile",
        ("$id", entry.Id.ToString("N")), ("$phase", (int)entry.Phase));

    private void Edit(string sql, params (string Name, object Value)[] parameters)
    {
        lease.EnsureDirectoryIdentity();
        if (!RegularProfileFile.HasSqliteApplicationId(DatabasePath, ApplicationId)) Create();
        using SqliteConnection db = Open(DatabasePath, migrate: true, readOnly: false, out _)
            ?? throw new InvalidDataException("The legacy trash journal is no longer available.");
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$profile", ProfileOwner(lease.ProfileDirectory));
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("The legacy trash entry changed.");
    }

    private void Create()
    {
        string path = DatabasePath;
        RequireVacantDatabase(path);
        string staging = Path.Combine(lease.ProfileDirectory, ".legacy-media-trash.pending-" + Guid.NewGuid().ToString("N"));
        bool created = false;
        try
        {
            FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (new FileStream(staging, options)) { created = true; }
            using (SqliteConnection db = OpenFile(staging, readOnly: false))
            {
                using SqliteTransaction transaction = db.BeginTransaction();
                using SqliteCommand command = db.CreateCommand();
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
                        entry_json TEXT NOT NULL,
                        owner_profile TEXT NOT NULL
                    );
                    CREATE INDEX legacy_trash_directory ON legacy_trash(original_directory);
                    """);
                command.ExecuteNonQuery();
                transaction.Commit();
            }
            lease.EnsureDirectoryIdentity();
            RequireVacantDatabase(path);
            File.Move(staging, path, overwrite: false);
        }
        finally
        {
            if (created)
            {
                lease.EnsureDirectoryIdentity();
                File.Delete(staging);
            }
        }
    }

    private static void RequireVacantDatabase(string path)
    {
        foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            try { _ = RegularProfileFile.GetEntryAttributes(path + suffix); }
            catch (FileNotFoundException) { continue; }
            throw new InvalidDataException("The legacy trash journal name is already in use.");
        }
    }

    private static SqliteConnection? Open(string path, bool migrate, bool readOnly, out bool bound)
    {
        bound = false;
        if (!RegularProfileFile.HasSqliteApplicationId(path, ApplicationId)) return null;
        if (SidecarExists(path + "-wal") || SidecarExists(path + "-shm"))
            throw new InvalidDataException("Unexpected legacy trash journal sidecar.");
        _ = SidecarExists(path + "-journal");
        using (FileStream file = RegularProfileFile.OpenRead(path))
        {
            Span<byte> header = stackalloc byte[20];
            if (!RegularProfileFile.HasSingleLink(file.SafeFileHandle)
                || file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length
                || header[18] != 1 || header[19] != 1)
                throw new InvalidDataException("The legacy trash journal is not a private file.");
        }
        SqliteConnection db = OpenFile(path, readOnly);
        try
        {
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = "PRAGMA application_id";
            int application = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            command.CommandText = "PRAGMA user_version";
            int version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (application != ApplicationId || version is not (1 or SchemaVersion))
                throw new InvalidDataException("Unknown legacy trash journal version.");
            if (version == SchemaVersion)
            {
                bound = true;
                return db;
            }

            if (!migrate) return db;
            // Earlier rows retain their reservations without acquiring a physical owner.
            using SqliteTransaction migration = db.BeginTransaction();
            command.Transaction = migration;
            command.CommandText = FormattableString.Invariant($"""
                ALTER TABLE legacy_trash ADD COLUMN owner_profile TEXT;
                PRAGMA user_version={SchemaVersion};
                """);
            command.ExecuteNonQuery();
            migration.Commit();
            bound = true;
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static SqliteConnection OpenFile(string path, bool readOnly)
    {
        SqliteConnection db = new(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        try
        {
            db.Open();
            if (!readOnly)
            {
                using SqliteCommand command = db.CreateCommand();
                command.CommandText = "PRAGMA synchronous=FULL;";
                command.ExecuteNonQuery();
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static bool SidecarExists(string path)
    {
        ProfileSnapshot.CheckProfileEntry(path);
        try
        {
            using FileStream file = RegularProfileFile.OpenRead(path);
            if (!RegularProfileFile.HasSingleLink(file.SafeFileHandle))
                throw new InvalidDataException("The legacy trash journal is not a private file.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    private static string ProfileOwner(string profile) =>
        ProfileDirectoryIdentity.Capture(ProfileLease.NormalizeDirectory(profile)).RelocationToken;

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
