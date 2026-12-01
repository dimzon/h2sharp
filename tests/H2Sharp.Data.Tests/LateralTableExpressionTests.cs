/*
 * .NET-only deviation approved by the user: H2 2.5 has no LATERAL, but the EF Core
 * provider needs a correlated derived table for SelectMany(...Take(N)) shapes.
 * There is no JVM oracle for these statements; the reference refuses LATERAL.
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class LateralTableExpressionTests
{
    [Fact]
    public void Cross_join_lateral_runs_the_subquery_for_each_outer_row()
    {
        using H2Connection connection = CreateSeeded();

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.ID, o.ID
            FROM C c CROSS JOIN LATERAL (
                SELECT o.ID FROM O o WHERE o.CID = c.ID ORDER BY o.ID FETCH FIRST 2 ROWS ONLY
            ) o
            ORDER BY c.ID, o.ID
            """;

        Assert.Equal(
            [("F1", 1), ("F1", 2), ("F2", 101), ("F2", 102)],
            ReadPairs(command));
    }

    [Fact]
    public void Left_join_lateral_keeps_an_outer_row_with_no_matches()
    {
        using H2Connection connection = CreateSeeded();

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.ID, o.ID
            FROM C c LEFT JOIN LATERAL (
                SELECT o.ID FROM O o WHERE o.CID = c.ID AND o.ID > 100 ORDER BY o.ID FETCH FIRST 1 ROW ONLY
            ) o ON TRUE
            ORDER BY c.ID
            """;

        Assert.Equal(
            [("F1", null), ("F2", 101), ("F3", null)],
            ReadPairs(command));
    }

    [Fact]
    public void Correlated_unnest_runs_for_each_outer_row()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_unnest_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT PRIMARY KEY, A INT ARRAY)");
        Execute(connection, "INSERT INTO T VALUES (1, ARRAY[10, 20]), (2, ARRAY[30])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.ID, u.X, u.N
            FROM T t CROSS JOIN LATERAL UNNEST(t.A) WITH ORDINALITY AS u(X, N)
            ORDER BY t.ID, u.N
            """;

        List<(int, int, int)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2)));
        }

        Assert.Equal([(1, 10, 1), (1, 20, 2), (2, 30, 1)], rows);
    }

    [Fact]
    public void Lateral_unnest_can_be_the_only_from_item_of_a_correlated_subquery()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_unnest_scalar_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT PRIMARY KEY, A INT ARRAY)");
        Execute(connection, "INSERT INTO T VALUES (1, ARRAY[10, 20]), (2, ARRAY[30])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.ID, (SELECT COUNT(*) FROM LATERAL UNNEST(t.A) s WHERE s.C1 > 20)
            FROM T t ORDER BY t.ID
            """;

        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal(0L, reader.GetInt64(1));
        Assert.True(reader.Read());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.Equal(1L, reader.GetInt64(1));
    }

    [Fact]
    public void In_predicate_reads_a_correlated_lateral_unnest_per_outer_row()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_unnest_in_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE P(ID INT, INTS INT ARRAY)");
        Execute(connection, "INSERT INTO P VALUES (1, ARRAY[11, 2]), (2, ARRAY[3])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "P"."ID"
            FROM "P"
            WHERE 11 IN (
                SELECT "i"."value"
                FROM LATERAL UNNEST("P"."INTS") "i"("value")
                WHERE "i"."value" > 1
            )
            """;

        List<int> ids = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetInt32(0));
        }

        Assert.Equal([1], ids);
    }

    [Fact]
    public void Distinct_lateral_select_can_project_an_outer_column()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_distinct_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT, A INT ARRAY)");
        Execute(connection, "INSERT INTO T VALUES (1, ARRAY[10, 20]), (2, ARRAY[30])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "T"."ID", (
                SELECT CAST(COUNT(*) AS integer)
                FROM LATERAL (
                    SELECT DISTINCT "T"."ID", "u"."value"
                    FROM LATERAL UNNEST("T"."A") "u"("value")
                ) AS "x")
            FROM "T"
            ORDER BY "T"."ID"
            """;
        List<int> counts = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            counts.Add(reader.GetInt32(1));
        }

        Assert.Equal([2, 1], counts);
    }

    private static H2Connection CreateSeeded()
    {
        H2Connection connection = new(
            $"Data Source=lateral_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE C(ID VARCHAR(10) PRIMARY KEY)");
        Execute(connection, "CREATE TABLE O(ID INT PRIMARY KEY, CID VARCHAR(10))");
        Execute(connection, "INSERT INTO C VALUES ('F1'), ('F2'), ('F3')");
        for (int i = 1; i <= 3; i++)
        {
            Execute(connection, $"INSERT INTO O VALUES ({i}, 'F1')");
            Execute(connection, $"INSERT INTO O VALUES ({i + 100}, 'F2')");
        }

        return connection;
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<(string, int?)> ReadPairs(DbCommand command)
    {
        List<(string, int?)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt32(1)));
        }

        return rows;
    }
}
