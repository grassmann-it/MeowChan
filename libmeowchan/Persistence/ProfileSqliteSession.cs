using System;
using System.Collections.Generic;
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
    private readonly Func<string, SqliteOpenMode, SqliteConnection>? _open;
    private readonly SqliteOpenMode _writerMode;
    private volatile SqliteConnection? _writer;
    private SqliteConnection? _reader;
    private long _writerOpens, _readerOpens, _transientOpens, _quiesces;
    // Numbers every native connection the session opens, so users can remember "validated" without keeping it alive.
    private long _connectionGeneration, _writerGeneration, _readerGeneration;
    // Compiled statements of the session reader by SQL text. A use holds _readerGate from Enter to Release, and the
    // reader is discarded under it too, so a kept command never serves two uses at once.
    private Dictionary<string, SqliteCommand>? _readerCommands;
    private long _readerCommandReuses;

    /// <param name="open">Opens one configured connection (busy timeout, foreign keys, functions); default: a plain one.</param>
    /// <param name="writerMode">ReadWrite for a database its owner created already; ReadWriteCreate by default.</param>
    internal ProfileSqliteSession(string path, ProfileLease lease,
        Func<string, SqliteOpenMode, SqliteConnection>? open = null, SqliteOpenMode writerMode = SqliteOpenMode.ReadWriteCreate)
    {
        Path = path;
        _lease = lease;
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

    /// <summary>Point reads that ran a statement the session reader had already compiled (tests, diagnostics).</summary>
    internal long ReaderCommandReuses => Interlocked.Read(ref _readerCommandReuses);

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
                    return new SessionConnection(this, pin, writer, transient: false, _writerGeneration, _writerGate);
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
                return new SessionConnection(this, pin, OpenConnection(SqliteOpenMode.ReadOnly), transient: true,
                    Interlocked.Increment(ref _connectionGeneration), targetGate);
            }
            if (write)
            {
                if (_writer == null)
                {
                    _writer = OpenWriter();
                    _writerGeneration = Interlocked.Increment(ref _connectionGeneration);
                }
                return new SessionConnection(this, pin, _writer!, transient: false, _writerGeneration, _writerGate);
            }
            if (_reader == null)
            {
                Volatile.Write(ref _reader, OpenReader());
                _readerGeneration = Interlocked.Increment(ref _connectionGeneration);
            }
            return new SessionConnection(this, pin, _reader!, transient: false, _readerGeneration, _readerGate);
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
        if (ReferenceEquals(connection, _writer)) { Volatile.Write(ref _writer, null); JournalMode = null; Synchronous = null; }
        if (ReferenceEquals(connection, _reader)) { Volatile.Write(ref _reader, null); DisposeReaderCommands(); }
        connection.Dispose();
    }

    // Caller holds _readerGate.
    private void DisposeReaderCommands()
    {
        if (_readerCommands is not { } commands) return;
        _readerCommands = null;
        foreach (SqliteCommand command in commands.Values) command.Dispose();
    }

    // The SessionConnection holds its gate. Only the session reader keeps commands.
    private object? ReadScalar<TState>(SqliteConnection connection, string sql, TState state,
        Action<SqliteParameterCollection, TState> bind)
    {
        if (!ReferenceEquals(connection, _reader))
        {
            // The writer and short-lived connections prepare per call, as before.
            using SqliteCommand once = connection.CreateCommand();
            once.CommandText = sql;
            bind(once.Parameters, state);
            return once.ExecuteScalar();
        }
        _readerCommands ??= new Dictionary<string, SqliteCommand>(StringComparer.Ordinal);
        if (_readerCommands.TryGetValue(sql, out SqliteCommand? command)) Interlocked.Increment(ref _readerCommandReuses);
        else
        {
#pragma warning disable CA2000 // The session keeps the command: DisposeReaderCommands or the failure path below releases it.
            command = NewCommand(connection, sql);
#pragma warning restore CA2000
            _readerCommands.Add(sql, command);
        }
        try
        {
            command.Parameters.Clear();
            bind(command.Parameters, state);
            return command.ExecuteScalar();
        }
        catch
        {
            // A statement that failed is not kept; its next read compiles it again.
            _readerCommands?.Remove(sql);
            command.Dispose();
            throw;
        }
    }

    private static SqliteCommand NewCommand(SqliteConnection connection, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        try
        {
            command.CommandText = sql;
            return command;
        }
        catch
        {
            command.Dispose();
            throw;
        }
    }

    // Called under exclusive database admission, after all uses (including passive readers) drain.
    internal void Quiesce(bool strict)
    {
        lock (_writerGate)
        lock (_readerGate)
        {
            Interlocked.Increment(ref _quiesces);
            SqliteConnection? reader = _reader, writer = _writer;
            Volatile.Write(ref _reader, null);
            Volatile.Write(ref _writer, null);
            try
            {
                DisposeReaderCommands();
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

    private SqliteConnection OpenReader()
    {
        Interlocked.Increment(ref _readerOpens);
        return OpenConnection(SqliteOpenMode.ReadOnly);
    }

    private SqliteConnection OpenWriter()
    {
        Interlocked.Increment(ref _writerOpens);
        SqliteConnection writer = ProfileSqliteJournalPolicy.OpenWriter(() => OpenConnection(_writerMode),
            _lease.StorageKind(), out string mode);
        try
        {
            Synchronous = (long)Scalar(writer, "PRAGMA synchronous")!;
            JournalMode = mode;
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
        { DataSource = Path, Mode = mode, Pooling = false, DefaultTimeout = 5 }.ToString());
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

        /// <summary>
        /// The first value of a single-statement read that repeats with other key values (a point read). On the
        /// session reader the compiled statement is kept and only bound again: compiling the same text for every
        /// call cost more than the read itself. <paramref name="bind"/> receives an empty parameter collection each
        /// time. One statement is its own read transaction, so the caller opens none around it.
        /// </summary>
        internal object? ReadScalar<TState>(string sql, TState state, Action<SqliteParameterCollection, TState> bind)
            => _owner.ReadScalar(Connection, sql, state, bind);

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
