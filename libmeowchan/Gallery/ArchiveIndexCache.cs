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
using MeowChan.Diagnostics;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Gallery;

/// <summary>A disposable, per-thread projection. The catalog and manifests remain the authority.</summary>
internal sealed class ArchiveIndexCache(string profileDirectory, ArchiveIndexPreviewLimits previewLimits)
{
    internal const string FileName = "archive-index-v1.db";
    // Keep the file path stable. The index is disposable and a v1 file is rebuilt from the catalog.
    private const int Version = 2;
    private const int PageBytes = 4096;
    private static readonly object[] Gates = Array.ConvertAll(new object?[32], static _ => new object());
    private readonly object _gate = Gates[(uint)ProfileSnapshot.PathComparer.GetHashCode(Path.GetFullPath(profileDirectory)) % (uint)Gates.Length];
    private readonly string _path = Path.Combine(Path.GetFullPath(profileDirectory), "cache", FileName);
    private Dictionary<ResourceId, SavedRow> _saved = new();
    private RegularProfileFileIdentity? _file;
    private ArchiveIndexScope? _scope;

    private sealed record SavedRow(WeakReference<ArchiveThreadBlock> Block, byte[] Digest, int EntryCount, int PayloadBytes)
    {
        internal bool Matches(ArchiveThreadBlock block) => Block.TryGetTarget(out var saved) && ReferenceEquals(saved, block);
    }
    internal bool IsCurrent => _file is { } known && RegularProfileFile.TryGetIdentity(_path) == known;
    internal bool IsPreviewCurrent(ArchiveIndexPreview preview) => RegularProfileFile.TryGetIdentity(_path) == preview.File;

    internal MediaLibraryIndexCacheWrite? LoadedWrite(long limit) => _file is { } file
        ? new(file.Size > limit ? MediaLibraryIndexCacheWriteStatus.TooLarge : MediaLibraryIndexCacheWriteStatus.Unchanged,
            file.Size, limit, file) : null;

    internal ArchiveIndexPreview? LoadPreview(ArchiveIndexScope scope, CancellationToken token)
    {
        lock (_gate) return LoadCore(scope, token, loadBody: false, null, null)?.Preview;
    }

    internal (ArchiveIndexProjection? Projection, ArchiveIndexPreview Preview, long DecodedBytes)? LoadBody(
        ArchiveIndexScope scope, CancellationToken token, ArchiveIndexPreview? publishedPreview,
        Action<CancellationToken>? beforeBody)
    {
        lock (_gate) return LoadCore(scope, token, loadBody: true, publishedPreview, beforeBody);
    }

    private (ArchiveIndexProjection? Projection, ArchiveIndexPreview Preview, long DecodedBytes)? LoadCore(
        ArchiveIndexScope scope, CancellationToken token, bool loadBody,
        ArchiveIndexPreview? publishedPreview, Action<CancellationToken>? beforeBody)
    {
        if (!File.Exists(_path)) return null;
        try
        {
            if (RegularProfileFile.TryGetIdentity(_path) is not { } identity || identity.Size > MediaLibraryIndexCache.MaximumBytes)
                throw Invalid();
            using SqliteConnection db = Open(_path, SqliteOpenMode.ReadOnly);
            using SqlitePagerReads pager = new(db, MediaReadLane.ArchiveIndexPagerEstimate, includeOpenReads: true);
            using SqliteTransaction read = db.BeginTransaction(deferred: true);
            if (Convert.ToInt32(Scalar(db, read, "PRAGMA user_version")) != Version
                || Convert.ToInt32(Scalar(db, read, "PRAGMA page_size")) != PageBytes) throw Invalid();
            using SqliteCommand header = ArchiveSql.Command(db, read, "SELECT scope, row_count, digest, generation FROM snapshot");
            using SqliteDataReader metadata = header.ExecuteReader();
            if (!metadata.Read()) throw Invalid();
            byte[] scopeBytes = JsonSerializer.SerializeToUtf8Bytes(scope);
            int count = metadata.GetInt32(1);
            byte[] generation = (byte[])metadata[3];
            if (count < 0 || count > MediaLibraryIndexCache.ThreadCeiling
                || generation.Length != 16
                || !((byte[])metadata[0]).AsSpan().SequenceEqual(scopeBytes)
                || !((byte[])metadata[2]).AsSpan().SequenceEqual(HeaderDigest(scopeBytes, count, generation))
                || metadata.Read()) throw Invalid();
            metadata.Close();

            ArchiveIndexPreview preview = ReadPreview(db, read, generation, count, identity, token);
            if (!IsPreviewCurrent(preview)) throw Invalid();
            if (!loadBody) return (null, preview, preview.DecodedBytes);
            if (publishedPreview is { } published && published.File == preview.File && published.ThreadCount == count
                && published.Snapshot.ArchiveThreads.SequenceEqual(preview.Snapshot.ArchiveThreads)
                && published.Snapshot.Entries.SequenceEqual(preview.Snapshot.Entries))
                preview = published;
            beforeBody?.Invoke(token);

            using var bodyPhase = PerformanceDiagnostics.Measure("archive.index.cache.body");
            var options = MediaLibraryIndexCache.CreateSnapshotReadOptions(token);
            var loaded = ImmutableDictionary.CreateBuilder<ResourceId, ArchiveThreadBlock>();
            Dictionary<ResourceId, SavedRow> saved = new(count);
            var previewEntries = preview.Snapshot.Entries.ToLookup(entry => entry.Thread);
            var previewSummaries = preview.Snapshot.ArchiveThreads;
            int matchedEntries = 0;
            long decodedBytes = preview.DecodedBytes;
            int entryCount = 0;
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
                decodedBytes += payload.Length;
                if (!SHA256.HashData(payload).AsSpan().SequenceEqual(digest)) throw Invalid();
                ArchiveThreadBlock row = JsonSerializer.Deserialize<ArchiveThreadBlock>(payload, options) ?? throw Invalid();
                ResourceId id = new(rows.GetString(0), rows.GetString(1), rows.GetString(2));
                if (row.Summary == null || row.State == null || row.Entries == null || row.Summary.Id != id
                    || !row.State.Complete || row.State.Thread != id || row.State.Revision != row.Summary.Revision
                    || BooruMediaIdentity.IsProviderNamespace(id) || CaptureOrder(row.Summary) != rows.GetString(3)
                    || row.Entries.Any(entry => entry == null || !CanPersist(entry) || entry.Thread != id
                        || entry.ThreadRevision != row.State.Revision)) throw Invalid();
                if (row.Entries.Length > MediaLibraryIndexCache.EntryCeiling - entryCount) throw Invalid();
                if (loaded.Count < previewSummaries.Count && row.Summary != previewSummaries[loaded.Count]) throw Invalid();
                int entryIndex = 0;
                foreach (var entry in previewEntries[id])
                {
                    while (entryIndex < row.Entries.Length && row.Entries[entryIndex] != entry) entryIndex++;
                    if (entryIndex == row.Entries.Length) throw Invalid();
                    // Preserve the verified entries already in use by the first
                    // presentation so their row state can survive the full bind.
                    row.Entries[entryIndex++] = entry;
                    matchedEntries++;
                }
                if (!loaded.TryAdd(id, row)) throw Invalid();
                entryCount += row.Entries.Length;
                saved.Add(id, new(new(row), digest, row.Entries.Length, payload.Length));
            }
            if (loaded.Count != count || matchedEntries != preview.Snapshot.Entries.Count || !IsPreviewCurrent(preview)) throw Invalid();
            _file = identity;
            _scope = scope;
            _saved = saved;
            return (new ArchiveIndexProjection(loaded.ToImmutable()), preview, decodedBytes);
        }
        catch (Exception error) when (IsCacheError(error))
        {
            token.ThrowIfCancellationRequested();
            Discard();
            return null;
        }
    }

    private ArchiveIndexPreview ReadPreview(SqliteConnection db, SqliteTransaction read, byte[] generation,
        int count, RegularProfileFileIdentity identity, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using SqliteCommand select = ArchiveSql.Command(db, read, """
            SELECT summaries, entries, digest FROM first_page
            WHERE generation=$generation AND length(summaries) BETWEEN 2 AND $max AND length(entries) BETWEEN 2 AND $max
                AND length(digest)=32
            """);
        select.Parameters.AddWithValue("$generation", generation);
        select.Parameters.AddWithValue("$max", previewLimits.PartBytes);
        using SqliteDataReader row = select.ExecuteReader();
        if (!row.Read()) throw Invalid();
        byte[] summaryBytes = (byte[])row[0], entryBytes = (byte[])row[1];
        if (!((byte[])row[2]).AsSpan().SequenceEqual(PreviewDigest(generation, summaryBytes, entryBytes)) || row.Read()) throw Invalid();
        var options = MediaLibraryIndexCache.CreateSnapshotReadOptions(token);
        var summaries = JsonSerializer.Deserialize<ArchiveThreadSummary[]>(summaryBytes, options) ?? throw Invalid();
        var entries = JsonSerializer.Deserialize<MediaLibraryEntry[]>(entryBytes, options) ?? throw Invalid();
        if (summaries.Length > Math.Min(count, previewLimits.ThreadLimit)
            || entries.Length > previewLimits.EntryLimit || count == 0 && entries.Length != 0) throw Invalid();
        Dictionary<ResourceId, ArchiveThreadSummary> byId = new(summaries.Length);
        foreach (var summary in summaries)
        {
            if (summary == null) throw Invalid();
            ArchiveValidation.ValidateId(summary.Id);
            if (BooruMediaIdentity.IsProviderNamespace(summary.Id) || !byId.TryAdd(summary.Id, summary)) throw Invalid();
        }
        foreach (var entry in entries)
        {
            if (entry == null || !CanPreview(entry)
                || byId.TryGetValue(entry.Thread, out var summary) && entry.ThreadRevision != summary.Revision) throw Invalid();
        }
        return new(new MediaLibrarySnapshot(entries, [], [], complete: false, archiveThreads: Array.AsReadOnly(summaries)),
            count, identity, summaryBytes.Length + entryBytes.Length);
    }

    internal MediaLibraryIndexCacheWrite Save(ArchiveIndexScope scope, ArchiveIndexProjection index, long limit,
        int entryLimit, int threadLimit, CancellationToken token)
    {
        lock (_gate) return SaveCore(scope, index, Math.Min(limit, MediaLibraryIndexCache.MaximumBytes), entryLimit, threadLimit, token);
    }

    private MediaLibraryIndexCacheWrite SaveCore(ArchiveIndexScope scope, ArchiveIndexProjection index, long limit,
        int entryLimit, int threadLimit, CancellationToken token)
    {
        string? temporary = null;
        try
        {
            bool current = _scope == scope && IsCurrent;
            // SQLite cannot lower max_page_count below the existing page count.
            // Build a smaller replacement beside the old file and publish only after commit.
            bool incremental = current && _file?.Size <= limit;
            List<ArchiveThreadBlock> changed = new();
            long entryCount = 0;
            long minimumBytes = 0;
            int count = 0;
            foreach (ArchiveThreadBlock block in index.Blocks)
            {
                token.ThrowIfCancellationRequested();
                if (!CanPersist(block)) continue;
                count++;
                if (current && _saved.TryGetValue(block.Summary.Id, out var saved) && saved.Matches(block)
                    && (incremental || saved.EntryCount == block.Entries.Length))
                {
                    entryCount += saved.EntryCount;
                    minimumBytes += saved.PayloadBytes;
                    if (!incremental) changed.Add(block);
                }
                else
                {
                    var entries = block.Entries.All(CanPersist) ? block.Entries : block.Entries.Where(CanPersist).ToArray();
                    changed.Add(ReferenceEquals(entries, block.Entries) ? block : block with { Entries = entries });
                    entryCount += entries.Length;
                    minimumBytes += MediaLibraryIndexCache.PlainLowerBoundBytes(entries);
                }
            }
            if (count > Math.Min(threadLimit, MediaLibraryIndexCache.ThreadCeiling)
                || entryCount > Math.Min(entryLimit, MediaLibraryIndexCache.EntryCeiling))
                return new(MediaLibraryIndexCacheWriteStatus.TooManyEntries, 0, limit, null);
            if (minimumBytes > limit || limit < PageBytes)
                return new(MediaLibraryIndexCacheWriteStatus.TooLarge, minimumBytes, limit, null);

            ResourceId[] deleted = incremental
                ? _saved.Keys.Where(id => !index.ById.TryGetValue(id, out var block) || !CanPersist(block)).ToArray() : [];
            if (incremental && deleted.Length == 0 && changed.Count == 0)
                return LoadedWrite(limit)!;

            List<(ResourceId Id, SavedRow Row)> updated = new(changed.Count);
            bool diskChanged = !incremental || deleted.Length != 0;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (!incremental) temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (SqliteConnection db = Open(temporary ?? _path, SqliteOpenMode.ReadWriteCreate))
            {
                using SqlitePagerReads reads = new(db, MediaReadLane.ArchiveIndexPagerEstimate, includeOpenReads: true);
                Scalar(db, null, FormattableString.Invariant($"PRAGMA page_size={PageBytes}"));
                Scalar(db, null, FormattableString.Invariant($"PRAGMA max_page_count={limit / PageBytes}"));
                using SqliteTransaction update = db.BeginTransaction();
                if (!incremental)
                {
                    using SqliteCommand schema = ArchiveSql.Command(db, update, $"""
                        PRAGMA user_version={Version};
                        CREATE TABLE snapshot (scope BLOB NOT NULL, row_count INTEGER NOT NULL, digest BLOB NOT NULL, generation BLOB NOT NULL);
                        CREATE TABLE first_page (
                            generation BLOB NOT NULL PRIMARY KEY, summaries BLOB NOT NULL, entries BLOB NOT NULL, digest BLOB NOT NULL
                        );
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
                foreach (var row in changed)
                {
                    token.ThrowIfCancellationRequested();
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(row, MediaLibraryIndexCache.SnapshotWriteOptions);
                    byte[] digest = SHA256.HashData(bytes);
                    ResourceId id = row.Summary.Id;
                    updated.Add((id, new(new(index.ById[id]), digest, row.Entries.Length, bytes.Length)));
                    if (incremental && _saved.TryGetValue(id, out var saved) && digest.AsSpan().SequenceEqual(saved.Digest)) continue;
                    diskChanged = true;
                    ArchiveSql.BindIdParameters(upsert, id);
                    order.Value = CaptureOrder(row.Summary);
                    payload.Value = bytes;
                    checksum.Value = digest;
                    upsert.ExecuteNonQuery();
                }

                if (diskChanged)
                {
                    byte[] generation = Guid.NewGuid().ToByteArray();
                    SavePreview(db, update, index, generation, token);
                    using SqliteCommand header = ArchiveSql.Command(db, update, """
                        DELETE FROM snapshot;
                        INSERT INTO snapshot(scope,row_count,digest,generation) VALUES($scope,$count,$digest,$generation);
                        """);
                    byte[] scopeBytes = JsonSerializer.SerializeToUtf8Bytes(scope);
                    header.Parameters.AddWithValue("$scope", scopeBytes);
                    header.Parameters.AddWithValue("$count", count);
                    header.Parameters.AddWithValue("$digest", HeaderDigest(scopeBytes, count, generation));
                    header.Parameters.AddWithValue("$generation", generation);
                    header.ExecuteNonQuery();
                }
                token.ThrowIfCancellationRequested();
                update.Commit();
            }

            if (temporary != null)
            {
                File.Move(temporary, _path, overwrite: true);
                _saved.Clear();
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
            return new(MediaLibraryIndexCacheWriteStatus.TooLarge, limit, limit, null);
        }
        finally
        {
            if (temporary != null) DeleteCacheFile(temporary);
        }
    }

    private void SavePreview(SqliteConnection db, SqliteTransaction update, ArchiveIndexProjection index, byte[] generation,
        CancellationToken token)
    {
        var blocks = index.Blocks.Where(CanPersist);
        byte[] summaries = BoundedArray(blocks.Select(block => block.Summary).Take(previewLimits.ThreadLimit), token);
        byte[] entries = BoundedArray(blocks.SelectMany(block => block.Entries).Where(CanPreview).Take(previewLimits.EntryLimit), token);
        using SqliteCommand command = ArchiveSql.Command(db, update, """
            DELETE FROM first_page;
            INSERT INTO first_page(generation,summaries,entries,digest) VALUES($generation,$summaries,$entries,$digest);
            """);
        command.Parameters.AddWithValue("$generation", generation);
        command.Parameters.AddWithValue("$summaries", summaries);
        command.Parameters.AddWithValue("$entries", entries);
        command.Parameters.AddWithValue("$digest", PreviewDigest(generation, summaries, entries));
        command.ExecuteNonQuery();
    }

    private byte[] BoundedArray<T>(IEnumerable<T> items, CancellationToken token)
    {
        using MemoryStream payload = new();
        payload.WriteByte((byte)'[');
        foreach (T item in items)
        {
            token.ThrowIfCancellationRequested();
            byte[] element = JsonSerializer.SerializeToUtf8Bytes(item, MediaLibraryIndexCache.SnapshotWriteOptions);
            bool needsComma = payload.Length > 1;
            if (payload.Length + element.Length + (needsComma ? 2 : 1) > previewLimits.PartBytes) break;
            if (needsComma) payload.WriteByte((byte)',');
            payload.Write(element);
        }
        payload.WriteByte((byte)']');
        return payload.ToArray();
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

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        SqliteConnection db = new(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 1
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

    private static bool CanPreview(MediaLibraryEntry entry) => entry.Presence == MediaLibraryPresence.Present && CanPersist(entry);

    private static byte[] HeaderDigest(byte[] scope, int count, byte[] generation)
    {
        Span<byte> size = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(size, count);
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(scope);
        digest.AppendData(size);
        digest.AppendData(generation);
        return digest.GetHashAndReset();
    }

    private static byte[] PreviewDigest(byte[] generation, byte[] summaries, byte[] entries)
    {
        Span<byte> size = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(size, summaries.Length);
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(generation);
        digest.AppendData(size);
        digest.AppendData(summaries);
        digest.AppendData(entries);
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
