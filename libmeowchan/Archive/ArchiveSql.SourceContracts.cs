using System;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal static partial class ArchiveSql
{
    internal static void CreateSourceContractSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = Command(connection, transaction, """
            CREATE TABLE IF NOT EXISTS archive_source_contracts (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL,
                decimal_post_order INTEGER NOT NULL CHECK(decimal_post_order IN (0,1)),
                PRIMARY KEY(source,board,thread),
                FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread) ON DELETE CASCADE);
            """);
        command.ExecuteNonQuery();
    }

    private const string WritePostOrderSql = """
        INSERT INTO archive_source_contracts(source,board,thread,decimal_post_order)
        VALUES($source,$board,$thread,$order)
        ON CONFLICT(source,board,thread) DO UPDATE SET decimal_post_order=excluded.decimal_post_order;
        """;

    private const string ReadPostOrderSql =
        "SELECT decimal_post_order FROM archive_source_contracts WHERE source=$source AND board=$board AND thread=$thread;";

    internal static void WritePostOrder(SqliteConnection connection, SqliteTransaction transaction, ResourceId id,
        bool? decimalOrder, ProfileSqliteSession.SessionConnection? session = null)
    {
        if (decimalOrder == null) return;
        using ProfileSqliteSession.PreparedCommandLease lease = ProfileSqliteSession.RentCommand(
            connection, session, WritePostOrderSql, transaction, static command =>
            {
                AddIdParameters(command);
                command.Parameters.Add("$order", SqliteType.Integer);
            });
        try
        {
            SqliteCommand command = lease.Command;
            BindIdParameters(command, id);
            command.Parameters[3].Value = decimalOrder.Value ? 1 : 0;
            command.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
    }

    private static bool? ReadPostOrder(SqliteConnection connection, SqliteTransaction transaction, ResourceId id,
        int? schemaVersion = null, ProfileSqliteSession.SessionConnection? session = null)
    {
        // Read-only library consumers can still inspect older catalogs without upgrading or plugins.
        if ((schemaVersion ?? GetPragma(connection, "user_version", transaction)) < 3) return null;
        using ProfileSqliteSession.PreparedCommandLease lease = ProfileSqliteSession.RentCommand(
            connection, session, ReadPostOrderSql, transaction, AddIdParameters);
        try
        {
            BindIdParameters(lease.Command, id);
            object? value = lease.Command.ExecuteScalar();
            return value is null or DBNull ? null : Convert.ToInt32(value) == 1;
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
    }
}
