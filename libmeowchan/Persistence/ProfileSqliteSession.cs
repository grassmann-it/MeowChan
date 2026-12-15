using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using MeowChan.Storage;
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
    internal const int MaxPreparedCommandsPerConnection = 48;

    private readonly object _writerGate = new();
    private readonly object _readerGate = new();
    private readonly ProfileLease _lease;
    private readonly ProfileSqliteDatabaseKind _databaseKind;
    private readonly MediaReadLane _readLane;
    private readonly Func<string, SqliteOpenMode, SqliteConnection>? _open;
    private readonly SqliteOpenMode _writerMode;
    private readonly Dictionary<string, PreparedEntry> _writerPrepared = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PreparedEntry> _readerPrepared = new(StringComparer.Ordinal);
    private SqliteConnection? _writer;
    private SqliteConnection? _reader;
    private long _writerOpens, _readerOpens, _transientOpens, _quiesces, _memoryShrinks;
    private long _preparedHits, _preparedMisses, _preparedCachedCount;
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
        _readLane = _databaseKind switch
        {
            ProfileSqliteDatabaseKind.Archive => MediaReadLane.ArchivePagerEstimate,
            ProfileSqliteDatabaseKind.WorkState => MediaReadLane.JournalPagerEstimate,
            _ => MediaReadLane.Unclassified
        };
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

    internal bool TryReadUserVersionDuringMaintenance(out int userVersion)
    {
        if (!_lease.DatabaseGate.IsDrainingOnCurrentThread)
            throw new InvalidOperationException("Reading the open database version requires maintenance admission.");
        userVersion = 0;
        SqliteConnection? connection = _writer ?? _reader;
        if (connection?.State != ConnectionState.Open) return false;
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        userVersion = checked((int)(long)command.ExecuteScalar()!);
        return true;
    }

    internal long MemoryShrinks => Interlocked.Read(ref _memoryShrinks);

    internal (long Hits, long Misses, long CachedCount) PreparedStats =>
        (Interlocked.Read(ref _preparedHits), Interlocked.Read(ref _preparedMisses), Interlocked.Read(ref _preparedCachedCount));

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
            if (!write && preferExistingWriter && _writer != null)
            {
                bool writerEntered = false;
                Monitor.Enter(_writerGate, ref writerEntered);
                if (writerEntered) heldGate = _writerGate;
                if (_lease.Admission.Phase != ProfileAdmissionPhase.Stopped && _writer is { } writer)
                {
                    EnsureWriterTuning(writer);
                    return new SessionConnection(this, pin, writer, transient: false, _writerGeneration, _writerGate, _writerPrepared);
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
                    Interlocked.Increment(ref _connectionGeneration), targetGate, preparedCache: null);
            }
            if (write)
            {
                bool opening = _writer == null;
                if (opening)
                {
                    _writer = OpenWriter();
                    _writerGeneration = Interlocked.Increment(ref _connectionGeneration);
                }
                else EnsureWriterTuning(_writer!);
                return new SessionConnection(this, pin, _writer!, transient: false, _writerGeneration, _writerGate, _writerPrepared, opening);
            }
            bool openingReader = _reader == null;
            if (openingReader)
            {
                Volatile.Write(ref _reader, OpenReader());
                _readerGeneration = Interlocked.Increment(ref _connectionGeneration);
            }
            else EnsureReaderTuning(_reader!);
            return new SessionConnection(this, pin, _reader!, transient: false, _readerGeneration, _readerGate, _readerPrepared, openingReader);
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
            DisposePrepared(_writerPrepared);
            Volatile.Write(ref _writer, null);
            JournalMode = null;
            Synchronous = null;
            _writerTuningVersion = -1;
        }
        if (ReferenceEquals(connection, _reader))
        {
            DisposePrepared(_readerPrepared);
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
            // Finalize all prepared statements before closing connections or switching journal mode to DELETE.
            DisposePrepared(_readerPrepared);
            DisposePrepared(_writerPrepared);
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

    private void DisposePrepared(Dictionary<string, PreparedEntry> cache)
    {
        if (cache.Count == 0) return;
        int removed = cache.Count;
        foreach (PreparedEntry entry in cache.Values) entry.Dispose();
        cache.Clear();
        Interlocked.Add(ref _preparedCachedCount, -removed);
    }

    private PreparedCommandLease RentPrepared(SqliteConnection connection, Dictionary<string, PreparedEntry>? cache,
        string sql, SqliteTransaction? transaction, Action<SqliteCommand>? configureParameters)
    {
        if (cache != null)
        {
            if (cache.TryGetValue(sql, out PreparedEntry? existing))
            {
                if (!existing.InUse && !existing.Disposed)
                {
                    existing.InUse = true;
                    existing.Command.Transaction = transaction;
                    Interlocked.Increment(ref _preparedHits);
                    return new PreparedCommandLease(this, existing.Command, cache, sql, existing);
                }
                // Re-entrant execution of the same SQL while an outer reader is still open: use a transient command.
                Interlocked.Increment(ref _preparedMisses);
                return CreateTransientCommandLease(connection, sql, transaction, configureParameters);
            }

            if (cache.Count < MaxPreparedCommandsPerConnection)
            {
                Interlocked.Increment(ref _preparedMisses);
                SqliteCommand? created = null;
                try
                {
#pragma warning disable CA2000 // Ownership transfers into the session cache (disposed on Discard/Quiesce/Invalidate); finally disposes on failure.
                    created = connection.CreateCommand();
#pragma warning restore CA2000
                    created.CommandText = sql;
                    created.Transaction = transaction;
                    configureParameters?.Invoke(created);
                    created.Prepare();
#pragma warning disable CA2000 // Ownership transfers into cache dictionary; finally disposes created if Add fails.
                    PreparedEntry entry = new(created) { InUse = true };
#pragma warning restore CA2000
                    cache.Add(sql, entry);
                    created = null;
                    Interlocked.Increment(ref _preparedCachedCount);
                    return new PreparedCommandLease(this, entry.Command, cache, sql, entry);
                }
                finally { created?.Dispose(); }
            }
        }

        Interlocked.Increment(ref _preparedMisses);
        return CreateTransientCommandLease(connection, sql, transaction, configureParameters);
    }

    internal static PreparedCommandLease RentCommand(SqliteConnection connection, SessionConnection? session,
        string sql, SqliteTransaction? transaction = null, Action<SqliteCommand>? configureParameters = null) =>
        session != null
            ? session.RentPrepared(sql, transaction, configureParameters)
            : CreateTransientCommandLease(connection, sql, transaction, configureParameters);

    internal static PreparedCommandLease CreateTransientCommandLease(SqliteConnection connection, string sql,
        SqliteTransaction? transaction = null, Action<SqliteCommand>? configureParameters = null)
    {
        SqliteCommand? created = null;
        try
        {
#pragma warning disable CA2000 // Ownership transfers to the returned PreparedCommandLease, whose Dispose disposes the command.
            created = connection.CreateCommand();
#pragma warning restore CA2000
            created.CommandText = sql;
            created.Transaction = transaction;
            configureParameters?.Invoke(created);
            SqliteCommand owned = created;
            created = null;
            return new PreparedCommandLease(owner: null, owned, cache: null, key: null, entry: null);
        }
        finally { created?.Dispose(); }
    }

    private void EvictPrepared(Dictionary<string, PreparedEntry> cache, string key, PreparedEntry entry)
    {
        if (cache.TryGetValue(key, out PreparedEntry? current) && ReferenceEquals(current, entry))
        {
            cache.Remove(key);
            Interlocked.Decrement(ref _preparedCachedCount);
        }
        entry.Dispose();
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
            // Also cover native lock acquisition (including BEGIN IMMEDIATE) on the default journal connections.
            using var timeout = connection.CreateCommand();
            timeout.CommandText = FormattableString.Invariant($"PRAGMA busy_timeout={connection.DefaultTimeout * 1000}");
            timeout.ExecuteNonQuery();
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

    internal sealed class PreparedEntry(SqliteCommand command) : IDisposable
    {
        internal SqliteCommand Command { get; } = command;
        internal bool InUse;
        internal bool Invalidated;
        internal bool Disposed;

        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            InUse = false;
            Command.Transaction = null;
            Command.Dispose();
        }
    }

    /// <summary>
    /// Scoped borrow of a session-prepared <see cref="SqliteCommand"/> (or a transient command when caching is
    /// unavailable). Callers must not dispose <see cref="Command"/> directly; disposing the lease clears its
    /// transaction reference and returns it to the session cache, or disposes it when uncached or invalidated.
    /// </summary>
    internal readonly struct PreparedCommandLease : IDisposable
    {
        private readonly ProfileSqliteSession? _owner;
        private readonly Dictionary<string, PreparedEntry>? _cache;
        private readonly string? _key;
        private readonly PreparedEntry? _entry;

        internal PreparedCommandLease(ProfileSqliteSession? owner, SqliteCommand command,
            Dictionary<string, PreparedEntry>? cache, string? key, PreparedEntry? entry)
        {
            _owner = owner;
            Command = command;
            _cache = cache;
            _key = key;
            _entry = entry;
        }

        internal SqliteCommand Command { get; }

        /// <summary>Evicts and disposes the underlying prepared statement after a SQLite execution error.</summary>
        internal void Invalidate()
        {
            if (_entry != null && _cache != null && _key != null && _owner != null)
            {
                _entry.Invalidated = true;
                _owner.EvictPrepared(_cache, _key, _entry);
            }
            else
            {
                Command.Dispose();
            }
        }

        public void Dispose()
        {
            if (_entry == null)
            {
                Command.Dispose();
                return;
            }
            if (_entry.Invalidated || _entry.Disposed) return;
            // Callers dispose their reader before returning the leased command.
            _entry.Command.Transaction = null;
            _entry.InUse = false;
        }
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
        private readonly Dictionary<string, PreparedEntry>? _preparedCache;
        private readonly SqlitePagerReads _pagerReads;
        private bool _released;

        internal SessionConnection(ProfileSqliteSession owner, IDisposable pin, SqliteConnection connection,
            bool transient, long generation, object gate, Dictionary<string, PreparedEntry>? preparedCache = null, bool opening = false)
        {
            _owner = owner;
            _pin = pin;
            Connection = connection;
            _transient = transient;
            Generation = generation;
            _gate = gate;
            _preparedCache = preparedCache;
            _pagerReads = new(connection, owner._readLane, includeOpenReads: transient || opening);
        }

        internal SqliteConnection Connection { get; }

        /// <summary>Differs for every native connection the session opened; equal while one is reused.</summary>
        internal long Generation { get; }

        internal SqliteCommand CreateCommand() => Connection.CreateCommand();

        internal PreparedCommandLease RentPrepared(string sql, SqliteTransaction? transaction = null,
            Action<SqliteCommand>? configureParameters = null) =>
            _owner.RentPrepared(Connection, _preparedCache, sql, transaction, configureParameters);

        internal SqliteTransaction BeginTransaction() => Connection.BeginTransaction();

        internal SqliteTransaction BeginTransaction(bool deferred) => Connection.BeginTransaction(deferred);

        /// <summary>
        /// The first value of a single-statement read that repeats with other key values (a point read). On the
        /// session reader the compiled statement is kept and only bound again: compiling the same text for every
        /// call cost more than the read itself. <paramref name="bind"/> receives an empty parameter collection each
        /// time. One statement is its own read transaction, so the caller opens none around it.
        /// </summary>


        public static implicit operator SqliteConnection(SessionConnection session) => session.Connection;

        public void Dispose()
        {
            if (_released) return;
            _released = true;
            try
            {
                try { _pagerReads.Dispose(); }
                finally { _owner.Release(Connection, _transient, _gate); }
            }
            finally { _pin.Dispose(); }
        }
    }
}
