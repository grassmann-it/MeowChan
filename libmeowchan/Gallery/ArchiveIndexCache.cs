using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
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
    private Dictionary<ResourceId, SavedRow> _saved = new();
    private RegularProfileFileIdentity? _file;
    private ArchiveIndexScope? _scope;

    private sealed record SavedRow(WeakReference<ArchiveThreadBlock> Block, byte[] Digest, int EntryCount, long MinimumBytes)
    {
        internal bool Matches(ArchiveThreadBlock block) => Block.TryGetTarget(out var saved) && ReferenceEquals(saved, block);
    }
    internal bool IsCurrent => _file is { } known && RegularProfileFile.TryGetIdentity(_path) == known;

    internal MediaLibraryIndexCacheWrite? LoadedWrite(long limit) => _file is { } file
        ? new(MediaLibraryIndexCacheWriteStatus.Unchanged, file.Size, limit, file) : null;

    internal ArchiveIndexProjection? Load(ArchiveIndexScope scope, long limit, CancellationToken token,
        Action<ArchiveIndexPreview>? publishPreview = null)
    {
        lock (_gate) return LoadCore(scope, limit, token, publishPreview);
    }

    private ArchiveIndexProjection? LoadCore(ArchiveIndexScope scope, long limit, CancellationToken token,
        Action<ArchiveIndexPreview>? publishPreview)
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
            var loaded = ImmutableDictionary.CreateBuilder<ResourceId, ArchiveThreadBlock>();
            Dictionary<ResourceId, SavedRow> saved = new(count);
            List<ArchiveThreadBlock>? prefix = publishPreview != null && count > ArchiveIndexPreview.ThreadLimit
                ? new(ArchiveIndexPreview.ThreadLimit) : null;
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
                byte[] digest = (byte[])rows[5];
                if (!SHA256.HashData(payload).AsSpan().SequenceEqual(digest)) throw Invalid();
                ArchiveThreadBlock row = JsonSerializer.Deserialize<ArchiveThreadBlock>(payload, options) ?? throw Invalid();
                ResourceId id = new(rows.GetString(0), rows.GetString(1), rows.GetString(2));
                if (row.Summary == null || row.State == null || row.Entries == null || row.Summary.Id != id
                    || !row.State.Complete || row.State.Thread != id || row.State.Revision != row.Summary.Revision
                    || BooruMediaIdentity.IsProviderNamespace(id) || CaptureOrder(row.Summary) != rows.GetString(3)
                    || row.Entries.Any(entry => entry == null || !CanPersist(entry) || entry.Thread != id
                        || entry.ThreadRevision != row.State.Revision)
                    || !loaded.TryAdd(id, row)) throw Invalid();
                saved.Add(id, new(new(row), digest, row.Entries.Length, MediaLibraryIndexCache.PlainLowerBoundBytes(row.Entries)));

                if (prefix == null) continue;
                prefix.Add(row);
                if (prefix.Count != ArchiveIndexPreview.ThreadLimit) continue;
                if (RegularProfileFile.TryGetIdentity(_path) == identity)
                {
                    var entries = prefix.SelectMany(item => item.Entries)
                        .Where(entry => entry.Presence == MediaLibraryPresence.Present).Take(ArchiveIndexPreview.EntryLimit);
                    var threads = prefix.Select(item => item.Summary).ToArray();
                    publishPreview?.Invoke(new(new MediaLibrarySnapshot(entries, [], [], complete: false,
                        archiveThreads: Array.AsReadOnly(threads)), count));
                }
                prefix = null;
            }
            if (loaded.Count != count || RegularProfileFile.TryGetIdentity(_path) != identity) throw Invalid();
            _file = identity;
            _scope = scope;
            _saved = saved;
            return new(loaded.ToImmutable());
        }
        catch (Exception error) when (IsCacheError(error))
        {
            token.ThrowIfCancellationRequested();
            Discard();
            return null;
        }
    }

    internal MediaLibraryIndexCacheWrite Save(ArchiveIndexScope scope, ArchiveIndexProjection index, long limit,
        int entryLimit, int threadLimit, CancellationToken token)
    {
        lock (_gate) return SaveCore(scope, index, limit, entryLimit, threadLimit, token);
    }

    private MediaLibraryIndexCacheWrite SaveCore(ArchiveIndexScope scope, ArchiveIndexProjection index, long limit,
        int entryLimit, int threadLimit, CancellationToken token)
    {
        try
        {
            if (_scope != scope || _file != RegularProfileFile.TryGetIdentity(_path) || _file?.Size > limit)
                Discard();

            List<(ArchiveThreadBlock Block, long MinimumBytes)> changed = new();
            long entryCount = 0;
            long minimumBytes = 0;
            int count = 0;
            foreach (ArchiveThreadBlock block in index.Blocks)
            {
                token.ThrowIfCancellationRequested();
                if (!CanPersist(block)) continue;
                count++;
                if (_saved.TryGetValue(block.Summary.Id, out var saved) && saved.Matches(block))
                {
                    entryCount += saved.EntryCount;
                    minimumBytes += saved.MinimumBytes;
                }
                else
                {
                    var entries = block.Entries.All(CanPersist) ? block.Entries : block.Entries.Where(CanPersist).ToArray();
                    long bytes = MediaLibraryIndexCache.PlainLowerBoundBytes(entries);
                    changed.Add((ReferenceEquals(entries, block.Entries) ? block : block with { Entries = entries }, bytes));
                    entryCount += entries.Length;
                    minimumBytes += bytes;
                }
            }
            if (count > Math.Min(threadLimit, MediaLibraryIndexCache.ThreadCeiling)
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

            ResourceId[] deleted = _saved.Keys.Where(id => !index.ById.TryGetValue(id, out var block) || !CanPersist(block)).ToArray();
            if (_file is { } current && deleted.Length == 0 && changed.Count == 0)
                return new(MediaLibraryIndexCacheWriteStatus.Unchanged, current.Size, limit, current);

            List<(ResourceId Id, SavedRow Row)> updated = new(changed.Count);
            bool diskChanged = _file == null || deleted.Length != 0;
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
                foreach (var (row, minimum) in changed)
                {
                    token.ThrowIfCancellationRequested();
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(row, MediaLibraryIndexCache.SnapshotWriteOptions);
                    byte[] digest = SHA256.HashData(bytes);
                    ResourceId id = row.Summary.Id;
                    updated.Add((id, new(new(index.ById[id]), digest, row.Entries.Length, minimum)));
                    if (_saved.TryGetValue(id, out var saved) && digest.AsSpan().SequenceEqual(saved.Digest)) continue;
                    diskChanged = true;
                    ArchiveSql.BindIdParameters(upsert, id);
                    order.Value = CaptureOrder(row.Summary);
                    payload.Value = bytes;
                    checksum.Value = digest;
                    upsert.ExecuteNonQuery();
                }

                if (diskChanged)
                {
                    using SqliteCommand header = ArchiveSql.Command(db, update, """
                        DELETE FROM snapshot;
                        INSERT INTO snapshot(scope,row_count,digest) VALUES($scope,$count,$digest);
                        """);
                    byte[] scopeBytes = JsonSerializer.SerializeToUtf8Bytes(scope);
                    header.Parameters.AddWithValue("$scope", scopeBytes);
                    header.Parameters.AddWithValue("$count", count);
                    header.Parameters.AddWithValue("$digest", HeaderDigest(scopeBytes, count));
                    header.ExecuteNonQuery();
                }
                token.ThrowIfCancellationRequested();
                update.Commit();
            }

            _scope = scope;
            foreach (ResourceId id in deleted) _saved.Remove(id);
            foreach (var (id, row) in updated) _saved[id] = row;
            _file = RegularProfileFile.TryGetIdentity(_path);
            return new(diskChanged ? MediaLibraryIndexCacheWriteStatus.Written : MediaLibraryIndexCacheWriteStatus.Unchanged,
                _file?.Size ?? 0, limit, _file);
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
            _saved = new();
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

    private static bool CanPersist(ArchiveThreadBlock block) => block.State is { Complete: true } state
        && state.Revision == block.Summary.Revision && !BooruMediaIdentity.IsProviderNamespace(block.Summary.Id);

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
