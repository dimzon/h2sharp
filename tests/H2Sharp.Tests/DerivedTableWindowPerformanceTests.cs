/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * The derived-window lookup shape found in the slow EF Core include test. The measurement is
 * isolated from oracle tests and uses a fixed synthetic data set, so it exercises repeated
 * pushed partition-key lookups without making the unit test depend on the provider fixture.
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using H2Sharp.Data;
using Xunit;
using Xunit.Abstractions;

namespace H2Sharp.Tests;

[Collection(MeasurementCollection.Name)]
public sealed class DerivedTableWindowPerformanceTests
{
    private const int KeyCount = 128;

    private readonly ITestOutputHelper output;

    public DerivedTableWindowPerformanceTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    private const string Query =
        """
        SELECT K.ID, W.V, W.RN
        FROM KEYS K
        LEFT JOIN (
            SELECT S.ID, S.V, S.RN
            FROM (
                SELECT O.ID AS ID, D.V,
                       ROW_NUMBER() OVER (PARTITION BY O.ID ORDER BY O.ID NULLS FIRST) AS RN
                FROM DETAILS D
                CROSS JOIN KEYS O
                WHERE D.K = ?
            ) S
            WHERE S.RN <= 1
        ) W ON K.ID = W.ID
        """;

    private const string ControlQuery =
        """
        SELECT K.ID
        FROM KEYS K
        LEFT JOIN (SELECT D.K AS ID FROM DETAILS D WHERE D.K = 1) W ON K.ID = W.ID
        """;

    [Fact]
    public void RepeatedDerivedWindowLookupsKeepResultsAndAllocationBound()
    {
        using H2Connection connection = Open();
        Assert.Equal(KeyCount, Run(connection, ControlQuery));
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(KeyCount, Run(connection, Query));
        }

        long allocations = MeasureAllocations(connection);
        Stopwatch stopwatch = Stopwatch.StartNew();
        Assert.Equal(KeyCount, Run(connection, Query));
        stopwatch.Stop();
        output.WriteLine($"derived-window keys={KeyCount} allocated={allocations} elapsed={stopwatch.ElapsedMilliseconds} ms");
        // Ten times the optimized floor: broad enough for runtime noise, low enough to catch
        // a return to per-lookup full-window materialization.
        Assert.InRange(allocations, 0, 4_000_000);
    }

    private static H2Connection Open()
    {
        H2Connection connection = new(
            "Data Source=derived_window_perf_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE KEYS(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE DETAILS(K INT, V INT)");
        Execute(connection,
            "INSERT INTO KEYS SELECT X FROM SYSTEM_RANGE(1, " + KeyCount + ")");
        Execute(connection, "INSERT INTO DETAILS SELECT ID, ID * 10 FROM KEYS");
        return connection;
    }

    private static long MeasureAllocations(H2Connection connection)
    {
        long smallest = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            long before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(KeyCount, Run(connection, Query));
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < smallest)
            {
                smallest = allocated;
            }
        }

        return smallest;
    }

    private static int Execute(H2Connection connection, string sql)
    {
        using H2Command command = new(sql, connection);
        return command.ExecuteNonQuery();
    }

    private static int Run(H2Connection connection, string query)
    {
        using H2Command command = new(query, connection);
        if (ReferenceEquals(query, Query))
        {
            var parameter = command.CreateParameter();
            parameter.Value = 1;
            command.Parameters.Add(parameter);
        }

        using DbDataReader rows = command.ExecuteReader();
        List<string> distinct = [];
        int count = 0;
        while (rows.Read())
        {
            int id = rows.GetInt32(0);
            Assert.True(id > 0);
            distinct.Add(rows.FieldCount == 1
                ? id.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : id + ":" + (rows.IsDBNull(1) ? "NULL" : rows.GetString(1))
                    + ":" + (rows.IsDBNull(2) ? "NULL" : rows.GetString(2)));
            count++;
        }

        if (count != KeyCount)
        {
            throw new InvalidOperationException("row count=" + count + "; rows=" + string.Join(",", distinct));
        }

        return count;
    }
}
