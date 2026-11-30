/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * A correlated IN subquery must depend on the current outer row, including when the same
 * prepared statement is executed again with different data. The counter makes a stale cached
 * subquery result, or an incorrectly reusable query cache, observable.
 */
using System;
using System.Data.Common;
using System.Threading;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Tests;

[Collection(MeasurementCollection.Name)]
public sealed class CorrelatedInSubqueryTests
{
    private const string Query =
        """
        SELECT O.ID
        FROM ORDERS O
        WHERE EXISTS (
            SELECT 1
            FROM CUSTOMERS C
            WHERE O.ID IN (
                SELECT O0.ID
                FROM ORDERS O0
                WHERE C.ID = O0.CID AND COUNT_CALLS(O0.CID) > 0
            ))
        ORDER BY O.ID
        """;

    [Fact]
    public void CorrelatedInResultTracksTheOuterRow()
    {
        CallCounter counter = new();
        using H2Connection connection = new(
            "Data Source=correlated_in_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        ((IH2Extensions)connection).RegisterUdf<int, int>("COUNT_CALLS", counter.Call, deterministic: true);
        connection.Open();

        Execute(connection, "CREATE TABLE CUSTOMERS(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE ORDERS(ID INT PRIMARY KEY, CID INT)");
        Execute(connection, "INSERT INTO CUSTOMERS VALUES (1), (2), (3)");
        Execute(connection, "INSERT INTO ORDERS VALUES (1, 1), (2, 2), (3, 3), (4, 1)");

        Assert.Equal([1, 2, 3, 4], Ids(connection));
        Assert.Equal([1, 2, 3, 4], Ids(connection));
        Assert.InRange(Volatile.Read(ref counter.Count), 0, 16);

        Execute(connection, "UPDATE ORDERS SET CID = 4 WHERE ID = 4");
        Assert.Equal([1, 2, 3], Ids(connection));
    }

    private static int[] Ids(H2Connection connection)
    {
        using H2Command command = new(Query, connection);
        using DbDataReader rows = command.ExecuteReader();
        int[] values = new int[4];
        int count = 0;
        while (rows.Read())
        {
            Assert.True(count < values.Length);
            values[count++] = rows.GetInt32(0);
        }

        int[] result = new int[count];
        Array.Copy(values, result, count);
        return result;
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using H2Command command = new(sql, connection);
        command.ExecuteNonQuery();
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
