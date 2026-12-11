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
    private const int SchemaVersion = 3;
    // The full path and directory were already canonicalized (including platform casing) in v1.
    // These expressions also work read-only on a v1/v2 journal before its first ordinary write.
    private const string Leaf = "substr(original_path,length(original_directory)+2)";
    private const string ParentToken = "coalesce(json_extract(entry_json,'$.Snapshot.Original.DirectoryIdentity'),'')";
    private const string ReservationIndexes = "CREATE INDEX legacy_trash_name ON legacy_trash(" + Leaf + "," + ParentToken + "); "
        + "CREATE INDEX legacy_trash_parent ON legacy_trash(" + ParentToken + "," + Leaf + ");";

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

    internal IReadOnlyList<LegacyTrashEntry> ReadPendingMetadataCleanup() => lease.RunExclusive<IReadOnlyList<LegacyTrashEntry>>(() =>
    {
        lease.EnsureDirectoryIdentity();
        using SqliteConnection? db = Open(DatabasePath, migrate: false, readOnly: false, out bool bound);
        if (db == null || !bound) return [];
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT id,original_path,phase,entry_json FROM legacy_trash
            WHERE owner_profile=$profile AND phase=$purged AND json_type(entry_json,'$.MetadataCleanupSlot')='text'
            """;
        command.Parameters.AddWithValue("$profile", ProfileOwner(lease.ProfileDirectory));
        command.Parameters.AddWithValue("$purged", (int)LegacyTrashPhase.Purged);
        using SqliteDataReader rows = command.ExecuteReader();
        List<LegacyTrashEntry> entries = new();
        while (rows.Read()) entries.Add(ReadEntry(rows));
        return entries;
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

    internal void RequireUnreserved(string absolutePath, string directoryToken) => lease.RunExclusive(() =>
    {
        if (IsOriginalReserved(lease.ProfileDirectory, absolutePath, directoryToken)) throw new LegacyTrashRecoveryRequiredException();
        return true;
    });

    internal static bool IsOriginalReserved(string profileDirectory, string absolutePath, string? directoryToken = null)
    {
        using SqliteConnection? db = OpenReservations(profileDirectory);
        if (db == null) return false;
        string original = Path.GetFullPath(absolutePath);
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT 1 FROM legacy_trash WHERE {Leaf}=$name LIMIT 1";
        command.Parameters.AddWithValue("$name", Key(Path.GetFileName(original)));
        if (command.ExecuteScalar() == null) return false;
        string? token = directoryToken ?? LegacyTrashReservations.TryDirectoryToken(Path.GetDirectoryName(original)!);
        if (token == null) return true;
        command.CommandText = $"SELECT 1 FROM legacy_trash WHERE original_path=$path OR ({Leaf}=$name AND {ParentToken} IN ($token,'')) LIMIT 1";
        command.Parameters.AddWithValue("$path", Key(original));
        command.Parameters.AddWithValue("$token", token);
        return command.ExecuteScalar() != null;
    }

    // A missing destination has no manifest or parent token. Seek only the requested name, its
    // potential SHA conflict names and the optional legacy basename, across all owners.
    internal static IReadOnlyList<LegacyTrashLocation> ReadDownloadCandidates(string profileDirectory, string name, string? legacyName,
        bool includeConflicts)
    {
        using SqliteConnection? db = OpenReservations(profileDirectory);
        if (db == null) return Array.Empty<LegacyTrashLocation>();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            SELECT json_extract(entry_json,'$.Snapshot.Original.AbsoluteDirectory'),{ParentToken},
                json_extract(entry_json,'$.Snapshot.Original.Name'),original_directory,{Leaf} FROM legacy_trash
            WHERE {Leaf} IN ($name,$legacy)
            """;
        command.Parameters.AddWithValue("$name", Key(name));
        command.Parameters.AddWithValue("$legacy", legacyName == null ? DBNull.Value : Key(legacyName));
        if (includeConflicts)
        {
            string stem = Key(Path.GetFileNameWithoutExtension(name));
            // Under SQLite's BINARY ordering '/' immediately follows '.', including for Unicode stems.
            command.CommandText += $" OR ({Leaf}>=$prefix AND {Leaf}<$end)";
            command.Parameters.AddWithValue("$prefix", stem + ".");
            command.Parameters.AddWithValue("$end", stem + "/");
        }
        using var rows = command.ExecuteReader();
        var result = new List<LegacyTrashLocation>();
        while (rows.Read())
        {
            LegacyTrashLocation location = new(rows.GetString(0), rows.GetString(1), rows.GetString(2));
            if (!Path.IsPathFullyQualified(location.AbsoluteDirectory) || !LegacyTrashService.ValidLeaf(location.Name)
                || Key(location.AbsoluteDirectory) != rows.GetString(3) || Key(location.Name) != rows.GetString(4))
                throw new InvalidDataException("Invalid reserved legacy path.");
            result.Add(location);
        }
        return result;
    }

    internal static bool HasReservedDirectory(string profileDirectory, string canonicalDirectory, string? nativeDirectoryToken)
    {
        using SqliteConnection? db = OpenReservations(profileDirectory);
        if (db == null) return false;
        using var command = db.CreateCommand();
        command.CommandText = nativeDirectoryToken == null ? "SELECT 1 FROM legacy_trash LIMIT 1"
            : $"SELECT 1 FROM legacy_trash WHERE original_directory=$directory OR {ParentToken} IN ($token,'') LIMIT 1";
        if (nativeDirectoryToken != null)
        {
            command.Parameters.AddWithValue("$directory", Key(ProfileLease.NormalizeDirectory(canonicalDirectory)));
            command.Parameters.AddWithValue("$token", nativeDirectoryToken);
        }
        return command.ExecuteScalar() != null;
    }

    internal static IReadOnlySet<string> ReadReservedPaths(string profileDirectory, string? directory = null)
    {
        using SqliteConnection? db = OpenReservations(profileDirectory);
        if (db == null) return FrozenSet<string>.Empty;
        using var command = db.CreateCommand();
        if (directory == null) command.CommandText = "SELECT original_path FROM legacy_trash";
        else
        {
            command.CommandText = "SELECT 1 FROM legacy_trash LIMIT 1";
            if (command.ExecuteScalar() == null) return FrozenSet<string>.Empty;
            directory = ProfileLease.NormalizeDirectory(directory);
            string? token = LegacyTrashReservations.TryDirectoryToken(directory);
            command.CommandText = token == null ? $"SELECT DISTINCT {Leaf} FROM legacy_trash"
                : $"SELECT {Leaf} FROM legacy_trash WHERE original_directory=$directory OR {ParentToken} IN ($token,'')";
            if (token != null)
            {
                command.Parameters.AddWithValue("$directory", Key(directory));
                command.Parameters.AddWithValue("$token", token);
            }
        }
        using var rows = command.ExecuteReader();
        var paths = new HashSet<string>(LegacyTrashReservations.Paths);
        while (rows.Read())
        {
            string value = rows.GetString(0);
            if (directory == null && !Path.IsPathFullyQualified(value) || directory != null && !LegacyTrashService.ValidLeaf(value))
                throw new InvalidDataException("Invalid reserved legacy path.");
            paths.Add(directory == null ? value : Path.Combine(directory, value));
        }
        return paths.ToFrozenSet(LegacyTrashReservations.Paths);
    }

    internal static LegacyTrashReservations ReadReservations(string profileDirectory)
    {
        using SqliteConnection? db = OpenReservations(profileDirectory);
        var result = new LegacyTrashReservations();
        if (db == null) return result;
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT original_directory,{Leaf},{ParentToken} FROM legacy_trash";
        using var rows = command.ExecuteReader();
        while (rows.Read()) result.Add(rows.GetString(0), rows.GetString(1), rows.GetString(2));
        return result;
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
        AdvanceMutationEpoch(DatabasePath);
        try
        {
            if (!RegularProfileFile.HasSqliteApplicationId(DatabasePath, ApplicationId)) Create();
            using SqliteConnection db = Open(DatabasePath, migrate: true, readOnly: false, out _)
                ?? throw new InvalidDataException("The legacy trash journal is no longer available.");
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$profile", ProfileOwner(lease.ProfileDirectory));
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("The legacy trash entry changed.");
        }
        finally { AdvanceMutationEpoch(DatabasePath); }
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
                    {ReservationIndexes}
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
            if (RegularProfileFile.TryGetEntryAttributes(path + suffix, out _))
                throw new InvalidDataException("The legacy trash journal name is already in use.");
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
            if (application != ApplicationId || version is < 1 or > SchemaVersion)
                throw new InvalidDataException("Unknown legacy trash journal version.");
            bound = version >= 2;
            if (version == SchemaVersion || !migrate) return db;

            // V1 rows are still unowned. Building the expression indexes needs no inferred
            // identity: each original native parent token is already part of the journaled snapshot.
            using SqliteTransaction migration = db.BeginTransaction();
            command.Transaction = migration;
            command.CommandText = (version == 1 ? "ALTER TABLE legacy_trash ADD COLUMN owner_profile TEXT; " : "")
                + ReservationIndexes + FormattableString.Invariant($" PRAGMA user_version={SchemaVersion};");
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
        // Absent sidecars are the normal state of a closed rollback journal: one lstat, no exception.
        if (!RegularProfileFile.TryGetEntryAttributes(path, out _)) return false;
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
            || entry.MetadataCleanupSlot != null && (entry.Phase != LegacyTrashPhase.Purged
                || !Tags.LocalMediaObservation.ValidText(entry.MetadataCleanupSlot, Tags.LocalMediaObservation.MaximumFileNameLength))
            || !Enum.IsDefined(entry.RecoveryReason) || (entry.Phase is not (LegacyTrashPhase.RecoveryRequired or LegacyTrashPhase.Returning)
                && (entry.RecoveryReason != LegacyTrashRecoveryReason.None || entry.Displaced != null))
            || (entry.Phase is not (LegacyTrashPhase.Preparing or LegacyTrashPhase.RecoveryRequired)
                && string.IsNullOrWhiteSpace(entry.StageIdentity)))
            throw new InvalidDataException("Invalid legacy trash journal entry.");
        LegacyTrashService.ValidateSnapshot(entry.Snapshot);
        LegacyTrashService.ValidateRecovery(entry);
    }
}
