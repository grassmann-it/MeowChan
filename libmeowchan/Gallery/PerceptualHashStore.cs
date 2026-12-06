using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;
using MeowChan.Persistence;

namespace MeowChan.Gallery;

/// <summary>Derived profile cache. The caller serializes initialization/writes and owns profile admission.</summary>
internal sealed class PerceptualHashStore(string profile, int maxMiB, long maxWarmBytes = 16 * 1048576L)
{
    internal const string FileName = "media-phash.db";
    private const int Version = 1;
    // The v1 kind column is already part of the primary key. Old readers only load 'photo'.
    private const string VideoPosterKindPrefix = "video-poster:";
    private readonly string _path = Path.Combine(profile, FileName);
    private readonly record struct WarmHash(PhotoHashKey Key, ulong Hash, long Bytes);
    private readonly Dictionary<PhotoHashKey, LinkedListNode<WarmHash>> _warm = new();
    private readonly LinkedList<WarmHash> _recent = new();
    private long _warmBytes;
    internal long WarmBytes { get { lock (_warm) return _warmBytes; } }

    internal void ClearWarm()
    {
        lock (_warm)
        {
            _warm.Clear();
            _warm.TrimExcess();
            _recent.Clear();
            _warmBytes = 0;
        }
    }

    private void Warm(PhotoHashKey key, ulong hash)
    {
        // Charge key strings, recency node and dictionary backing arrays.
        long bytes = 160L + (key.Sha256.Length + (key.PosterSha256?.Length ?? 0)) * 2L;
        if (bytes > maxWarmBytes) return;
        lock (_warm)
        {
            if (_warm.TryGetValue(key, out var previous))
            {
                _recent.Remove(previous);
                _recent.AddLast(previous);
                return;
            }
            while (_warmBytes > maxWarmBytes - bytes && _recent.First is { } oldest)
            {
                _warmBytes -= oldest.Value.Bytes;
                _warm.Remove(oldest.Value.Key);
                _recent.RemoveFirst();
            }
            _warm.Add(key, _recent.AddLast(new WarmHash(key, hash, bytes)));
            _warmBytes += bytes;
        }
    }

    internal bool TryGet(PhotoHashKey key, out ulong hash)
    {
        using var lookup = new Lookup(this);
        return lookup.TryGet(key, out hash);
    }

    internal Lookup OpenLookup() => new(this);

    // Opens SQLite lazily. Each scalar statement releases its read lock before returning,
    // allowing the indexer's writer to publish progress during a long foreground search.
    internal sealed class Lookup(PerceptualHashStore store) : IDisposable
    {
        private SqliteConnection? _db;
        private SqliteCommand? _read;

        internal bool TryGet(PhotoHashKey key, out ulong hash)
        {
            lock (store._warm)
            {
                if (store._warm.TryGetValue(key, out var warm))
                {
                    store._recent.Remove(warm);
                    store._recent.AddLast(warm);
                    hash = warm.Value.Hash;
                    return true;
                }
            }

            if (_read == null)
            {
                _db = store.Open(SqliteOpenMode.ReadOnly);
                if (!Equals(Scalar(_db, "PRAGMA user_version"), (long)Version))
                    throw new IOException("The photo hash cache version changed.");
                _read = _db.CreateCommand();
                _read.CommandText = """
                    SELECT hash FROM photo_hashes
                    WHERE algorithm=$algorithm AND kind=$kind AND sha=$sha AND length=$length
                    """;
                _read.Parameters.AddWithValue("$algorithm", PerceptualHash.Algorithm);
                _read.Parameters.Add("$kind", SqliteType.Text);
                _read.Parameters.Add("$sha", SqliteType.Text);
                _read.Parameters.Add("$length", SqliteType.Integer);
            }
            _read.Parameters["$kind"].Value = KindOf(key);
            _read.Parameters["$sha"].Value = key.Sha256;
            _read.Parameters["$length"].Value = key.Length;
            object? value = _read.ExecuteScalar();
            hash = 0;
            if (value is null) return false;
            if (value is not byte[] { Length: 8 } bytes) throw new InvalidDataException("Invalid photo hash.");
            hash = BinaryPrimitives.ReadUInt64BigEndian(bytes);
            store.Warm(key, hash);
            return true;
        }

        public void Dispose()
        {
            _read?.Dispose();
            _db?.Dispose();
        }
    }

    internal IEnumerable<(PhotoHashKey Key, ulong Hash)> ReadPhotos(int pageSize, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        using SqliteConnection db = Open(SqliteOpenMode.ReadOnly);
        if (!Equals(Scalar(db, "PRAGMA user_version"), (long)Version))
            throw new IOException("The photo hash cache version changed.");
        using SqliteCommand query = db.CreateCommand();
        query.CommandText = """
            SELECT sha,length,hash FROM photo_hashes
            WHERE algorithm=$algorithm AND kind='photo' AND (sha,length)>($sha,$length)
            ORDER BY sha,length LIMIT $limit
            """;
        query.Parameters.AddWithValue("$algorithm", PerceptualHash.Algorithm);
        query.Parameters.AddWithValue("$limit", pageSize);
        var sha = query.Parameters.AddWithValue("$sha", "");
        var length = query.Parameters.AddWithValue("$length", 0L);
        List<(PhotoHashKey Key, ulong Hash)> page = new(pageSize);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            page.Clear();
            using (SqliteDataReader rows = query.ExecuteReader())
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (rows.GetValue(2) is not byte[] { Length: 8 } hash) throw new InvalidDataException("Invalid photo hash.");
                    page.Add((new(rows.GetString(0), rows.GetInt64(1)), BinaryPrimitives.ReadUInt64BigEndian(hash)));
                }
            // No SQLite read lock is held during use of this page.
            foreach (var row in page) yield return row;
            if (page.Count < pageSize) yield break;
            sha.Value = page[^1].Key.Sha256;
            length.Value = page[^1].Key.Length;
        }
    }

    private static string KindOf(PhotoHashKey key) =>
        key.PosterSha256 == null ? "photo" : VideoPosterKindPrefix + key.PosterSha256;

    private volatile bool _full;
    internal bool Full => _full;

    internal bool Initialize(CancellationToken token)
    {
        RequirePlainFiles();
        try { return Load(token); }
        catch (Exception error) when (error is InvalidDataException or SqliteException { SqliteErrorCode: 11 or 26 })
        {
            token.ThrowIfCancellationRequested();
            Reset();
            return Load(token);
        }
    }

    private bool Load(CancellationToken token)
    {
        bool recovery = File.Exists(_path + "-journal") || File.Exists(_path + "-wal");
        if (recovery && File.Exists(_path))
        {
            try
            {
                using SqliteConnection read = Open(SqliteOpenMode.ReadOnly);
                if (Scalar(read, "PRAGMA user_version") is long versionRead && (versionRead > Version || versionRead < 0))
                    return false;
            }
            catch (SqliteException error) when (error.SqliteErrorCode == 8)
            {
                // A crash can leave a hot rollback journal. Only recover our known rollback
                // schema. A WAL can hide a newer schema than the DB header, so don't touch it.
                if (File.Exists(_path + "-wal") || !HasSupportedHeader()) return false;
            }
        }
        using SqliteConnection db = Open();
        long version = (long)Scalar(db, "PRAGMA user_version")!;
        // No PRAGMA that writes or schema access before rejecting an unknown version.
        if (version > Version || version < 0) return false;
        if (version == 0)
        {
            using SqliteCommand create = db.CreateCommand();
            create.CommandText = """
                BEGIN;
                CREATE TABLE photo_hashes (
                    algorithm TEXT NOT NULL, kind TEXT NOT NULL, sha TEXT NOT NULL,
                    length INTEGER NOT NULL, hash BLOB NOT NULL CHECK(length(hash)=8),
                    PRIMARY KEY (algorithm, kind, sha, length)
                ) WITHOUT ROWID;
                PRAGMA user_version=1;
                COMMIT;
                """;
            try { create.ExecuteNonQuery(); }
            catch (SqliteException error) when (error.SqliteErrorCode == 1)
            { throw new InvalidDataException("Invalid unversioned photo hash cache.", error); }
        }
        if ((long)Scalar(db, "PRAGMA page_count")! > PageLimit(db))
        {
            // A reduced limit applies on reopening. There is no authoritative data to migrate.
            db.Close();
            Reset();
            return Load(token);
        }
        if ((recovery && !Equals(Scalar(db, "PRAGMA quick_check(1)"), "ok"))
            || (long)Scalar(db, "SELECT count(*) FROM sqlite_schema WHERE name='photo_hashes' AND type='table'")! != 1)
            throw new InvalidDataException("Invalid photo hash cache.");
        token.ThrowIfCancellationRequested();
        using SqliteCommand query = db.CreateCommand();
        query.CommandText = "SELECT sha,length,hash,kind FROM photo_hashes LIMIT 0";
        using SqliteDataReader rows = ReadRows(query); // Validate the shape, without scanning or materializing hashes.
        return true;
    }

    internal void Remember(PhotoHashKey key, ulong hash) => RememberBatch([(key, hash)]);

    internal void RememberBatch(IReadOnlyList<(PhotoHashKey Key, ulong Hash)> batch)
    {
        if (Full || batch.Count == 0) return;
        using SqliteConnection db = Open();
        if (!Equals(Scalar(db, "PRAGMA user_version"), (long)Version))
            throw new IOException("The photo hash cache version changed.");
        Scalar(db, $"PRAGMA max_page_count={PageLimit(db)}");
        var inserted = new List<(PhotoHashKey Key, ulong Hash)>(batch.Count);
        try
        {
            using SqliteTransaction transaction = db.BeginTransaction(deferred: false);
            using SqliteCommand write = db.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = "INSERT OR IGNORE INTO photo_hashes VALUES ($algorithm,$kind,$sha,$length,$hash)";
            write.Parameters.AddWithValue("$algorithm", PerceptualHash.Algorithm);
            var kind = write.Parameters.Add("$kind", SqliteType.Text);
            var sha = write.Parameters.Add("$sha", SqliteType.Text);
            var length = write.Parameters.Add("$length", SqliteType.Integer);
            byte[] bytes = new byte[8];
            write.Parameters.AddWithValue("$hash", bytes);
            foreach (var (key, hash) in batch)
            {
                kind.Value = KindOf(key);
                sha.Value = key.Sha256;
                length.Value = key.Length;
                BinaryPrimitives.WriteUInt64BigEndian(bytes, hash);
                if (write.ExecuteNonQuery() != 0) inserted.Add((key, hash));
            }
            transaction.Commit();
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 13)
        {
            // SQLite can roll back the entire transaction on FULL; publish nothing from it.
            _full = true;
            return;
        }
        foreach (var (key, hash) in inserted) Warm(key, hash);
    }

    private long PageLimit(SqliteConnection db) =>
        (maxMiB * 1048576L) / (long)Scalar(db, "PRAGMA page_size")!;

    private static object? Scalar(SqliteConnection db, string sql)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static SqliteDataReader ReadRows(SqliteCommand query)
    {
        try { return query.ExecuteReader(); }
        catch (SqliteException error) when (error.SqliteErrorCode == 1)
        { throw new InvalidDataException("Invalid photo hash cache schema.", error); }
    }

    private SqliteConnection Open(SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        RequirePlainFiles();
        SqliteConnection db = new(new SqliteConnectionStringBuilder
        { DataSource = _path, Mode = mode, Pooling = false, DefaultTimeout = 1 }.ToString());
        try
        {
            db.Open();
            Scalar(db, "PRAGMA cache_size=-512");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static readonly string[] Suffixes = ["", "-journal", "-wal", "-shm"];

    private bool HasSupportedHeader()
    {
        using FileStream file = RegularProfileFile.OpenRead(_path);
        Span<byte> header = stackalloc byte[64];
        return file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
            && header.StartsWith("SQLite format 3\0"u8)
            && BinaryPrimitives.ReadInt32BigEndian(header[60..64]) is 0 or Version;
    }

    private void RequirePlainFiles()
    {
        foreach (string suffix in Suffixes)
        {
            try
            {
                if ((RegularProfileFile.GetEntryAttributes(_path + suffix) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0
                    || RegularProfileFile.TryGetIdentity(_path + suffix) is null)
                    throw new IOException("The photo hash cache is not a private regular file.");
            }
            catch (FileNotFoundException) { }
        }
    }

    private void Reset()
    {
        RequirePlainFiles();
        foreach (string suffix in Suffixes) File.Delete(_path + suffix);
        ClearWarm();
    }
}
