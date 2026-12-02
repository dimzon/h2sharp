/*
 * LATERAL derived tables inside correlated subqueries are emitted by EF Core for
 * filtered includes and skip navigations. These tests pin the engine behavior
 * independently of the provider (D-057).
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class LateralDerivedCorrelationTests
{
    [Fact]
    public void Correlated_subquery_can_read_an_outer_column_through_a_lateral_derived_table()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE A(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE B(ID INT PRIMARY KEY, A_ID INT)");
        Execute(connection, "CREATE TABLE C(ID INT PRIMARY KEY, B_ID INT)");
        Execute(connection, "INSERT INTO A VALUES (1), (2)");
        Execute(connection, "INSERT INTO B VALUES (10, 1), (20, 2)");
        Execute(connection, "INSERT INTO C VALUES (100, 10), (200, 20)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.ID
            FROM A a LEFT JOIN B b ON b.A_ID = a.ID
            WHERE 200 IN (
                SELECT n.ID FROM LATERAL (
                    SELECT c.ID FROM C c WHERE b.ID = c.B_ID
                ) n
            )
            ORDER BY a.ID
            """;

        Assert.Equal([2], ReadIds(command));
    }

    [Fact]
    public void Nested_lateral_derived_table_binds_an_outer_join_row()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE A(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE B(ID INT PRIMARY KEY, A_ID INT)");
        Execute(connection, "CREATE TABLE C(ID INT PRIMARY KEY, B_ID INT)");
        Execute(connection, "CREATE TABLE D(ID INT PRIMARY KEY, C_ID INT)");
        Execute(connection, "INSERT INTO A VALUES (1), (2)");
        Execute(connection, "INSERT INTO B VALUES (10, 1), (20, 2)");
        Execute(connection, "INSERT INTO C VALUES (100, 10), (200, 20)");
        Execute(connection, "INSERT INTO D VALUES (1000, 100), (2000, 200)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.ID
            FROM A a LEFT JOIN B b ON b.A_ID = a.ID
            LEFT JOIN LATERAL (
                SELECT n.ID FROM LATERAL (
                    SELECT d.ID
                    FROM C c INNER JOIN D d ON d.C_ID = c.ID
                    WHERE b.ID = c.B_ID
                    ORDER BY d.ID NULLS FIRST
                    LIMIT 2 OFFSET 1
                ) n
            ) m ON TRUE
            ORDER BY a.ID
            """;

        Assert.Equal([1, 2], ReadIds(command));
    }

    [Fact]
    public void Provider_shape_with_quoted_names_and_nested_join_runs()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE \"EntityOnes\"(\"Id\" INT PRIMARY KEY, \"Name\" VARCHAR(20))");
        Execute(connection, "CREATE TABLE \"JoinOneToTwo\"(\"OneId\" INT, \"TwoId\" INT)");
        Execute(connection, "CREATE TABLE \"EntityTwos\"(\"Id\" INT PRIMARY KEY, \"Name\" VARCHAR(20))");
        Execute(connection, "CREATE TABLE \"JoinTwoToThree\"(\"TwoId\" INT, \"ThreeId\" INT)");
        Execute(connection, "CREATE TABLE \"EntityThrees\"(\"Id\" INT PRIMARY KEY, \"Name\" VARCHAR(20))");
        Execute(connection, "INSERT INTO \"EntityOnes\" VALUES (1, 'a'), (2, 'b')");
        Execute(connection, "INSERT INTO \"EntityTwos\" VALUES (10, 'x'), (20, 'y')");
        Execute(connection, "INSERT INTO \"EntityThrees\" VALUES (100, 'p')");
        Execute(connection, "INSERT INTO \"JoinOneToTwo\" VALUES (1, 10), (2, 20)");
        Execute(connection, "INSERT INTO \"JoinTwoToThree\" VALUES (10, 100)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "e"."Id", "s1"."Id"
            FROM "EntityOnes" "e"
            LEFT JOIN LATERAL (
                SELECT "s"."Id", "s0"."Id" AS "Id0"
                FROM LATERAL (
                    SELECT "e0"."Id"
                    FROM "JoinOneToTwo" "j"
                    INNER JOIN "EntityTwos" "e0" ON "j"."TwoId" = "e0"."Id"
                    WHERE "e"."Id" = "j"."OneId"
                    ORDER BY "e0"."Id" NULLS FIRST
                    LIMIT 2 OFFSET 1
                ) AS "s"
                LEFT JOIN (
                    SELECT "e1"."Id", "j0"."TwoId"
                    FROM "JoinTwoToThree" "j0"
                    INNER JOIN "EntityThrees" "e1" ON "j0"."ThreeId" = "e1"."Id"
                    WHERE "e1"."Id" < 10
                ) AS "s0" ON "s"."Id" = "s0"."TwoId"
            ) AS "s1" ON TRUE
            ORDER BY "e"."Id"
            """;

        Assert.Equal([1, 2], ReadIds(command));
    }

    [Fact]
    public void Self_join_shape_with_outer_limit_binds_the_outer_entity()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE \"EntityOnes\"(\"Id\" INT PRIMARY KEY, \"Name\" VARCHAR(20))");
        Execute(connection, "CREATE TABLE \"JoinOneSelfPayload\"(\"LeftId\" INT, \"RightId\" INT)");
        Execute(connection, "INSERT INTO \"EntityOnes\" VALUES (1, 'a'), (2, 'b'), (3, 'c')");
        Execute(connection, "INSERT INTO \"JoinOneSelfPayload\" VALUES (1, 2), (2, 3)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "s0"."Id", "s0"."Name"
            FROM "EntityOnes" "e"
            LEFT JOIN LATERAL (
                SELECT "s"."Id", "s"."Name"
                FROM LATERAL (
                    SELECT "e0"."Id", "e0"."Name"
                    FROM "JoinOneSelfPayload" "j"
                    INNER JOIN "EntityOnes" "e0" ON "j"."RightId" = "e0"."Id"
                    WHERE "e"."Id" = "j"."LeftId"
                    ORDER BY "e0"."Id" NULLS FIRST
                    LIMIT 1
                ) AS "s"
                ORDER BY "s"."Id" NULLS FIRST
                LIMIT 1
            ) AS "s0" ON TRUE
            """;

        List<int?> ids = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read()) ids.Add(reader.IsDBNull(0) ? null : reader.GetInt32(0));
        Assert.Equal([2, 3, null], ids);
    }

    [Fact]
    public void Nested_lateral_projection_can_read_more_than_one_enclosing_alias()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE A(ID INT PRIMARY KEY, NAME VARCHAR(20))");
        Execute(connection, "CREATE TABLE B(ID INT PRIMARY KEY, A_ID INT, NAME VARCHAR(20))");
        Execute(connection, "CREATE TABLE C(ID INT PRIMARY KEY, B_ID INT, NAME VARCHAR(20))");
        Execute(connection, "INSERT INTO A VALUES (1, 'a')");
        Execute(connection, "INSERT INTO B VALUES (10, 1, 'b')");
        Execute(connection, "INSERT INTO C VALUES (100, 10, 'c')");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.NAME, o2.N1, o2.N2, o2.N3
            FROM A a
            LEFT JOIN LATERAL (
                SELECT s.N1, s.N2, s.N3
                FROM B o1
                CROSS JOIN LATERAL (
                    SELECT a.NAME AS N1, o1.NAME AS N2, c.NAME AS N3
                    FROM C c WHERE o1.ID = c.B_ID
                ) s
                WHERE a.ID = o1.A_ID
            ) o2 ON TRUE
            """;

        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("a", reader.GetString(0));
        Assert.Equal("a", reader.GetString(1));
        Assert.Equal("b", reader.GetString(2));
        Assert.Equal("c", reader.GetString(3));
        Assert.False(reader.Read());
    }

    [Fact]
    public void Correlated_scalar_subquery_reads_an_outer_column_through_a_lateral_join()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE C(ID INT PRIMARY KEY, P_ID INT)");
        Execute(connection, "INSERT INTO P VALUES (1), (2)");
        Execute(connection, "INSERT INTO C VALUES (10, 1), (20, 1), (30, 2)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "p"."ID", (
                SELECT CAST(COALESCE(SUM(COALESCE("c"."ID", 0)), 0) AS integer)
                FROM (
                    SELECT 1
                ) AS "e"
                LEFT JOIN LATERAL (
                    SELECT "c"."ID"
                    FROM "C" "c"
                    WHERE "p"."ID" = "c"."P_ID"
                ) AS "c" ON TRUE)
            FROM "P" "p"
            ORDER BY "p"."ID"
            """;

        List<(int, int)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.GetInt32(1)));
        }

        Assert.Equal([(1, 30), (2, 30)], rows);
    }

    [Fact]
    public void Lateral_values_row_subquery_keeps_the_column_type_for_sum()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE C(ID INT PRIMARY KEY, P_ID INT)");
        Execute(connection, "INSERT INTO P VALUES (1), (2)");
        Execute(connection, "INSERT INTO C VALUES (10, 1), (20, 1), (30, 2)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.ID
            FROM P p
            WHERE (
                SELECT CAST(COALESCE(SUM(v."Value"), 0) AS integer)
                FROM LATERAL (VALUES (100), ((
                    SELECT CAST(COUNT(*) AS integer)
                    FROM C c
                    WHERE p.ID = c.P_ID))) v("Value")
            ) > 101
            ORDER BY p.ID
            """;

        Assert.Equal([1], ReadIds(command));
    }

    [Fact]
    public void Select_without_from_evaluates_its_expressions_once()
    {
        using H2Connection connection = CreateConnection();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 7, (SELECT 11)";
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(7, reader.GetInt32(0));
        Assert.Equal(11, reader.GetInt32(1));
        Assert.False(reader.Read());
    }

    private static H2Connection CreateConnection()
    {
        H2Connection connection = new(
            $"Data Source=lateral_derived_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        return connection;
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<int> ReadIds(DbCommand command)
    {
        List<int> ids = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetInt32(0));
        }

        return ids;
    }
}
