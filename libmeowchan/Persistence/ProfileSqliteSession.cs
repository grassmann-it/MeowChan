using System;
using System.Data;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>
/// The connections of one profile database for one lease lifetime (P53-PERF-3): one writer and one read-only reader,
/// opened on first use and reused, instead of a new native connection per operation. Pooling stays off: the process-wide
/// pool would keep handles beyond the lease. The lease closes every session before it releases the profile lock, and
/// already when the profile admission completes its shutdown; a closed session hands out short-lived connections, so
/// late reads still work without keeping the file open.
///
/// The writer switches the database to the write-ahead log (synchronous=NORMAL on a local disk, FULL on removable
/// drives; the rollback journal with FULL on network drives or when WAL cannot be enabled). <see cref="Quiesce"/>
/// checkpoints the log and switches back to the rollback journal before closing, so a database at rest is always a
/// single self-contained file: backups, upgrades, read-only inspection and relocation keep seeing what they always saw.
/// </summary>
internal sealed class ProfileSqliteSession
{
    private readonly object _gate = new();
    private readonly Func<ProfileStorageKind> _storage;
    private readonly Func<string, SqliteOpenMode, SqliteConnection>? _open;
    private readonly SqliteOpenMode _writerMode;
    private SqliteConnection? _writer;
    private SqliteConnection? _reader;
    private bool _closed;
    private long _writerOpens, _readerOpens, _transientOpens, _quiesces;
    // Numbers every native connection the session opens, so users can remember "validated" without keeping it alive.
    private long _connectionGeneration, _writerGeneration, _readerGeneration;

    /// <param name="open">Opens one configured connection (busy timeout, foreign keys, functions); default: a plain one.</param>
    /// <param name="writerMode">ReadWrite for a database its owner created already; ReadWriteCreate by default.</param>
    internal ProfileSqliteSession(string path, Func<ProfileStorageKind> storage,
        Func<string, SqliteOpenMode, SqliteConnection>? open = null, SqliteOpenMode writerMode = SqliteOpenMode.ReadWriteCreate)
    {
        Path = path;
        _storage = storage;
        _open = open;
        _writerMode = writerMode;
    }

    internal string Path { get; }

    /// <summary>The writer's journal mode ("wal" or "delete"); null while no writer is open.</summary>
    internal string? JournalMode { get; private set; }

    /// <summary>The writer's synchronous level (1 NORMAL, 2 FULL); null while no writer is open.</summary>
    internal long? Synchronous { get; private set; }

    internal (long WriterOpens, long ReaderOpens, long TransientOpens, long Quiesces) Counters =>
        (Interlocked.Read(ref _writerOpens), Interlocked.Read(ref _readerOpens), Interlocked.Read(ref _transientOpens),
            Interlocked.Read(ref _quiesces));

    /// <summary>The read-only connection; dispose the result to release it (it closes only when short-lived).</summary>
    internal SessionConnection Read() => Enter(write: false);

    /// <summary>The writer connection; dispose the result to release it (it closes only when short-lived).</summary>
    internal SessionConnection Write() => Enter(write: true);

    // data_version ignores this connection's own commits. Observe the existing writer so
    // routine journal updates don't invalidate the work cache; never open a writer for a read.
    internal SessionConnection ObserveExternalChanges() => Enter(write: false, preferExistingWriter: true);

    private SessionConnection Enter(bool write, bool preferExistingWriter = false)
    {
        Monitor.Enter(_gate);
        try
        {
            if (_closed)
            {
                Interlocked.Increment(ref _transientOpens);
                return new SessionConnection(this, OpenConnection(write ? _writerMode : SqliteOpenMode.ReadOnly), transient: true,
                    ++_connectionGeneration);
            }
            if (preferExistingWriter && _writer is { } writer)
                return new SessionConnection(this, writer, transient: false, _writerGeneration);
            if (write ? _writer == null : _reader == null)
            {
                if (write) { _writer = OpenWriter(); _writerGeneration = ++_connectionGeneration; }
                else { _reader = OpenReader(); _readerGeneration = ++_connectionGeneration; }
            }
            return write ? new SessionConnection(this, _writer!, transient: false, _writerGeneration)
                : new SessionConnection(this, _reader!, transient: false, _readerGeneration);
        }
        catch
        {
            Monitor.Exit(_gate);
            throw;
        }
    }

    private void Release(SqliteConnection connection, bool transient)
    {
        try
        {
            // A broken connection is not reused; the next use opens (and configures) a fresh one.
            if (transient || connection.State != ConnectionState.Open) Discard(connection);
        }
        finally { Monitor.Exit(_gate); }
    }

    private void Discard(SqliteConnection connection)
    {
        if (ReferenceEquals(connection, _writer)) { _writer = null; JournalMode = null; Synchronous = null; }
        if (ReferenceEquals(connection, _reader)) _reader = null;
        connection.Dispose();
    }

    /// <summary>
    /// Checkpoints the write-ahead log into the database, returns it to the rollback journal and closes both connections.
    /// The next use reopens them. Afterwards the database is a single file without -wal/-shm.
    /// </summary>
    internal void Quiesce()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _quiesces);
            CloseConnectionsLocked();
        }
    }

    /// <summary>Quiesces and keeps the session closed: every later use gets a short-lived connection.</summary>
    internal void Close()
    {
        lock (_gate)
        {
            _closed = true;
            CloseConnectionsLocked();
        }
    }

    private void CloseConnectionsLocked()
    {
        SqliteConnection? reader = _reader, writer = _writer;
        _reader = null;
        _writer = null;
        reader?.Dispose();
        if (writer == null) return;
        try
        {
            if (string.Equals(JournalMode, "wal", StringComparison.Ordinal))
            {
                Execute(writer, "PRAGMA wal_checkpoint(TRUNCATE)");
                // Needs the only connection; otherwise the log stays and is checkpointed by the last close.
                Execute(writer, "PRAGMA journal_mode=DELETE");
            }
        }
        catch (SqliteException) { }
        finally
        {
            JournalMode = null;
            Synchronous = null;
            writer.Dispose();
        }
    }

    private SqliteConnection OpenReader()
    {
        Interlocked.Increment(ref _readerOpens);
        return OpenConnection(SqliteOpenMode.ReadOnly);
    }

    private SqliteConnection OpenWriter()
    {
        Interlocked.Increment(ref _writerOpens);
        SqliteConnection writer = OpenConnection(_writerMode);
        try
        {
            ConfigureWriter(writer);
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    // NORMAL is only safe with a working write-ahead log on a local disk; every other combination stays FULL.
    private void ConfigureWriter(SqliteConnection writer)
    {
        ProfileStorageKind storage = _storage();
        string mode = "delete";
        if (storage != ProfileStorageKind.Network)
        {
            try { mode = Scalar(writer, "PRAGMA journal_mode=WAL") as string ?? "delete"; }
            catch (SqliteException) { mode = Scalar(writer, "PRAGMA journal_mode") as string ?? "delete"; }
        }
        else if (string.Equals(Scalar(writer, "PRAGMA journal_mode") as string, "wal", StringComparison.OrdinalIgnoreCase))
        {
            // Left in WAL by a local session; bring it back to a journal that works on a share.
            Execute(writer, "PRAGMA wal_checkpoint(TRUNCATE)");
            mode = Scalar(writer, "PRAGMA journal_mode=DELETE") as string ?? "delete";
        }
        mode = mode.ToLowerInvariant();
        bool wal = mode == "wal";
        Execute(writer, wal && storage == ProfileStorageKind.LocalFixed ? "PRAGMA synchronous=NORMAL" : "PRAGMA synchronous=FULL");
        if (wal)
        {
            Execute(writer, storage == ProfileStorageKind.Removable ? "PRAGMA wal_autocheckpoint=200" : "PRAGMA wal_autocheckpoint=1000");
            Execute(writer, storage == ProfileStorageKind.Removable ? "PRAGMA journal_size_limit=16777216" : "PRAGMA journal_size_limit=67108864");
        }
        JournalMode = mode;
        Synchronous = (long)Scalar(writer, "PRAGMA synchronous")!;
    }

    private SqliteConnection OpenConnection(SqliteOpenMode mode)
    {
        if (_open != null) return _open(Path, mode);
        SqliteConnection connection = new(new SqliteConnectionStringBuilder
        { DataSource = Path, Mode = mode, Pooling = false }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    /// <summary>
    /// One use of a session connection. It keeps the session's lock until disposed, so uses of one database never
    /// interleave; a short-lived connection is closed on dispose, a session connection stays open.
    /// </summary>
    internal sealed class SessionConnection : IDisposable
    {
        private readonly ProfileSqliteSession _owner;
        private readonly bool _transient;
        private bool _released;

        internal SessionConnection(ProfileSqliteSession owner, SqliteConnection connection, bool transient, long generation)
        {
            _owner = owner;
            Connection = connection;
            _transient = transient;
            Generation = generation;
        }

        internal SqliteConnection Connection { get; }

        /// <summary>Differs for every native connection the session opened; equal while one is reused.</summary>
        internal long Generation { get; }

        internal SqliteCommand CreateCommand() => Connection.CreateCommand();

        internal SqliteTransaction BeginTransaction() => Connection.BeginTransaction();

        internal SqliteTransaction BeginTransaction(bool deferred) => Connection.BeginTransaction(deferred);

        public static implicit operator SqliteConnection(SessionConnection session) => session.Connection;

        public void Dispose()
        {
            if (_released) return;
            _released = true;
            _owner.Release(Connection, _transient);
        }
    }
}
