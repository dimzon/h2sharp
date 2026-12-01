/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * D-057: a registered table UDF on the right of LATERAL reads the outer row. The EF Core
 * provider needs this for its JSON table function, whose first argument is the owning
 * column of the outer table.
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Text;
using System.Text.Json;
using H2Sharp.Data;
using H2Sharp.Data.Extensions;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class LateralTableUdfTests
{
    [Fact]
    public void ATableUdfOnTheRightOfLeftJoinLateralReadsTheOuterColumn()
    {
        using H2Connection connection = NewConnection();
        ((IH2Extensions)connection).RegisterTableUdf<string, string>("SPLIT", (value, separator) =>
        {
            // The columns are asked for at prepare time, when a LATERAL argument has no
            // outer row yet and arrives as NULL.
            string[] parts = value is null ? [] : value.Split(separator!);
            object?[][] rows = new object?[parts.Length][];
            for (int i = 0; i < parts.Length; i++)
            {
                rows[i] = [i, parts[i]];
            }

            return new H2TableUdfResult(
                [new H2TableUdfColumn("K", typeof(int)), new H2TableUdfColumn("V", typeof(string))],
                rows);
        });
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT, DATA VARCHAR)");
        Execute(connection, "INSERT INTO T VALUES (1, 'a,b'), (2, 'c')");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT T.ID, F.K, F.V
            FROM T
            LEFT JOIN LATERAL SPLIT(T.DATA, ',') F ON TRUE
            ORDER BY T.ID, F.K
            """;
        using DbDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0) + ":" + reader.GetInt32(1) + ":" + reader.GetString(2));
        }

        Assert.Equal(["1:0:a", "1:1:b", "2:0:c"], rows);
    }

    [Fact]
    public void ALateralTableUdfCanBeTheOnlyFromItemOfACorrelatedSubquery()
    {
        using H2Connection connection = NewConnection();
        ((IH2Extensions)connection).RegisterTableUdf<string, string>("SPLIT", (value, separator) =>
        {
            string[] parts = value is null ? [] : value.Split(separator!);
            object?[][] rows = new object?[parts.Length][];
            for (int i = 0; i < parts.Length; i++)
            {
                rows[i] = [i, parts[i]];
            }

            return new H2TableUdfResult(
                [new H2TableUdfColumn("K", typeof(int)), new H2TableUdfColumn("V", typeof(string))],
                rows);
        });
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT, DATA VARCHAR)");
        Execute(connection, "INSERT INTO T VALUES (1, 'a,b'), (2, 'c')");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT T.ID, (
                SELECT F.V
                FROM LATERAL SPLIT(T.DATA, ',') F
                WHERE F.K = 0)
            FROM T
            ORDER BY T.ID
            """;
        using DbDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0) + ":" + reader.GetString(1));
        }

        Assert.Equal(["1:a", "2:c"], rows);
    }

    [Fact]
    public void ATableUdfInAScalarSubqueryReadsTheEnclosingColumn()
    {
        using H2Connection connection = NewConnection();
        ((IH2Extensions)connection).RegisterTableUdf<string, string>("SPLIT", (value, separator) =>
        {
            string[] parts = value is null ? [] : value.Split(separator!);
            object?[][] rows = new object?[parts.Length][];
            for (int i = 0; i < parts.Length; i++)
            {
                rows[i] = [i, parts[i]];
            }

            return new H2TableUdfResult(
                [new H2TableUdfColumn("K", typeof(int)), new H2TableUdfColumn("V", typeof(string))],
                rows);
        });
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT, DATA VARCHAR)");
        Execute(connection, "INSERT INTO T VALUES (1, 'a,b,c'), (2, 'd')");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT T.ID, (
                SELECT COUNT(*)
                FROM LATERAL SPLIT(T.DATA, ',') F)
            FROM T
            ORDER BY T.ID
            """;
        using DbDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0) + ":" + reader.GetInt64(1));
        }

        Assert.Equal(["1:3", "2:1"], rows);
    }

    [Fact]
    public void CorrelatedUnnestInsideADerivedTableOfAScalarSubquery()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_udf_derived_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT, A INT ARRAY)");
        Execute(connection, "INSERT INTO T VALUES (1, ARRAY[10, 20]), (2, ARRAY[30])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT T.ID, (
                SELECT COUNT(*)
                FROM (
                    SELECT X
                    FROM LATERAL UNNEST(T.A) U(X)
                ) D)
            FROM T
            ORDER BY T.ID
            """;
        using DbDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0) + ":" + reader.GetInt64(1));
        }

        Assert.Equal(["1:2", "2:1"], rows);
    }

    [Fact]
    public void CorrelatedUnnestInsideASetOperationOfADerivedTable()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_udf_union_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT, A INT ARRAY)");
        Execute(connection, "INSERT INTO T VALUES (1, ARRAY[10, 20]), (2, ARRAY[30])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT T.ID, (
                SELECT COUNT(*)
                FROM (
                    SELECT X
                    FROM LATERAL UNNEST(T.A) U(X)
                    INTERSECT
                    VALUES (10), (20)
                ) D)
            FROM T
            ORDER BY T.ID
            """;
        using DbDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0) + ":" + reader.GetInt64(1));
        }

        Assert.Equal(["1:2", "2:0"], rows);
    }

    [Fact]
    public void ATableUdfJsonElementColumnIsReadAsAJsonStream()
    {
        using H2Connection connection = NewConnection();
        using JsonDocument document = JsonDocument.Parse("""{"a":1}""");
        ((IH2Extensions)connection).RegisterTableUdf("JSON_ROW", () =>
            new H2TableUdfResult(
                [new H2TableUdfColumn("V", typeof(JsonElement))],
                new[] { new object?[] { document.RootElement.Clone() } }));
        connection.Open();

        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT V FROM JSON_ROW()";
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        using Stream stream = reader.GetStream(0);
        using StreamReader text = new(stream, Encoding.UTF8);
        Assert.Equal("""{"a":1}""", text.ReadToEnd());
    }

    private static H2Connection NewConnection()
        => new($"Data Source=lateral_udf_{Guid.NewGuid():N};IGNORE_UNKNOWN_SETTINGS=TRUE;Storage=Memory");

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery();
    }
}
