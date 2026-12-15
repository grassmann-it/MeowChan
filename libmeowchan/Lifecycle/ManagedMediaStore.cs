using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Lifecycle;

internal sealed record ManagedMediaEntry(Guid Id, string DisplayName, string MediaType, long OriginalLength,
    long StoredLength, string Sha256, long Revision, bool IsTrashed, bool IsCompressed, DateTimeOffset ImportedAt,
    string? SourceReference);

internal sealed record ManagedMediaCompressionPreview(long OriginalLength, long CompressedLength,
    long EstimatedNetSavings, long TemporaryBytes, bool CanCompress);

internal sealed record ManagedMediaChange(ManagedMediaEntry? Entry, long? DatabaseBytesBefore, long? DatabaseBytesAfter);

internal sealed class ManagedMediaRevisionException() : InvalidOperationException("The selected managed media changed. Refresh the selection and confirm the action again.");

/// <summary>Profile-owned bytes and their lifecycle. Source references are display provenance, never filesystem authority.</summary>
internal sealed class ManagedMediaStore(ProfileLease lease, Func<long>? reserveBytes = null)
{
    internal const int MaximumPayloadBytes = 32 * 1024 * 1024;
    private const int PageAllowance = 16 * 1024;
    // Schema page, pointer map, three table roots and two unique index roots,
    // with room for schema records and the initial profile row.
    private const int InitialDatabasePageBudget = 16;
    private const long JournalSectorAllowance = 64 * 1024;
    private const int ReclamationBatchPages = 32;
    private const string Columns = "id,display_name,media_type,original_length,length(payload),sha256,revision,trashed,codec,imported_at,source_reference";
    private sealed record Payload(ManagedMediaEntry Entry, byte[] Bytes);
    private sealed record Compression(ManagedMediaCompressionPreview Preview, byte[]? Bytes);
    private readonly record struct DatabaseAllocation(long PageSize, long ExistingPages)
    {
        internal long TemporaryBytes(long oldPayloadBytes, long newPayloadBytes, bool compact = false)
        {
            long oldPages = PayloadPages(oldPayloadBytes);
            long newPages = PayloadPages(newPayloadBytes);
            // Reserve for local B-tree changes and the affected overflow chain.
            // Incremental compaction also touches tail pages and pointer maps.
            long modifiedPages = 32 + oldPages + newPages;
            if (compact) modifiedPages += 8 * oldPages + PointerMapPages(ExistingPages + newPages);
            long rollback = checked(JournalSectorAllowance + Math.Min(ExistingPages, modifiedPages) * (PageSize + 8));
            long databaseGrowth = checked((16 + 2 * newPages) * PageSize);
            return checked(rollback + databaseGrowth);
        }

        internal long RemainingCommitBytes(long resultingPages)
        {
            long added = Math.Max(0, resultingPages - ExistingPages);
            long removed = Math.Max(0, ExistingPages - resultingPages);
            // The current free-space measurement already reflects the journal
            // written by SQL. Cache spill is disabled, so main-file growth and
            // any final journal records for truncated pages still need room.
            return checked(JournalSectorAllowance + (added + 2) * PageSize + removed * (PageSize + 8));
        }

        internal long ReclamationBatchBytes(long currentPages, long steps)
        {
            // Moving a tail page can update child pointers anywhere in the
            // pointer map. Also budget the source, recipient, referrer and
            // freelist pages even when the moved page itself holds no BLOB.
            long maps = PointerMapPages(Math.Max(ExistingPages, currentPages));
            long dirtyPages = Math.Min(ExistingPages, maps + 8 * steps + 2);
            // SQLite can skip pointer-map pages and the pending-byte page at
            // the tail in addition to the requested reclamation steps.
            long lowerPageCount = Math.Max(1, currentPages - steps - PointerMapPages(steps) - 1);
            long commitBytes = Math.Max(RemainingCommitBytes(currentPages), RemainingCommitBytes(lowerPageCount));
            return checked(commitBytes + dirtyPages * (PageSize + 8));
        }

        private long PointerMapPages(long pages)
        {
            // Each map entry describes one database page in five bytes. Use
            // SQLite's maximum reserved bytes per page and allow for page 1
            // and the pending-byte page when bounding the map population.
            long interval = (PageSize - 255) / 5 + 1;
            return (pages + interval - 1) / interval + 2;
        }

        private long PayloadPages(long size)
        {
            const long metadataBytes = 8192;
            long overflowCapacity = PageSize - 260;
            return size == 0 ? 0 : (size + metadataBytes + overflowCapacity - 1) / overflowCapacity;
        }
    }

    internal Action? BeforeCommitForTests { get; set; }
    internal Func<long>? FreeBytesForTests { get; set; }
    internal Func<long>? MeasureBytesForTests { get; set; }

    internal Task<ManagedMediaLegacyState> ReadLegacyStateAsync(CancellationToken token = default) =>
        Task.Run(() => lease.RunExclusive(() =>
        {
            token.ThrowIfCancellationRequested();
            lease.EnsureDirectoryIdentity();
            return ManagedMediaDatabase.ReadLegacyState(lease.ProfileDirectory);
        }), token);

    internal Task<IReadOnlyList<ManagedMediaEntry>> ListAsync(bool trashed, CancellationToken token = default) =>
        ReadAsync<IReadOnlyList<ManagedMediaEntry>>(db =>
        {
            if (db == null) return [];
            using SqliteCommand command = Command(db, null,
                "SELECT " + Columns + " FROM managed_media WHERE trashed=$state ORDER BY imported_at DESC,id", ("$state", trashed ? 1 : 0));
            using SqliteDataReader rows = command.ExecuteReader();
            List<ManagedMediaEntry> entries = new();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                entries.Add(ReadEntry(rows));
            }
            return entries.AsReadOnly();
        }, token);

    internal async Task<ManagedMediaEntry> ImportAsync(Stream original, string displayName, string mediaType,
        long expectedLength, string expectedSha256, ProfileAdmissionToken admission, CancellationToken token = default,
        string? sourceReference = null, Guid? operationId = null, Action? verifySourceBeforePublish = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        ValidateDetails(displayName, mediaType, sourceReference);
        if (expectedLength is < 1 or > MaximumPayloadBytes || !IsDigest(expectedSha256) || operationId == Guid.Empty)
            throw new InvalidDataException("The managed import lacks a valid bounded original.");
        byte[] bytes = new byte[(int)expectedLength];
        using GalleryDiskReadStream? metered = GalleryDiskReadStream.TryWrapFile(original);
        Stream input = metered ?? original;
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (await input.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("The managed import length changed.");
        VerifyBytes(bytes, expectedLength, expectedSha256, token);
        string hash = expectedSha256.ToLowerInvariant();
        Guid id = operationId ?? Guid.NewGuid();
        string fingerprint = Digest(JsonSerializer.SerializeToUtf8Bytes(
            new { displayName, mediaType, expectedLength, hash, sourceReference }));
        return await WriteAsync(admission, () =>
        {
            verifySourceBeforePublish?.Invoke();
            bool needsDatabase;
            using (SqliteConnection? existing = ManagedMediaDatabase.Open(lease.ProfileDirectory, write: true))
            {
                needsDatabase = existing == null;
                if (existing != null)
                {
                    using SqliteCommand receipt = Command(existing, null, "SELECT request_hash FROM managed_imports WHERE id=$id",
                        ("$id", Id(id)));
                    if (receipt.ExecuteScalar() is string previous)
                    {
                        if (previous != fingerprint)
                            throw new InvalidDataException("This managed import identifier belongs to another request.");
                        return Find(existing, null, id) ?? throw new InvalidOperationException("This managed import was permanently deleted.");
                    }
                }
            }
            if (needsDatabase)
            {
                var initial = new DatabaseAllocation(ManagedMediaDatabase.NewDatabasePageSize, InitialDatabasePageBudget);
                // The initial main file and identity already occupy space by
                // the time the first payload starts its separate transaction.
                RequireSpace(checked(initial.TemporaryBytes(0, expectedLength) + (InitialDatabasePageBudget + 1L) * initial.PageSize));
                Guid profile = ProfileInstanceIdentity.ReadOrCreateAdmitted(lease, admission).Id;
                ManagedMediaDatabase.Create(lease, profile,
                    () => RequireSpace(JournalSectorAllowance + InitialDatabasePageBudget * initial.PageSize));
            }
            using SqliteConnection db = OpenForWrite();
            using SqliteTransaction tx = db.BeginTransaction();
            DatabaseAllocation allocation = ReadAllocation(db, tx);
            RequireSpace(allocation.TemporaryBytes(0, expectedLength));
            EnableIncrementalVacuum(db, tx);
            using (SqliteCommand receipt = Command(db, tx, "INSERT INTO managed_imports VALUES($id,$request)",
                ("$id", Id(id)), ("$request", fingerprint)))
                receipt.ExecuteNonQuery();
            DateTimeOffset imported = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            using (SqliteCommand insert = Command(db, tx, """
                INSERT INTO managed_media(id,display_name,media_type,source_reference,sha256,original_length,payload,codec,revision,trashed,imported_at)
                VALUES($id,$name,$type,$source,$sha,$length,$bytes,0,1,0,$at)
                """, ("$id", Id(id)), ("$name", displayName), ("$type", mediaType), ("$source", (object?)sourceReference ?? DBNull.Value),
                ("$sha", hash), ("$length", expectedLength), ("$bytes", bytes), ("$at", imported.ToUnixTimeMilliseconds())))
                insert.ExecuteNonQuery();
            Commit(db, tx, allocation, token);
            return new ManagedMediaEntry(id, displayName, mediaType, expectedLength, expectedLength, hash, 1, false, false, imported, sourceReference);
        }, token).ConfigureAwait(false);
    }

    internal async Task<Stream> OpenOriginalAsync(Guid id, long revision, CancellationToken token = default)
    {
        Payload payload = await ReadPayloadAsync(id, revision, token).ConfigureAwait(false);
        byte[] data = await Task.Run(() => Unpack(payload, token), token).ConfigureAwait(false);
        return new MemoryStream(data, writable: false);
    }

    internal Task<ManagedMediaEntry> ParkAsync(Guid id, long revision, ProfileAdmissionToken admission, CancellationToken token = default) =>
        ChangeTrashAsync(id, revision, trashed: true, admission, token);

    internal Task<ManagedMediaEntry> RestoreAsync(Guid id, long revision, ProfileAdmissionToken admission, CancellationToken token = default) =>
        ChangeTrashAsync(id, revision, trashed: false, admission, token);

    private Task<ManagedMediaEntry> ChangeTrashAsync(Guid id, long revision, bool trashed, ProfileAdmissionToken admission,
        CancellationToken token) => WriteAsync(admission, () =>
    {
        using SqliteConnection db = OpenForWrite();
        using SqliteTransaction tx = db.BeginTransaction();
        ManagedMediaEntry entry = RequireEntry(Find(db, tx, id), revision, trashed: !trashed);
        DatabaseAllocation allocation = ReadAllocation(db, tx);
        RequireSpace(allocation.TemporaryBytes(entry.StoredLength, entry.StoredLength));
        EnableIncrementalVacuum(db, tx);
        long next = checked(entry.Revision + 1);
        using SqliteCommand update = Command(db, tx,
            "UPDATE managed_media SET trashed=$next,revision=$nextRevision WHERE id=$id AND revision=$revision AND trashed=$current",
            ("$next", trashed ? 1 : 0), ("$nextRevision", next), ("$id", Id(id)), ("$revision", revision), ("$current", trashed ? 0 : 1));
        RequireOneRow(update);
        Commit(db, tx, allocation, token);
        return entry with { IsTrashed = trashed, Revision = next };
    }, token);

    internal Task<ManagedMediaChange> PurgeAsync(Guid id, long revision, ProfileAdmissionToken admission,
        CancellationToken token = default) => WriteAsync(admission, () =>
    {
        long? before = MeasureBytes();
        using (SqliteConnection db = OpenForWrite())
        using (SqliteTransaction tx = db.BeginTransaction())
        {
            ManagedMediaEntry entry = RequireEntry(Find(db, tx, id), revision, trashed: true);
            DatabaseAllocation allocation = ReadAllocation(db, tx);
            RequireSpace(allocation.TemporaryBytes(entry.StoredLength, 0, compact: true));
            EnableIncrementalVacuum(db, tx);
            long freePages = ReadPragma(db, tx, "PRAGMA freelist_count");
            using SqliteCommand remove = Command(db, tx, "DELETE FROM managed_media WHERE id=$id AND revision=$revision AND trashed=1",
                ("$id", Id(id)), ("$revision", revision));
            RequireOneRow(remove);
            ReclaimNewlyFreedPages(db, tx, allocation, freePages, token);
            Commit(db, tx, allocation, token);
        }
        return new ManagedMediaChange(null, before, MeasureBytes());
    }, token);

    internal async Task<ManagedMediaCompressionPreview> PreviewCompressionAsync(Guid id, long revision, CancellationToken token = default)
    {
        var (payload, allocation) = await ReadCompressionInputAsync(id, revision, token).ConfigureAwait(false);
        return (await Task.Run(() => PrepareCompression(payload, allocation, token), token).ConfigureAwait(false)).Preview;
    }

    internal async Task<ManagedMediaChange> CompressAsync(Guid id, long revision, ProfileAdmissionToken admission, CancellationToken token = default)
    {
        var (source, allocation) = await ReadCompressionInputAsync(id, revision, token).ConfigureAwait(false);
        Compression prepared = await Task.Run(() => PrepareCompression(source, allocation, token), token).ConfigureAwait(false);
        if (!prepared.Preview.CanCompress || prepared.Bytes is not { } compressed)
            throw new InvalidOperationException("This original cannot be compressed with sufficient lossless savings.");
        return await WriteAsync(admission, () =>
        {
            long? before = MeasureBytes();
            ManagedMediaEntry changed;
            using (SqliteConnection db = OpenForWrite())
            using (SqliteTransaction tx = db.BeginTransaction())
            {
                // Verify the exact raw row again before replacing its only
                // payload. A stale revision can never confirm a new write.
                Payload current = ReadPayload(db, tx, id, revision);
                if (current.Entry != source.Entry || !current.Bytes.AsSpan().SequenceEqual(source.Bytes))
                    throw new ManagedMediaRevisionException();
                DatabaseAllocation atCommit = ReadAllocation(db, tx);
                RequireSpace(atCommit.TemporaryBytes(current.Entry.StoredLength, compressed.LongLength, compact: true));
                EnableIncrementalVacuum(db, tx);
                long freePages = ReadPragma(db, tx, "PRAGMA freelist_count");
                changed = current.Entry with { IsCompressed = true, StoredLength = compressed.LongLength, Revision = checked(revision + 1) };
                using SqliteCommand update = Command(db, tx, """
                    UPDATE managed_media SET payload=$payload,codec=1,revision=$next
                    WHERE id=$id AND revision=$revision AND trashed=0 AND codec=0
                    """, ("$payload", compressed), ("$next", changed.Revision), ("$id", Id(id)), ("$revision", revision));
                RequireOneRow(update);
                ReclaimNewlyFreedPages(db, tx, atCommit, freePages, token);
                Commit(db, tx, atCommit, token);
            }
            return new ManagedMediaChange(changed, before, MeasureBytes());
        }, token).ConfigureAwait(false);
    }

    private static Compression PrepareCompression(Payload payload, DatabaseAllocation allocation, CancellationToken token)
    {
        long originalLength = payload.Entry.OriginalLength;
        if (payload.Entry.IsCompressed) return new(new(originalLength, payload.Entry.StoredLength, 0, 0, false), null);
        byte[] original = Unpack(payload, token);
        if (!ManagedMediaBmpCodec.Supports(original)) return new(new(originalLength, 0, 0, 0, false), null);
        byte[] compressed = ManagedMediaBmpCodec.Encode(original, token);
        bool worthwhile = ManagedMediaBmpCodec.MeetsSavings(originalLength, compressed.LongLength, PageAllowance);
        long saving = Math.Max(0, originalLength - compressed.LongLength - PageAllowance);
        var preview = new ManagedMediaCompressionPreview(originalLength, compressed.LongLength, saving,
            allocation.TemporaryBytes(payload.Entry.StoredLength, compressed.LongLength, compact: true), worthwhile);
        if (worthwhile)
        {
            byte[] restored = ManagedMediaBmpCodec.Decode(compressed, (int)originalLength, token);
            VerifyBytes(restored, originalLength, payload.Entry.Sha256, token);
        }
        return new(preview, worthwhile ? compressed : null);
    }

    private Task<Payload> ReadPayloadAsync(Guid id, long revision, CancellationToken token) =>
        ReadAsync(db => ReadPayload(db ?? throw new ManagedMediaRevisionException(), null, id, revision), token);

    private Task<(Payload, DatabaseAllocation)> ReadCompressionInputAsync(Guid id, long revision, CancellationToken token) =>
        ReadAsync(database =>
        {
            SqliteConnection db = database ?? throw new ManagedMediaRevisionException();
            return (ReadPayload(db, null, id, revision), ReadAllocation(db, null));
        }, token);

    private static DatabaseAllocation ReadAllocation(SqliteConnection db, SqliteTransaction? transaction)
    {
        long pageSize = ReadPragma(db, transaction, "PRAGMA page_size");
        long existingPages = ReadPragma(db, transaction, "PRAGMA page_count");
        if (pageSize is < 512 or > 65_536 || existingPages < 1)
            throw new InvalidDataException("The managed media database uses an invalid page allocation.");
        return new(pageSize, existingPages);
    }

    private static long ReadPragma(SqliteConnection db, SqliteTransaction? transaction, string sql)
    {
        using SqliteCommand command = Command(db, transaction, sql);
        return command.ExecuteScalar() is long result && result >= 0 ? result
            : throw new InvalidDataException("The managed media database uses an invalid page allocation.");
    }

    private static void EnableIncrementalVacuum(SqliteConnection db, SqliteTransaction transaction)
    {
        // Existing FULL databases already contain pointer maps. SQLite can
        // change their mode without rewriting the file, in the same commit.
        if (ReadPragma(db, transaction, "PRAGMA auto_vacuum") == 2) return;
        using SqliteCommand command = Command(db, transaction, "PRAGMA auto_vacuum=INCREMENTAL");
        command.ExecuteNonQuery();
        if (ReadPragma(db, transaction, "PRAGMA auto_vacuum") != 2)
            throw new InvalidDataException("The managed media database could not enable incremental reclamation.");
    }

    private void ReclaimNewlyFreedPages(SqliteConnection db, SqliteTransaction transaction, DatabaseAllocation before,
        long freeBefore, CancellationToken token)
    {
        long free = ReadPragma(db, transaction, "PRAGMA freelist_count");
        while (free > freeBefore)
        {
            token.ThrowIfCancellationRequested();
            long batch = Math.Min(ReclamationBatchPages, free - freeBefore);
            long currentPages = ReadPragma(db, transaction, "PRAGMA page_count");
            RequireSpace(before.ReclamationBatchBytes(currentPages, batch));
            string sql = FormattableString.Invariant($"PRAGMA incremental_vacuum({batch})");
            using (SqliteCommand command = Command(db, transaction, sql))
            using (SqliteDataReader steps = command.ExecuteReader())
                while (steps.Read()) token.ThrowIfCancellationRequested();
            long next = ReadPragma(db, transaction, "PRAGMA freelist_count");
            if (next >= free) break;
            free = next;
        }
    }

    private static Payload ReadPayload(SqliteConnection db, SqliteTransaction? tx, Guid id, long revision)
    {
        using SqliteCommand command = Command(db, tx, "SELECT " + Columns + ",payload FROM managed_media WHERE id=$id", ("$id", Id(id)));
        using SqliteDataReader row = command.ExecuteReader();
        ManagedMediaEntry entry = RequireEntry(row.Read() ? ReadEntry(row) : null, revision, trashed: false);
        byte[] bytes = row.GetFieldValue<byte[]>(11);
        // Attribute the stored BLOB once, not the decoded in-memory original or SQLite page overhead.
        RegularProfileFile.CountLocalDiskRead(bytes.LongLength);
        return new(entry, bytes);
    }

    private static byte[] Unpack(Payload payload, CancellationToken token)
    {
        byte[] bytes = payload.Entry.IsCompressed
            ? ManagedMediaBmpCodec.Decode(payload.Bytes, (int)payload.Entry.OriginalLength, token) : payload.Bytes;
        VerifyBytes(bytes, payload.Entry.OriginalLength, payload.Entry.Sha256, token);
        return bytes;
    }

    private static ManagedMediaEntry? Find(SqliteConnection db, SqliteTransaction? tx, Guid id)
    {
        using SqliteCommand command = Command(db, tx, "SELECT " + Columns + " FROM managed_media WHERE id=$id", ("$id", Id(id)));
        using SqliteDataReader row = command.ExecuteReader();
        return row.Read() ? ReadEntry(row) : null;
    }

    private static ManagedMediaEntry ReadEntry(SqliteDataReader row)
    {
        string name = row.GetString(1), type = row.GetString(2), sha = row.GetString(5);
        long original = row.GetInt64(3), stored = row.GetInt64(4), revision = row.GetInt64(6);
        int state = row.GetInt32(7), codec = row.GetInt32(8);
        string? source = row.IsDBNull(10) ? null : row.GetString(10);
        ValidateDetails(name, type, source);
        if (!Guid.TryParseExact(row.GetString(0), "N", out Guid id) || id == Guid.Empty || !IsDigest(sha)
            || original is < 1 or > MaximumPayloadBytes || stored < 1 || stored > original || revision < 1
            || state is not (0 or 1) || codec is not (0 or 1) || (codec == 0) != (stored == original))
            throw new InvalidDataException("A managed media record is invalid.");
        return new(id, name, type, original, stored, sha, revision, state == 1, codec == 1,
            DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(9)), source);
    }

    private static void ValidateDetails(string name, string mediaType, string? source)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name is "." or ".."
            || name.Any(ch => ch is '/' or '\\' || char.IsControl(ch))
            || string.IsNullOrWhiteSpace(mediaType) || mediaType.Length > 127 || mediaType.Any(char.IsControl)
            || source != null && (string.IsNullOrWhiteSpace(source) || source.Length > 2048 || source.Any(char.IsControl)))
            throw new InvalidDataException("The managed media label or provenance is invalid.");
    }

    private static ManagedMediaEntry RequireEntry(ManagedMediaEntry? entry, long revision, bool trashed) =>
        entry is not null && entry.Revision == revision && entry.IsTrashed == trashed ? entry : throw new ManagedMediaRevisionException();

    private Task<T> ReadAsync<T>(Func<SqliteConnection?, T> read, CancellationToken token) =>
        Task.Run(() => lease.RunExclusive(() =>
        {
            token.ThrowIfCancellationRequested();
            lease.EnsureDirectoryIdentity();
            using SqliteConnection? db = ManagedMediaDatabase.Open(lease.ProfileDirectory, write: false);
            return read(db);
        }), token);

    private Task<T> WriteAsync<T>(ProfileAdmissionToken admission, Func<T> write, CancellationToken token) =>
        Task.Run(() => lease.RunStoreWrite(admission, () =>
        {
            token.ThrowIfCancellationRequested();
            lease.EnsureDirectoryIdentity();
            return write();
        }), token);

    private SqliteConnection OpenForWrite() => ManagedMediaDatabase.Open(lease.ProfileDirectory, write: true)
        ?? throw new ManagedMediaRevisionException();

    private void Commit(SqliteConnection db, SqliteTransaction tx, DatabaseAllocation before, CancellationToken token)
    {
        BeforeCommitForTests?.Invoke();
        token.ThrowIfCancellationRequested();
        lease.EnsureDirectoryIdentity();
        RequireSpace(before.RemainingCommitBytes(ReadPragma(db, tx, "PRAGMA page_count")));
        tx.Commit();
    }

    private void RequireSpace(long temporaryBytes)
    {
        long available = FreeBytesForTests?.Invoke() ?? ProfileSnapshot.FreeSpace(lease.ProfileDirectory);
        long reserve = Math.Max(0, reserveBytes?.Invoke() ?? 0);
        long usable = available > reserve ? available - reserve : 0;
        if (usable < temporaryBytes)
            throw new ProfileCopySpaceException("There is insufficient profile space for this managed media transaction.", temporaryBytes, usable);
    }

    private long? MeasureBytes()
    {
        try
        {
            if (MeasureBytesForTests is { } measure) return measure();
            using FileStream file = RegularProfileFile.OpenRead(Path.Combine(lease.ProfileDirectory, ManagedMediaDatabase.FileName));
            return file.Length;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    private static string Id(Guid id) => id.ToString("N");
    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool IsDigest(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    private static void VerifyBytes(byte[] bytes, long length, string sha, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.LongLength != length || !string.Equals(Digest(bytes), sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The stored original does not match the verified length and SHA-256.");
    }

    private static void RequireOneRow(SqliteCommand command)
    {
        if (command.ExecuteNonQuery() != 1) throw new ManagedMediaRevisionException();
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        SqliteCommand command = db.CreateCommand();
        try
        {
            command.Transaction = tx;
            command.CommandText = sql;
            foreach ((string name, object value) in parameters) command.Parameters.AddWithValue(name, value);
            return command;
        }
        catch { command.Dispose(); throw; }
    }
}
