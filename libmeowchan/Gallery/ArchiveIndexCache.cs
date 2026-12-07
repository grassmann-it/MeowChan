using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Gallery;

/// <summary>A disposable, per-thread projection. The catalog and manifests remain the authority.</summary>
internal sealed class ArchiveIndexCache(string profileDirectory)
{
    internal const string FileName = "archive-index-v1.db";
    private const int Version = 1;
    private const int PageBytes = 4096;
    private static readonly object[] Gates = Array.ConvertAll(new object?[32], static _ => new object());
    private readonly object _gate = Gates[(uint)ProfileSnapshot.PathComparer.GetHashCode(Path.GetFullPath(profileDirectory)) % (uint)Gates.Length];
    private readonly string _path = Path.Combine(Path.GetFullPath(profileDirectory), "cache", FileName);
    private Dictionary<ResourceId, Row> _saved = new();
    private RegularProfileFileIdentity? _file;
    private ArchiveIndexScope? _scope;

    private sealed record Row(ArchiveThreadSummary Summary, MediaLibraryThreadState State, MediaLibraryEntry[] Entries);
    internal bool IsCurrent => _file is { } known && RegularProfileFile.TryGetIdentity(_path) == known;

    internal MediaLibrarySnapshot? Load(ArchiveIndexScope scope, long limit, CancellationToken token,
        Action<ArchiveIndexPreview>? publishPreview = null)
    {
        lock (_gate) return LoadCore(scope, limit, token, publishPreview);
    }

    private MediaLibrarySnapshot? LoadCore(ArchiveIndexScope scope, long limit, CancellationToken token,
        Action<ArchiveIndexPreview>? publishPreview = null)
    {
        if (!File.Exists(_path)) return null;
        try
        {
            if (RegularProfileFile.TryGetIdentity(_path) is not { } identity || identity.Size > limit)
                throw Invalid();
            using SqliteConnection db = Open(SqliteOpenMode.ReadOnly);
            using SqliteTransaction read = db.BeginTransaction(deferred: true);
            if (Convert.ToInt32(Scalar(db, read, "PRAGMA user_version")) != Version
                || Convert.ToInt32(Scalar(db, read, "PRAGMA page_size")) != PageBytes) throw Invalid();
            using SqliteCommand header = ArchiveSql.Command(db, read, "SELECT scope, row_count, digest FROM snapshot");
            using SqliteDataReader metadata = header.ExecuteReader();
            if (!metadata.Read()) throw Invalid();
            byte[] scopeBytes = JsonSerializer.SerializeToUtf8Bytes(scope);
            int count = metadata.GetInt32(1);
            if (count < 0 || count > MediaLibraryIndexCache.ThreadCeiling
                || !((byte[])metadata[0]).AsSpan().SequenceEqual(scopeBytes)
                || !((byte[])metadata[2]).AsSpan().SequenceEqual(HeaderDigest(scopeBytes, count))
                || metadata.Read()) throw Invalid();
            metadata.Close();

            var options = MediaLibraryIndexCache.CreateSnapshotReadOptions(token);
            Dictionary<ResourceId, Row> loaded = new();
            using SqliteCommand select = ArchiveSql.Command(db, read, """
                SELECT source, board, thread, captured, payload, digest FROM threads
                ORDER BY captured DESC, source, board, thread
                """);
            using SqliteDataReader rows = select.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                if (loaded.Count >= count) throw Invalid();
                byte[] payload = (byte[])rows[4];
                if (!SHA256.HashData(payload).AsSpan().SequenceEqual((byte[])rows[5])) throw Invalid();
                Row row = JsonSerializer.Deserialize<Row>(payload, options) ?? throw Invalid();
                ResourceId id = new(rows.GetString(0), rows.GetString(1), rows.GetString(2));
                if (row.Summary == null || row.State == null || row.Entries == null || row.Summary.Id != id
                    || !row.State.Complete || row.State.Thread != id || row.State.Revision != row.Summary.Revision
                    || BooruMediaIdentity.IsProviderNamespace(id) || CaptureOrder(row.Summary) != rows.GetString(3)
                    || row.Entries.Any(entry => entry == null || !CanPersist(entry) || entry.Thread != id
                        || entry.ThreadRevision != row.State.Revision)
                    || !loaded.TryAdd(id, row)) throw Invalid();

                if (publishPreview != null && count > ArchiveIndexPreview.ThreadLimit && loaded.Count == ArchiveIndexPreview.ThreadLimit
                    && RegularProfileFile.TryGetIdentity(_path) == identity)
                {
                    // These rows have passed the same checks as a full load. Only keep enough
                    // occurrences for the first raster viewport while the suffix is decoded.
                    var entries = loaded.Values.SelectMany(item => item.Entries)
                        .Where(entry => entry.Presence == MediaLibraryPresence.Present).Take(ArchiveIndexPreview.EntryLimit);
                    publishPreview(new(new MediaLibrarySnapshot(entries, [], [], complete: false,
                        archiveThreads: Array.AsReadOnly(loaded.Values.Select(item => item.Summary).ToArray())), count));
                }
            }
            if (loaded.Count != count || RegularProfileFile.TryGetIdentity(_path) != identity) throw Invalid();
            _file = identity;
            _scope = scope;
            _saved = loaded;
            return new(loaded.Values.SelectMany(row => row.Entries), loaded.Values.Select(row => row.State), [],
                complete: true, archiveThreads: Array.AsReadOnly(loaded.Values.Select(row => row.Summary).ToArray()));
        }
        catch (Exception error) when (IsCacheError(error))
        {
            token.ThrowIfCancellationRequested();
            Discard();
            return null;
        }
    }

    internal MediaLibraryIndexCacheWrite Save(ArchiveIndexScope scope, MediaLibrarySnapshot index, long limit,
        int entryLimit, int threadLimit, CancellationToken token)
    {
        lock (_gate) return SaveCore(scope, index, limit, entryLimit, threadLimit, token);
    }

    private MediaLibraryIndexCacheWrite SaveCore(ArchiveIndexScope scope, MediaLibrarySnapshot index, long limit,
        int entryLimit, int threadLimit, CancellationToken token)
    {
        try
        {
            if (_scope != scope || _file != RegularProfileFile.TryGetIdentity(_path) || _file?.Size > limit)
            {
                if (LoadCore(scope, limit, token) == null) Discard();
            }

            var summaries = index.ArchiveThreads.ToDictionary(summary => summary.Id);
            var entries = index.Entries.Where(CanPersist).ToLookup(entry => entry.Thread);
            Dictionary<ResourceId, Row> next = new();
            long entryCount = 0;
            long minimumBytes = 0;
            foreach (MediaLibraryThreadState state in index.Threads)
            {
                token.ThrowIfCancellationRequested();
                if (!state.Complete || BooruMediaIdentity.IsProviderNamespace(state.Thread)
                    || !summaries.TryGetValue(state.Thread, out var summary) || summary.Revision != state.Revision) continue;
                var items = entries[state.Thread];
                Row candidate = _saved.TryGetValue(state.Thread, out Row? prior) && prior.Summary == summary
                    && (ReferenceEquals(prior.State, state) || prior.State.Manifests.SequenceEqual(state.Manifests))
                    && items.SequenceEqual(prior.Entries) ? prior : new(summary, state, items.ToArray());
                entryCount += candidate.Entries.Length;
                minimumBytes += MediaLibraryIndexCache.PlainLowerBoundBytes(candidate.Entries);
                next.Add(state.Thread, candidate);
            }
            if (next.Count > Math.Min(threadLimit, MediaLibraryIndexCache.ThreadCeiling)
                || entryCount > Math.Min(entryLimit, MediaLibraryIndexCache.EntryCeiling))
            {
                Discard();
                return new(MediaLibraryIndexCacheWriteStatus.TooManyEntries, 0, limit, null);
            }
            if (minimumBytes > limit)
            {
                Discard();
                return new(MediaLibraryIndexCacheWriteStatus.TooLarge, minimumBytes, limit, null);
            }

            ResourceId[] deleted = _saved.Keys.Where(id => !next.ContainsKey(id)).ToArray();
            Row[] changed = next.Where(pair => !_saved.TryGetValue(pair.Key, out Row? prior)
                || !ReferenceEquals(prior, pair.Value)).Select(pair => pair.Value).ToArray();
            if (_file is { } current && deleted.Length == 0 && changed.Length == 0)
                return new(MediaLibraryIndexCacheWriteStatus.Unchanged, current.Size, limit, current);

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (SqliteConnection db = Open(SqliteOpenMode.ReadWriteCreate))
            {
                Scalar(db, null, FormattableString.Invariant($"PRAGMA page_size={PageBytes}"));
                Scalar(db, null, FormattableString.Invariant($"PRAGMA max_page_count={limit / PageBytes}"));
                using SqliteTransaction update = db.BeginTransaction();
                if (_file == null)
                {
                    using SqliteCommand schema = ArchiveSql.Command(db, update, $"""
                        PRAGMA user_version={Version};
                        CREATE TABLE snapshot (scope BLOB NOT NULL, row_count INTEGER NOT NULL, digest BLOB NOT NULL);
                        CREATE TABLE threads (
                            source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, captured TEXT NOT NULL,
                            payload BLOB NOT NULL, digest BLOB NOT NULL, PRIMARY KEY(source, board, thread)
                        );
                        CREATE INDEX threads_capture_order ON threads(captured DESC, source, board, thread);
                        """);
                    schema.ExecuteNonQuery();
                }

                using SqliteCommand remove = ArchiveSql.Command(db, update,
                    "DELETE FROM threads WHERE source=$source AND board=$board AND thread=$thread");
                ArchiveSql.AddIdParameters(remove);
                foreach (ResourceId id in deleted)
                {
                    token.ThrowIfCancellationRequested();
                    ArchiveSql.BindIdParameters(remove, id);
                    remove.ExecuteNonQuery();
                }

                using SqliteCommand upsert = ArchiveSql.Command(db, update, """
                    INSERT INTO threads(source,board,thread,captured,payload,digest)
                    VALUES($source,$board,$thread,$captured,$payload,$digest)
                    ON CONFLICT(source,board,thread) DO UPDATE SET
                        captured=excluded.captured,payload=excluded.payload,digest=excluded.digest
                    """);
                ArchiveSql.AddIdParameters(upsert);
                SqliteParameter order = upsert.Parameters.Add("$captured", SqliteType.Text);
                SqliteParameter payload = upsert.Parameters.Add("$payload", SqliteType.Blob);
                SqliteParameter checksum = upsert.Parameters.Add("$digest", SqliteType.Blob);
                foreach (Row row in changed)
                {
                    token.ThrowIfCancellationRequested();
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(row, MediaLibraryIndexCache.SnapshotWriteOptions);
                    ArchiveSql.BindIdParameters(upsert, row.Summary.Id);
                    order.Value = CaptureOrder(row.Summary);
                    payload.Value = bytes;
                    checksum.Value = SHA256.HashData(bytes);
                    upsert.ExecuteNonQuery();
                }

                using SqliteCommand header = ArchiveSql.Command(db, update, """
                    DELETE FROM snapshot;
                    INSERT INTO snapshot(scope,row_count,digest) VALUES($scope,$count,$digest);
                    """);
                byte[] scopeBytes = JsonSerializer.SerializeToUtf8Bytes(scope);
                header.Parameters.AddWithValue("$scope", scopeBytes);
                header.Parameters.AddWithValue("$count", next.Count);
                header.Parameters.AddWithValue("$digest", HeaderDigest(scopeBytes, next.Count));
                header.ExecuteNonQuery();
                token.ThrowIfCancellationRequested();
                update.Commit();
            }

            _scope = scope;
            _saved = next;
            _file = RegularProfileFile.TryGetIdentity(_path);
            return new(MediaLibraryIndexCacheWriteStatus.Written, _file?.Size ?? 0, limit, _file);
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 13) // SQLITE_FULL from max_page_count.
        {
            Discard();
            return new(MediaLibraryIndexCacheWriteStatus.TooLarge, limit, limit, null);
        }
        catch (Exception error) when (IsCacheError(error))
        {
            Discard();
            throw;
        }
    }

    internal void Discard()
    {
        lock (_gate)
        {
            _scope = null;
            _file = null;
            _saved.Clear();
            foreach (string path in new[] { _path, _path + "-journal", _path + "-wal", _path + "-shm" })
                DeleteCacheFile(path);
        }
    }

    internal void RetireLegacy()
    {
        string directory = Path.GetDirectoryName(_path)!;
        DeleteCacheFile(Path.Combine(directory, MediaLibraryIndexCache.FileName));
        DeleteCacheFile(Path.Combine(directory, MediaLibraryIndexCache.PackedFileName));
        if (!Directory.Exists(directory)) return;
        try
        {
            foreach (string path in Directory.EnumerateFiles(directory, MediaLibraryIndexCache.FileName + ".*.tmp"))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (Guid.TryParseExact(name.AsSpan(name.LastIndexOf('.') + 1), "N", out _)) DeleteCacheFile(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private SqliteConnection Open(SqliteOpenMode mode)
    {
        SqliteConnection db = new(new SqliteConnectionStringBuilder
        {
            DataSource = _path, Mode = mode, Pooling = false, DefaultTimeout = 1
        }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    private static object? Scalar(SqliteConnection db, SqliteTransaction? transaction, string sql)
    {
        using SqliteCommand command = ArchiveSql.Command(db, transaction, sql);
        return command.ExecuteScalar();
    }

    private static bool CanPersist(MediaLibraryEntry entry) => !entry.IsCatalogMedium && entry.ManagedImageId == null
        && !BooruMediaIdentity.IsProviderNamespace(entry.Thread);

    private static byte[] HeaderDigest(byte[] scope, int count)
    {
        Span<byte> size = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(size, count);
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(scope);
        digest.AppendData(size);
        return digest.GetHashAndReset();
    }

    private static string CaptureOrder(ArchiveThreadSummary summary) =>
        ArchiveSql.Date(summary.LastCapturedAt ?? summary.FirstSeenAt);

    private static InvalidDataException Invalid() => new("Invalid archive index snapshot.");

    internal static bool IsCacheError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or SqliteException or JsonException or InvalidCastException or FormatException or ArgumentException
        or NotSupportedException or OverflowException or InvalidOperationException;

    private static void DeleteCacheFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

internal sealed record ArchiveIndexScope(string Database, long Device, long FileId, long FileIdHigh, string MediaRoot, string? Volume);
