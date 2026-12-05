using System;
using System.Data;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>
/// The connections of one profile database for one lease lifetime (P53-PERF-3): one writer and one read-only reader,
/// opened on demand and reused, instead of a new native connection per operation. Pooling stays off: the process-wide
/// pool would keep handles beyond the lease. Once admission stops, reads may still use short-lived connections until
/// the lease ends. Every use pins database admission until its handle has been returned.
/// </summary>
internal sealed class ProfileSqliteSession
{
    private readonly object _writerGate = new();
    private readonly object _readerGate = new();
    private readonly ProfileLease _lease;
    private readonly ProfileSqliteDatabaseKind _databaseKind;
    private readonly Func<string, SqliteOpenMode, SqliteConnection>? _open;
    private readonly SqliteOpenMode _writerMode;
    private SqliteConnection? _writer;
    private SqliteConnection? _reader;
    private long _writerOpens, _readerOpens, _transientOpens, _quiesces, _memoryShrinks;
    // Numbers every native connection the session opens, so users can remember "validated" without keeping it alive.
    private long _connectionGeneration, _writerGeneration, _readerGeneration;
    private long _writerTuningVersion = -1, _readerTuningVersion = -1;
    private bool _readerMmapActive;

    /// <param name="open">Opens one configured connection (busy timeout, foreign keys, functions); default: a plain one.</param>
    /// <param name="writerMode">ReadWrite for a database its owner created already; ReadWriteCreate by default.</param>
    internal ProfileSqliteSession(string path, ProfileLease lease,
        Func<string, SqliteOpenMode, SqliteConnection>? open = null, SqliteOpenMode writerMode = SqliteOpenMode.ReadWriteCreate)
    {
        Path = path;
        _lease = lease;
        _databaseKind = ProfileSqliteTuning.InferDatabaseKind(path);
        _open = open;
        _writerMode = writerMode;
    }

    internal string Path { get; }

    /// <summary>The writer's journal mode ("wal" or "delete"); null while no writer is open.</summary>
    internal string? JournalMode { get; private set; }

    /// <summary>The writer's synchronous level (2 FULL); null while no writer is open.</summary>
    internal long? Synchronous { get; private set; }

    internal (long WriterOpens, long ReaderOpens, long TransientOpens, long Quiesces) Counters =>
        (Interlocked.Read(ref _writerOpens), Interlocked.Read(ref _readerOpens), Interlocked.Read(ref _transientOpens),
            Interlocked.Read(ref _quiesces));

    internal long MemoryShrinks => Interlocked.Read(ref _memoryShrinks);

    /// <summary>The read-only connection; dispose the result to release it (it closes only when short-lived).</summary>
    internal SessionConnection Read() => Enter(write: false);

    /// <summary>The writer connection; dispose the result to release it (it closes only when short-lived).</summary>
    internal SessionConnection Write() => Enter(write: true);

    // data_version ignores this connection's own commits. Observe the existing writer so
    // routine journal updates don't invalidate the work cache; never open a writer for a read.
    internal SessionConnection ObserveExternalChanges() => Enter(write: false, preferExistingWriter: true);

    private SessionConnection Enter(bool write, bool preferExistingWriter = false)
    {
        IDisposable pin = _lease.PinDatabase();
        object? heldGate = null;
        try
        {
            if (!write && preferExistingWriter && Volatile.Read(ref _writer) != null)
            {
                bool writerEntered = false;
                Monitor.Enter(_writerGate, ref writerEntered);
                if (writerEntered) heldGate = _writerGate;
                if (_lease.Admission.Phase != ProfileAdmissionPhase.Stopped && _writer is { } writer)
                {
                    EnsureWriterTuning(writer);
                    return new SessionConnection(this, pin, writer, transient: false, _writerGeneration, _writerGate);
                }
                heldGate = null;
                if (writerEntered) Monitor.Exit(_writerGate);
            }
            object targetGate = write ? _writerGate : _readerGate;
            bool entered = false;
            Monitor.Enter(targetGate, ref entered);
            if (entered) heldGate = targetGate;
            if (_lease.Admission.Phase == ProfileAdmissionPhase.Stopped)
            {
                if (write) throw new InvalidOperationException("Profile database writes have stopped.");
                Interlocked.Increment(ref _transientOpens);
                return new SessionConnection(this, pin, OpenTransientReader(), transient: true,
                    Interlocked.Increment(ref _connectionGeneration), targetGate);
            }
            if (write)
            {
                if (_writer == null)
                {
                    Volatile.Write(ref _writer, OpenWriter());
                    _writerGeneration = Interlocked.Increment(ref _connectionGeneration);
                }
                else EnsureWriterTuning(_writer);
                return new SessionConnection(this, pin, _writer!, transient: false, _writerGeneration, _writerGate);
            }
            if (_reader == null)
            {
                _reader = OpenReader();
                _readerGeneration = Interlocked.Increment(ref _connectionGeneration);
            }
            else EnsureReaderTuning(_reader);
            return new SessionConnection(this, pin, _reader, transient: false, _readerGeneration, _readerGate);
        }
        catch
        {
            if (heldGate != null) Monitor.Exit(heldGate);
            pin.Dispose();
            throw;
        }
    }

    private void Release(SqliteConnection connection, bool transient, object gate)
    {
        try
        {
            // A broken connection is not reused; the next use opens (and configures) a fresh one.
            if (transient || connection.State != ConnectionState.Open) Discard(connection);
        }
        finally { Monitor.Exit(gate); }
    }

    private void Discard(SqliteConnection connection)
    {
        if (ReferenceEquals(connection, _writer))
        {
            Volatile.Write(ref _writer, null);
            JournalMode = null;
            Synchronous = null;
            _writerTuningVersion = -1;
        }
        if (ReferenceEquals(connection, _reader))
        {
            _reader = null;
            _readerTuningVersion = -1;
            _readerMmapActive = false;
        }
        connection.Dispose();
    }

    // Called under exclusive database admission, after all uses (including passive readers) drain.
    internal void Quiesce(bool strict)
    {
        lock (_writerGate)
        lock (_readerGate)
        {
            Interlocked.Increment(ref _quiesces);
            SqliteConnection? reader = _reader, writer = _writer;
            bool readerMmap = _readerMmapActive;
            _reader = null;
            _readerTuningVersion = -1;
            _readerMmapActive = false;
            Volatile.Write(ref _writer, null);
            _writerTuningVersion = -1;
            try
            {
                if (reader != null && readerMmap && reader.State == ConnectionState.Open)
                {
                    try { ProfileSqliteTuning.ShrinkConnectionMemory(reader, resetMmap: true); }
                    catch (SqliteException) { }
                }
                reader?.Dispose();
                if (writer != null && JournalMode == "wal") ProfileSqliteMaintenance.RequireRollbackJournal(writer);
            }
            catch (Exception error) when (!strict && error is (SqliteException or System.IO.IOException))
            {
                // Ordinary shutdown must still release handles. A foreign process can keep a WAL live;
                // explicit copy/switch never accepts that outcome and must retry strict maintenance.
            }
            finally
            {
                JournalMode = null;
                Synchronous = null;
                writer?.Dispose();
            }
        }
    }

    /// <summary>
    /// Best-effort non-blocking release of idle SQLite page-cache memory (and any opt-in reader mmap window)
    /// without stalling active reads or writes. Follows the lease's DatabaseGate -> session-gate lock order.
    /// </summary>
    internal bool TryShrinkMemory()
    {
        if (!_lease.IsHeld) return false;
        try
        {
            using IDisposable pin = _lease.PinDatabase();
            bool shrunk = false;
            if (Monitor.TryEnter(_readerGate))
            {
                try
                {
                    if (_reader is { State: ConnectionState.Open } reader)
                    {
                        ProfileSqliteTuning.ShrinkConnectionMemory(reader, _readerMmapActive);
                        if (_readerMmapActive)
                        {
                            _readerMmapActive = false;
                            _readerTuningVersion = -1;
                        }
                        shrunk = true;
                    }
                }
                finally { Monitor.Exit(_readerGate); }
            }
            if (Monitor.TryEnter(_writerGate))
            {
                try
                {
                    if (_writer is { State: ConnectionState.Open } writer)
                    {
                        ProfileSqliteTuning.ShrinkConnectionMemory(writer, resetMmap: false);
                        shrunk = true;
                    }
                }
                finally { Monitor.Exit(_writerGate); }
            }
            if (shrunk) Interlocked.Increment(ref _memoryShrinks);
            return shrunk;
        }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException or SqliteException or System.IO.IOException)
        {
            return false;
        }
    }

    private void EnsureWriterTuning(SqliteConnection writer)
    {
        long version = _lease.SqliteTuning.Version;
        if (_writerTuningVersion == version) return;
        ProfileSqliteTuning.ApplyConnectionPragmas(writer, _databaseKind, ProfileSqliteConnectionRole.SessionWriter,
            _lease.StorageKind(), _lease.SqliteTuning);
        if (JournalMode == "wal") ProfileSqliteTuning.ApplyWalCheckpointing(writer, _lease.SqliteTuning);
        _writerTuningVersion = version;
    }

    private void EnsureReaderTuning(SqliteConnection reader)
    {
        long version = _lease.SqliteTuning.Version;
        if (_readerTuningVersion == version) return;
        _readerMmapActive = ProfileSqliteTuning.ApplyConnectionPragmas(reader, _databaseKind, ProfileSqliteConnectionRole.SessionReader,
            _lease.StorageKind(), _lease.SqliteTuning);
        _readerTuningVersion = version;
    }

    private SqliteConnection OpenTransientReader()
    {
        SqliteConnection reader = OpenConnection(SqliteOpenMode.ReadOnly);
        try
        {
            ProfileSqliteTuning.ApplyConnectionPragmas(reader, _databaseKind, ProfileSqliteConnectionRole.TransientQuery,
                _lease.StorageKind(), _lease.SqliteTuning);
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private SqliteConnection OpenReader()
    {
        Interlocked.Increment(ref _readerOpens);
        SqliteConnection reader = OpenConnection(SqliteOpenMode.ReadOnly);
        try
        {
            long version = _lease.SqliteTuning.Version;
            _readerMmapActive = ProfileSqliteTuning.ApplyConnectionPragmas(reader, _databaseKind, ProfileSqliteConnectionRole.SessionReader,
                _lease.StorageKind(), _lease.SqliteTuning);
            _readerTuningVersion = version;
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private SqliteConnection OpenWriter()
    {
        Interlocked.Increment(ref _writerOpens);
        long version = _lease.SqliteTuning.Version;
        SqliteConnection writer = ProfileSqliteJournalPolicy.OpenWriter(() => OpenConnection(_writerMode),
            _lease.StorageKind(), out string mode, tuning: _lease.SqliteTuning);
        try
        {
            ProfileSqliteTuning.ApplyConnectionPragmas(writer, _databaseKind, ProfileSqliteConnectionRole.SessionWriter,
                _lease.StorageKind(), _lease.SqliteTuning);
            Synchronous = (long)Scalar(writer, "PRAGMA synchronous")!;
            JournalMode = mode;
            _writerTuningVersion = version;
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    private SqliteConnection OpenConnection(SqliteOpenMode mode)
    {
        if (_open != null) return _open(Path, mode);
        SqliteConnection connection = new(new SqliteConnectionStringBuilder
        { DataSource = Path, Mode = mode, Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 5 }.ToString());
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
        private readonly IDisposable _pin;
        private readonly object _gate;
        private bool _released;

        internal SessionConnection(ProfileSqliteSession owner, IDisposable pin, SqliteConnection connection, bool transient, long generation, object gate)
        {
            _owner = owner;
            _pin = pin;
            Connection = connection;
            _transient = transient;
            Generation = generation;
            _gate = gate;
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
            try { _owner.Release(Connection, _transient, _gate); }
            finally { _pin.Dispose(); }
        }
    }
}
