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
    public void Listagg_over_a_correlated_lateral_unnest_joins_an_array_in_order()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_unnest_listagg_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT PRIMARY KEY, A INT ARRAY)");
        Execute(connection, "INSERT INTO T VALUES (1, ARRAY[10, 20]), (2, ARRAY[30]), (3, ARRAY[])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.ID, (
                SELECT COALESCE(LISTAGG(CAST(u.V AS VARCHAR), ', ') WITHIN GROUP (ORDER BY u.N), '')
                FROM LATERAL UNNEST(t.A) WITH ORDINALITY u(V, N))
            FROM T t ORDER BY t.ID
            """;

        List<(int, string)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.GetString(1)));
        }

        Assert.Equal([(1, "10, 20"), (2, "30"), (3, "")], rows);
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

    [Fact]
    public void Aggregate_over_a_union_of_lateral_and_plain_unnest()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_union_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY, INTS INT ARRAY)");
        Execute(connection, "INSERT INTO P VALUES (1, ARRAY[1, 2, 3])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "P"."ID" FROM "P" WHERE (
                SELECT CAST(COUNT(*) AS integer) FROM (
                    SELECT "I"."value"
                    FROM LATERAL UNNEST("P"."INTS") "I"("value")
                    WHERE "I"."value" > 0
                    UNION
                    SELECT "J"."value"
                    FROM UNNEST(ARRAY[4, 5]) "J"("value")
                ) AS "U") = 5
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
    public void Union_of_an_empty_lateral_unnest_still_returns_the_other_branch()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_union_empty_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY, INTS INT ARRAY)");
        Execute(connection, "INSERT INTO P VALUES (1, ARRAY[1, 2, 3]), (2, ARRAY[])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "P"."ID" FROM "P" WHERE (
                SELECT CAST(COUNT(*) AS integer) FROM (
                    SELECT "I"."value"
                    FROM LATERAL UNNEST("P"."INTS") "I"("value")
                    UNION
                    SELECT "J"."value"
                    FROM UNNEST(ARRAY[4, 5]) "J"("value")
                ) AS "U") = 2
            """;
        List<int> ids = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetInt32(0));
        }

        Assert.Equal([2], ids);
    }

    [Fact]
    public void Union_of_a_lateral_unnest_and_an_array_parameter()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_union_param_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY, INTS INT ARRAY)");
        Execute(connection, "INSERT INTO P VALUES (1, ARRAY[1, 2, 3]), (2, ARRAY[]), (3, ARRAY[11])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "P"."ID", (
                SELECT CAST(COUNT(*) AS integer) FROM (
                    SELECT "I"."value"
                    FROM LATERAL UNNEST("P"."INTS") "I"("value")
                    UNION
                    SELECT "J"."value"
                    FROM UNNEST(?1) "J"("value")
                ) AS "U")
            FROM "P"
            ORDER BY "P"."ID"
            """;
        DbParameter parameter = command.CreateParameter();
        parameter.Value = new[] { 11, 111 };
        command.Parameters.Add(parameter);
        List<(int, int)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.GetInt32(1)));
        }

        Assert.Equal([(1, 5), (2, 2), (3, 2)], rows);
    }

    [Fact]
    public void Lateral_union_branch_reads_an_outer_column_through_a_values_derived_table()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_union_values_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY, S VARCHAR(10))");
        Execute(connection, "INSERT INTO P VALUES (1, 'a')");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "P"."ID", "U"."Value"
            FROM "P"
            LEFT JOIN LATERAL (
                SELECT "V"."Value"
                FROM (VALUES ("P"."S")) AS "V"("Value")
                UNION
                SELECT "P0"."S" AS "Value"
                FROM "P" "P0"
            ) AS "U" ON TRUE
            ORDER BY "P"."ID"
            """;
        List<(int, string)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.GetString(1)));
        }

        Assert.Equal([(1, "a")], rows);
    }

    [Fact]
    public void Join_of_values_and_lateral_unnest_counts_duplicate_matches()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_join_values_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY, INTS INT ARRAY)");
        Execute(connection, "INSERT INTO P VALUES (2, ARRAY[1, 11, 111]), (4, ARRAY[1, 1, 111, 11, 1, 111])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "V"."Value", "I"."value"
            FROM (VALUES (11), (111)) AS "V"("Value")
            INNER JOIN LATERAL UNNEST(ARRAY[1, 1, 111, 11, 1, 111]) AS "I"("value")
                ON "V"."Value" = "I"."value"
            ORDER BY "V"."Value", "I"."value"
            """;
        List<(int, int)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.GetInt32(1)));
        }

        Assert.Equal([(11, 11), (111, 111), (111, 111)], rows);
    }

    [Fact]
    public void Values_lateral_in_a_scalar_subquery_reads_an_outer_column()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_values_scalar_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE B(ID INT)");
        Execute(connection, "INSERT INTO B VALUES (9), (10)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "B"."ID" FROM "B" WHERE (
                SELECT CAST(COUNT(*) AS integer)
                FROM LATERAL (VALUES (7), ("B"."ID")) AS "V"("X")
                WHERE "V"."X" > 8) = 1
            ORDER BY "B"."ID"
            """;
        List<int> ids = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetInt32(0));
        }

        Assert.Equal([9, 10], ids);
    }

    [Fact]
    public void Left_join_lateral_where_false_keeps_a_null_row_without_ordinality()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_unnest_false_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY, A INT ARRAY)");
        Execute(connection, "INSERT INTO P VALUES (1, ARRAY[]), (2, ARRAY[NULL, 1])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "P"."ID", "N1"."VALUE", "N1"."ORD"
            FROM "P"
            LEFT JOIN LATERAL (
                SELECT "N"."VALUE", "N"."ORD"
                FROM LATERAL UNNEST("P"."A") WITH ORDINALITY "N"("VALUE", "ORD")
                WHERE FALSE
            ) AS "N1" ON TRUE
            ORDER BY "P"."ID"
            """;
        List<(int, bool, bool)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.IsDBNull(1), reader.IsDBNull(2)));
        }

        Assert.Equal([(1, true, true), (2, true, true)], rows);
    }

    [Fact]
    public void Union_with_a_lateral_slice_and_a_parameter_collection_counts_its_rows()
    {
        using H2Connection connection = new(
            $"Data Source=lateral_union_slice_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY, INTS INT ARRAY)");
        Execute(connection, "INSERT INTO P VALUES (3, ARRAY[1, 1, 10, 10, 10, 1, 10]), "
            + "(4, ARRAY[1, 1, 111, 11, 1, 111])");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "P"."ID", (
                SELECT CAST(COUNT(*) AS integer)
                FROM (
                    SELECT "S"."value"
                    FROM UNNEST(?) "S"("value")
                    UNION
                    SELECT "I2"."value"
                    FROM (
                        SELECT "I1"."value"
                        FROM (
                            SELECT DISTINCT "I0"."value"
                            FROM (
                                SELECT "I"."value"
                                FROM LATERAL UNNEST("P"."INTS") "I"("value")
                                ORDER BY "I"."value" NULLS FIRST
                                OFFSET 1
                            ) AS "I0"
                        ) AS "I1"
                        ORDER BY "I1"."value" DESC NULLS LAST
                        LIMIT 20
                    ) AS "I2"
                ) AS "U")
            FROM "P"
            ORDER BY "P"."ID"
            """;
        DbParameter parameter = command.CreateParameter();
        parameter.Value = new[] { 111 };
        command.Parameters.Add(parameter);
        List<(int, int)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.GetInt32(1)));
        }

        Assert.Equal([(3, 3), (4, 3)], rows);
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
