using System;
using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using MeowChan.Diagnostics;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MeowChan.Persistence;

/// <summary>Estimates logical main-pager reads. The OS may satisfy these from its page cache.</summary>
internal readonly struct SqlitePagerReads : IDisposable
{
    private sealed class ConnectionReads
    {
        internal bool Active;
        internal int PageSize;
    }

    private static readonly ConditionalWeakTable<SqliteConnection, ConnectionReads> States = new();
    private readonly SqliteConnection? _connection;
    private readonly ConnectionReads? _state;
    private readonly MediaReadLane _lane;
    private readonly int _start;

    // The caller owns the connection exclusively throughout the scope. Nested borrows
    // of the same session connection are covered by the outer borrow.
    internal SqlitePagerReads(SqliteConnection connection, MediaReadLane lane, bool includeOpenReads = false)
    {
        if (lane == MediaReadLane.Unclassified || !PerformanceWorkCounters.IsSharedActive) return;
        try
        {
            ConnectionReads state = States.GetValue(connection, static _ => new ConnectionReads());
            if (state.Active || !TryReadMisses(connection, out int pages)) return;
            _connection = connection;
            _state = state;
            _lane = lane;
            _start = includeOpenReads ? 0 : pages;
            state.Active = true;
        }
        catch (Exception error) when (IsProbeFailure(error)) { }
    }

    public void Dispose()
    {
        if (_connection == null || _state == null) return;
        try
        {
            if (!TryReadMisses(_connection, out int pages) || pages <= _start) return;
            int pageSize = _state.PageSize;
            if (pageSize == 0)
            {
                using SqliteCommand command = _connection.CreateCommand();
                command.CommandText = "PRAGMA main.page_size";
                pageSize = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (pageSize is < 512 or > 65536) return;
                _state.PageSize = pageSize;
            }
            MediaReadAttribution.Record(_lane, (long)(pages - _start) * pageSize);
        }
        catch (Exception error) when (IsProbeFailure(error)) { }
        finally { _state.Active = false; }
    }

    private static bool TryReadMisses(SqliteConnection connection, out int pages)
    {
        pages = 0;
        return connection.State == ConnectionState.Open && connection.Handle is { } handle
            && raw.sqlite3_db_status(handle, raw.SQLITE_DBSTATUS_CACHE_MISS, out pages, out _, 0) == raw.SQLITE_OK
            && pages >= 0;
    }

    private static bool IsProbeFailure(Exception error) => error is SqliteException or InvalidOperationException
        or DllNotFoundException or EntryPointNotFoundException or NotSupportedException;
}
