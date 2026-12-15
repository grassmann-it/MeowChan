using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Gallery;

internal readonly record struct PhotoLibraryOccurrence(long Row, MediaLibraryEntry Entry, string Generation);

/// <summary>Disposable, disk-backed projection of eligible local occurrences. SQL rows carry no authority to open files.</summary>
internal sealed class PhotoLibraryProjection : IDisposable
{
    internal const int SqliteCacheKiB = 1024;

    private readonly object _gate = new();
    private readonly SqliteConnection _db;
    private readonly long _photoFileBytes;
    private SqliteTransaction? _write;
    private SqliteCommand? _entry, _manifest, _oversized;
    private int _owners = 1;
    private bool _disposed;

    internal PhotoLibraryProjection(long photoFileBytes)
    {
        _photoFileBytes = photoFileBytes;
        // An empty SQLite filename creates a private temporary file, removed by SQLite
        // on close. Use a file pager and allow dirty pages to spill during the build.
        _db = new(new SqliteConnectionStringBuilder { DataSource = "", Pooling = false }.ToString());
        try
        {
            _db.Open();
            using var schema = Command($"""
                PRAGMA temp_store=FILE;
                PRAGMA journal_mode=OFF;
                PRAGMA cache_size=-{SqliteCacheKiB};
                CREATE TABLE manifest (id INTEGER PRIMARY KEY, directory TEXT UNIQUE, generation TEXT, identity BLOB);
                CREATE TABLE occurrence (
                    id INTEGER PRIMARY KEY, kind INTEGER NOT NULL, sha TEXT NOT NULL, length INTEGER NOT NULL,
                    directory TEXT NOT NULL, folder_generation TEXT, occurrence BLOB UNIQUE, entry BLOB NOT NULL
                );
                CREATE INDEX content ON occurrence(kind, sha, length);
                CREATE INDEX byte_occurrence ON occurrence(sha, length, directory);
                CREATE TABLE poster (path TEXT PRIMARY KEY, identity BLOB NOT NULL, sha TEXT NOT NULL) WITHOUT ROWID;
                CREATE TABLE oversized_photo (sha TEXT NOT NULL, length INTEGER NOT NULL, PRIMARY KEY (sha, length)) WITHOUT ROWID;
                """);
            schema.ExecuteNonQuery();
            _write = _db.BeginTransaction();
            _entry = Command("""
                INSERT OR IGNORE INTO occurrence(kind,sha,length,directory,folder_generation,occurrence,entry)
                VALUES($kind,$sha,$length,$directory,$folder,$occurrence,$entry)
                """, ("$kind", 0), ("$sha", ""), ("$length", 0L), ("$directory", ""), ("$folder", DBNull.Value),
                ("$occurrence", Array.Empty<byte>()), ("$entry", Array.Empty<byte>()));
            _manifest = Command("""
                INSERT INTO manifest(directory,generation,identity) VALUES($directory,$generation,$identity)
                ON CONFLICT(directory) DO UPDATE SET generation=NULL,identity=NULL
                WHERE manifest.generation IS NOT excluded.generation OR manifest.identity IS NOT excluded.identity
                """, ("$directory", ""), ("$generation", DBNull.Value), ("$identity", DBNull.Value));
            _oversized = Command("INSERT OR IGNORE INTO oversized_photo(sha,length) VALUES($sha,$length)",
                ("$sha", ""), ("$length", 0L));
        }
        catch
        {
            Close();
            throw;
        }
    }

    internal void Add(MediaLibraryEntry entry)
    {
        bool photo = entry.Kind == SavedMediaKind.Image;
        if (PhotoHashKey.Of(entry, long.MaxValue, photo ? SavedMediaKind.Image : SavedMediaKind.Video) is not { } key)
            return;
        if (photo && key.Length > _photoFileBytes)
        {
            var oversized = _oversized ?? throw new InvalidOperationException();
            oversized.Parameters["$sha"].Value = key.Sha256;
            oversized.Parameters["$length"].Value = key.Length;
            oversized.ExecuteNonQuery();
            return;
        }
        var command = _entry ?? throw new InvalidOperationException();
        command.Parameters["$kind"].Value = (int)entry.Kind;
        command.Parameters["$sha"].Value = key.Sha256;
        command.Parameters["$length"].Value = key.Length;
        command.Parameters["$directory"].Value = entry.Directory!;
        command.Parameters["$folder"].Value = entry.FolderItemId is { } folder ? $"folder:{folder}:{entry.Sha256}" : DBNull.Value;
        command.Parameters["$occurrence"].Value = Encode(PhotoHashOccurrence.Of(entry));
        command.Parameters["$entry"].Value = JsonSerializer.SerializeToUtf8Bytes(
            new PhotoProjectionEntry(entry, entry.BooruPostId, entry.ImportItemId, entry.FolderItemId),
            PhotoProjectionJsonContext.Default.PhotoProjectionEntry);
        command.ExecuteNonQuery();
    }

    internal void AddManifest(MediaLibraryManifestState manifest)
    {
        var command = _manifest ?? throw new InvalidOperationException();
        command.Parameters["$directory"].Value = manifest.Directory;
        command.Parameters["$generation"].Value = (object?)manifest.Generation ?? DBNull.Value;
        command.Parameters["$identity"].Value = manifest.Identity is { } identity
            ? EncodeIdentity(identity) : DBNull.Value;
        command.ExecuteNonQuery();
    }

    internal string? FindPoster(string path, RegularProfileFileIdentity identity)
    {
        lock (_gate)
        {
            using var query = Command("SELECT sha FROM poster WHERE path=$path AND identity=$identity",
                ("$path", path), ("$identity", EncodeIdentity(identity)));
            return (string?)query.ExecuteScalar();
        }
    }

    internal void RememberPoster(string path, RegularProfileFileIdentity identity, string sha)
    {
        lock (_gate)
        {
            using var write = Command("""
                INSERT INTO poster VALUES($path,$identity,$sha)
                ON CONFLICT(path) DO UPDATE SET identity=excluded.identity,sha=excluded.sha
                """, ("$path", path), ("$identity", EncodeIdentity(identity)), ("$sha", sha));
            write.ExecuteNonQuery();
        }
    }

    private static byte[] EncodeIdentity(RegularProfileFileIdentity identity) =>
        JsonSerializer.SerializeToUtf8Bytes(identity, PhotoProjectionJsonContext.Default.RegularProfileFileIdentity);

    internal void Seal()
    {
        _entry?.Dispose();
        _entry = null;
        _manifest?.Dispose();
        _manifest = null;
        _oversized?.Dispose();
        _oversized = null;
        _write!.Commit();
        _write.Dispose();
        _write = null;
    }

    internal bool IsOpenForTests { get { lock (_gate) return _db.State == System.Data.ConnectionState.Open; } }

    internal IDisposable? TryRetain()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            _owners++;
            return new Lease(this);
        }
    }

    private sealed class Lease(PhotoLibraryProjection owner) : IDisposable
    {
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
            Justification = "The lease releases one retained reference. The projection closes only when its last reference is released.")]
        private PhotoLibraryProjection? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Release();
        }
    }

    private void Release()
    {
        lock (_gate)
            if (--_owners == 0) Close();
    }

    private void Close()
    {
        _entry?.Dispose();
        _manifest?.Dispose();
        _oversized?.Dispose();
        _write?.Dispose();
        _db.Dispose();
    }

    private const string Admitted = """
        FROM occurrence o LEFT JOIN manifest m USING(directory)
        WHERE coalesce(o.folder_generation,m.generation) IS NOT NULL
        """;

    internal PhotoLibraryOccurrence? Find(PhotoHashOccurrence source, bool allowGalleryAlias = false)
    {
        lock (_gate)
        {
            using var query = Command($"""
                SELECT o.id,o.entry,coalesce(o.folder_generation,m.generation) {Admitted}
                AND o.occurrence=$source
                """, ("$source", Encode(source)));
            using (var rows = query.ExecuteReader())
                if (rows.Read()) return ReadOccurrence(rows);
            if (!allowGalleryAlias || source.Directory == null || source.Sha == null || source.Length == null) return null;

            // File-level gallery views can omit the post binding used by the index. The fallback stays
            // within the same resource and verifies the exact asset, not another copy of those bytes.
            using var aliases = Command($"""
                SELECT o.id,o.entry,coalesce(o.folder_generation,m.generation) {Admitted}
                AND o.sha=$sha AND o.length=$length AND o.directory=$directory
                """, ("$sha", source.Sha), ("$length", source.Length.Value), ("$directory", source.Directory));
            using var candidates = aliases.ExecuteReader();
            while (candidates.Read())
            {
                var candidate = ReadOccurrence(candidates);
                if (candidate.Entry.Thread == source.Thread && candidate.Entry.AssetId == source.AssetId
                    && (source.Post == null || source.Post == candidate.Entry.PostId && source.Position == candidate.Entry.Position))
                    return candidate;
            }
            return null;
        }
    }

    internal List<PhotoLibraryOccurrence> ReadPage(long after, int limit, bool videos, CancellationToken token) =>
        ReadOccurrences($"""
            SELECT o.id,o.entry,coalesce(o.folder_generation,m.generation) {Admitted}
            AND o.id>$after AND ($videos OR o.kind=$photo) ORDER BY o.id LIMIT $limit
            """, token, ("$after", after), ("$videos", videos), ("$photo", (int)SavedMediaKind.Image), ("$limit", limit));

    internal List<PhotoLibraryOccurrence> ReadSiblings(PhotoHashKey key, bool video, long after, long exclude, int limit, CancellationToken token) =>
        ReadOccurrences($"""
            SELECT o.id,o.entry,coalesce(o.folder_generation,m.generation) {Admitted}
            AND o.kind=$kind AND o.sha=$sha AND o.length=$length AND o.id>$after AND o.id<>$exclude
            ORDER BY o.id LIMIT $limit
            """, token, ("$kind", (int)(video ? SavedMediaKind.Video : SavedMediaKind.Image)), ("$sha", key.Sha256),
            ("$length", key.Length), ("$after", after), ("$exclude", exclude), ("$limit", limit));

    private List<PhotoLibraryOccurrence> ReadOccurrences(string sql, CancellationToken token, params (string, object)[] parameters)
    {
        lock (_gate)
        {
            using var query = Command(sql, parameters);
            using var rows = query.ExecuteReader();
            List<PhotoLibraryOccurrence> page = [];
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                page.Add(ReadOccurrence(rows));
            }
            return page;
        }
    }

    internal List<(PhotoHashKey Key, int Occurrences)> ReadGroups(bool video, PhotoHashKey after, long exclude,
        int limit, CancellationToken token)
    {
        lock (_gate)
        {
            using var query = Command($"""
                SELECT o.sha,o.length,count(*) {Admitted}
                AND o.kind=$kind AND (o.sha,o.length)>($sha,$length) AND o.id<>$exclude
                GROUP BY o.sha,o.length ORDER BY o.sha,o.length LIMIT $limit
                """, ("$kind", (int)(video ? SavedMediaKind.Video : SavedMediaKind.Image)),
                ("$sha", after.Sha256), ("$length", after.Length), ("$exclude", exclude), ("$limit", limit));
            using var rows = query.ExecuteReader();
            List<(PhotoHashKey, int)> page = [];
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                page.Add((new(rows.GetString(0), rows.GetInt64(1)), rows.GetInt32(2)));
            }
            return page;
        }
    }

    internal int CountSkippedPhotos(long exclude, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            using var query = Command("""
                SELECT (SELECT count(*) FROM oversized_photo)
                    + (SELECT count(*) FROM (
                        SELECT o.sha, o.length
                        FROM occurrence o LEFT JOIN manifest m USING(directory)
                        WHERE o.kind=$photo AND o.id<>$exclude AND coalesce(o.folder_generation,m.generation) IS NULL
                          AND NOT EXISTS (
                              SELECT 1 FROM occurrence a LEFT JOIN manifest ma USING(directory)
                              WHERE a.kind=$photo AND a.sha=o.sha AND a.length=o.length
                                AND a.id<>$exclude AND coalesce(a.folder_generation,ma.generation) IS NOT NULL
                          )
                        GROUP BY o.sha, o.length
                    ))
                """, ("$photo", (int)SavedMediaKind.Image), ("$exclude", exclude));
            return Convert.ToInt32(query.ExecuteScalar());
        }
    }

    internal List<(long Row, MediaLibraryManifestState State)> ReadManifests(long after, int limit, CancellationToken token)
    {
        lock (_gate)
        {
            using var query = Command("""
                SELECT id,directory,generation,identity FROM manifest WHERE id>$after ORDER BY id LIMIT $limit
                """, ("$after", after), ("$limit", limit));
            using var rows = query.ExecuteReader();
            List<(long, MediaLibraryManifestState)> page = [];
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                page.Add((rows.GetInt64(0), new(rows.GetString(1), rows.IsDBNull(2) ? null : rows.GetString(2))
                {
                    Identity = rows.IsDBNull(3) ? null : JsonSerializer.Deserialize((byte[])rows.GetValue(3),
                        PhotoProjectionJsonContext.Default.RegularProfileFileIdentity)
                }));
            }
            return page;
        }
    }

    private SqliteCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        SqliteCommand command = _db.CreateCommand();
        command.Transaction = _write;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return command;
    }

    private static byte[] Encode(PhotoHashOccurrence occurrence) =>
        JsonSerializer.SerializeToUtf8Bytes(occurrence, PhotoProjectionJsonContext.Default.PhotoHashOccurrence);

    private static PhotoLibraryOccurrence ReadOccurrence(SqliteDataReader row)
    {
        var saved = JsonSerializer.Deserialize((byte[])row.GetValue(1), PhotoProjectionJsonContext.Default.PhotoProjectionEntry)
            ?? throw new InvalidDataException("A photo occurrence is missing.");
        return new(row.GetInt64(0), saved.Entry with
        {
            BooruPostId = saved.BooruPostId, ImportItemId = saved.ImportItemId, FolderItemId = saved.FolderItemId
        }, row.GetString(2));
    }
}

internal sealed record PhotoProjectionEntry(MediaLibraryEntry Entry, string? BooruPostId, string? ImportItemId, string? FolderItemId);

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PhotoProjectionEntry))]
[JsonSerializable(typeof(PhotoHashOccurrence))]
[JsonSerializable(typeof(RegularProfileFileIdentity))]
internal partial class PhotoProjectionJsonContext : JsonSerializerContext { }
