/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * A pushed condition on a window partition key can be evaluated before the window without
 * changing the selected partition. The call counter makes the avoided work observable without
 * relying on elapsed time.
 */
using System;
using System.Data.Common;
using System.Threading;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Tests;

[Collection(MeasurementCollection.Name)]
public sealed class DerivedTableWindowPushdownTests
{
    private const int KeyCount = 128;

    private const string Query =
        """
        SELECT K.ID, W.V
        FROM KEYS K
        LEFT JOIN (
            SELECT S.ID, S.V
            FROM (
                SELECT O.ID AS ID, D.V,
                       ROW_NUMBER() OVER (
                           PARTITION BY O.ID
                           ORDER BY COUNT_CALLS(O.ID) NULLS FIRST
                       ) AS RN
                FROM DETAILS D
                CROSS JOIN KEYS O
                WHERE D.K = ?
            ) S
            WHERE S.RN <= 1
        ) W ON K.ID = W.ID
        """;

    private const string NonPartitionQuery =
        """
        SELECT K.ID, W.V
        FROM KEYS K
        LEFT JOIN (
            SELECT S.ID, S.V
            FROM (
                SELECT D.K AS ID, D.V,
                       ROW_NUMBER() OVER (
                           PARTITION BY O.ID
                           ORDER BY COUNT_CALLS(O.ID) NULLS FIRST
                       ) AS RN
                FROM DETAILS D
                CROSS JOIN KEYS O
                WHERE D.K = ?
            ) S
            WHERE S.RN <= 1
        ) W ON K.ID = W.ID
        """;

    private const string MultipleWindowsQuery =
        """
        SELECT K.ID, W.V
        FROM KEYS K
        LEFT JOIN (
            SELECT S.ID, S.V
            FROM (
                SELECT O.ID AS ID, D.V,
                       ROW_NUMBER() OVER (
                           PARTITION BY O.ID
                           ORDER BY COUNT_CALLS(O.ID) NULLS FIRST
                       ) AS RN,
                       ROW_NUMBER() OVER (PARTITION BY D.K ORDER BY D.K) AS OTHER_RN
                FROM DETAILS D
                CROSS JOIN KEYS O
                WHERE D.K = ?
            ) S
            WHERE S.RN <= 1
        ) W ON K.ID = W.ID
        """;

    private const string RankQuery =
        """
        SELECT K.ID, W.V
        FROM KEYS K
        LEFT JOIN (
            SELECT S.ID, S.V
            FROM (
                SELECT O.ID AS ID, D.V,
                       RANK() OVER (
                           PARTITION BY O.ID
                           ORDER BY COUNT_CALLS(O.ID) NULLS FIRST
                       ) AS RN
                FROM DETAILS D
                CROSS JOIN KEYS O
                WHERE D.K = ?
            ) S
            WHERE S.RN <= 1
        ) W ON K.ID = W.ID
        """;

    [Fact]
    public void PartitionKeyLookupDoesNotScanOtherPartitions()
        => AssertWork(Query, deterministic: true, KeyCount, KeyCount);

    [Fact]
    public void NonPartitionKeyKeepsTheReferenceExecutionPath()
        => AssertWork(NonPartitionQuery, deterministic: true, KeyCount * 2 - 1, KeyCount * KeyCount);

    [Fact]
    public void NonDeterministicWindowOrderKeepsTheReferenceExecutionPath()
        => AssertWork(Query, deterministic: false, KeyCount, KeyCount * KeyCount);

    [Fact]
    public void DifferentSecondPartitionKeepsTheReferenceExecutionPath()
        => AssertWork(MultipleWindowsQuery, deterministic: true, KeyCount, KeyCount * KeyCount);

    [Fact]
    public void NonRowNumberWindowKeepsTheReferenceExecutionPath()
        => AssertWork(RankQuery, deterministic: true, KeyCount, KeyCount * KeyCount);

    private static void AssertWork(
        string query, bool deterministic, int expectedRows, int expectedCalls)
    {
        CallCounter counter = new();
        using H2Connection connection = new(
            "Data Source=derived_window_pushdown_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        ((IH2Extensions)connection).RegisterUdf<int, int>(
            "COUNT_CALLS", counter.Call, deterministic: deterministic);
        connection.Open();

        Execute(connection, "CREATE TABLE KEYS(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE DETAILS(K INT, V INT)");
        Execute(connection, "INSERT INTO KEYS SELECT X FROM SYSTEM_RANGE(1, " + KeyCount + ")");
        Execute(connection, "INSERT INTO DETAILS SELECT ID, ID * 10 FROM KEYS");

        using H2Command command = new(query, connection);
        var parameter = command.CreateParameter();
        parameter.Value = 1;
        command.Parameters.Add(parameter);
        using DbDataReader rows = command.ExecuteReader();
        int count = 0;
        while (rows.Read())
        {
            Assert.InRange(rows.GetInt32(0), 1, KeyCount);
            count++;
        }

        Assert.Equal(expectedRows, count);
        Assert.Equal(expectedCalls, Volatile.Read(ref counter.Count));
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
