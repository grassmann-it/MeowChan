using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;
using MeowChan.Persistence;

namespace MeowChan.Gallery;

/// <summary>Derived profile cache. The caller serializes initialization/writes and owns profile admission.</summary>
internal sealed class PerceptualHashStore(string profile, int maxMiB)
{
    internal const string FileName = "media-phash.db";
    private const int Version = 1;
    // The v1 kind column is already part of the primary key. Old readers only load 'photo'.
    private const string VideoPosterKindPrefix = "video-poster:";
    private readonly string _path = Path.Combine(profile, FileName);
    private ImmutableDictionary<PhotoHashKey, ulong> _hashes = ImmutableDictionary<PhotoHashKey, ulong>.Empty;
    internal ImmutableDictionary<PhotoHashKey, ulong> Hashes => Volatile.Read(ref _hashes);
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
        using SqliteCommand query = db.CreateCommand();
        query.CommandText = "SELECT sha, length, hash, kind FROM photo_hashes WHERE algorithm=$algorithm AND (kind='photo' OR kind GLOB 'video-poster:*')";
        query.Parameters.AddWithValue("$algorithm", PerceptualHash.Algorithm);
        using SqliteDataReader rows = ReadRows(query);
        var hashes = ImmutableDictionary.CreateBuilder<PhotoHashKey, ulong>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            if (rows.GetValue(2) is not byte[] { Length: 8 } hash) throw new InvalidDataException("Invalid photo hash.");
            string kind = rows.GetString(3);
            string? poster = kind == "photo" ? null : kind[VideoPosterKindPrefix.Length..];
            if (poster != null && (poster.Length != 64 || !poster.All(char.IsAsciiHexDigit))) continue;
            hashes[new(rows.GetString(0), rows.GetInt64(1), poster)] = BinaryPrimitives.ReadUInt64BigEndian(hash);
        }
        Volatile.Write(ref _hashes, hashes.ToImmutable());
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
                if (Hashes.ContainsKey(key)) continue;
                kind.Value = key.PosterSha256 == null ? "photo" : VideoPosterKindPrefix + key.PosterSha256;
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
        if (inserted.Count != 0)
        {
            var hashes = Hashes.ToBuilder();
            foreach (var (key, hash) in inserted) hashes.Add(key, hash);
            Volatile.Write(ref _hashes, hashes.ToImmutable());
        }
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
        try { db.Open(); return db; }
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
        Volatile.Write(ref _hashes, ImmutableDictionary<PhotoHashKey, ulong>.Empty);
    }
}
