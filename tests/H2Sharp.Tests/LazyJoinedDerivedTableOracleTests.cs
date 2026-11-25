/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Upstream 1ee3a2ad: with LAZY_QUERY_EXECUTION a joined derived table was evaluated once per
 * outer row instead of once per query. The regression counts calls of a deterministic UDF.
 */
using System;
using System.Data.Common;
using System.Threading;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Tests;

public sealed class LazyJoinedDerivedTableOracleTests
{
    private const int Rows = 5000;

    private const string Query =
        "SELECT COUNT(ONE.X) FROM ONE " +
        "JOIN (SELECT COUNT_CALLS(Y) AS VAL FROM ONE WHERE Y < 50) SUBQ " +
        "ON SUBQ.VAL = ONE.X";

    [Fact]
    public void LazyExecutionReusesJoinedDerivedTable()
    {
        CallCounter counter = new();
        using H2Connection connection = new(
            "Data Source=lazy_joined_derived_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        ((IH2Extensions)connection).RegisterUdf<int, int>("COUNT_CALLS", counter.Call, deterministic: true);
        connection.Open();

        try
        {
            Execute(connection, "CREATE TABLE ONE(X INT, Y INT)");
            for (int i = 0; i < Rows; i++)
            {
                Execute(connection, "INSERT INTO ONE VALUES (" + i / 100 + ", " + i + ")");
            }

            long eagerRows = Run(connection, counter, lazy: false, out int eagerCalls);
            long lazyRows = Run(connection, counter, lazy: true, out int lazyCalls);

            Assert.Equal(5000, eagerRows);
            Assert.Equal(eagerRows, lazyRows);
            Assert.True(eagerCalls > 0);
            Assert.Equal(eagerCalls, lazyCalls);
        }
        finally
        {
            connection.Close();
        }
    }

    private static long Run(
        H2Connection connection, CallCounter counter, bool lazy, out int calls)
    {
        Volatile.Write(ref counter.Count, 0);
        Execute(connection, "SET LAZY_QUERY_EXECUTION " + (lazy ? 1 : 0));
        using DbCommand command = connection.CreateCommand();
        command.CommandText = Query;
        long rows = Convert.ToInt64(command.ExecuteScalar());
        calls = Volatile.Read(ref counter.Count);
        return rows;
    }

    private static int Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    private sealed class CallCounter
    {
        internal int Count;

        internal int Call(int value)
        {
            Interlocked.Increment(ref Count);
            return value;
        }
    }
}
