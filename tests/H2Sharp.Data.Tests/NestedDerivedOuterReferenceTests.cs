/*
 * A derived table nested inside a LATERAL body may still read a column of the
 * outer query. This is the engine-side reproduction of the EF Core split/filtered
 * include shape that currently fails in the provider.
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class NestedDerivedOuterReferenceTests
{
    [Fact]
    public void Nested_plain_derived_table_can_read_a_grandparent_column()
    {
        using H2Connection connection = new(
            $"Data Source=nested_outer_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE L1(ID INT PRIMARY KEY, VAL INT)");
        Execute(connection, "CREATE TABLE L2(ID INT PRIMARY KEY, L1ID INT)");
        Execute(connection, "CREATE TABLE L3(ID INT PRIMARY KEY, L2ID INT, VAL INT)");
        Execute(connection, "INSERT INTO L1 VALUES (1, 10), (2, 20)");
        // The join reads d.ID = l2.ID, so L2's key has to sit in L3's key range. L3.VAL = 20
        // makes the grandparent read (l1.VAL inside the nested derived table) the only reason
        // the second outer row loses its child: for l1 = (2, 20) the filter empties d.
        Execute(connection, "INSERT INTO L2 VALUES (1000, 1)");
        Execute(connection, "INSERT INTO L3 VALUES (1000, 1000, 20)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT l1.ID, x.ID
            FROM L1 l1
            LEFT JOIN LATERAL (
                SELECT d.ID
                FROM L2 l2
                LEFT JOIN (
                    SELECT l3.ID
                    FROM L3 l3
                    WHERE l3.VAL <> l1.VAL
                ) d ON d.ID = l2.ID
            ) x ON TRUE
            ORDER BY l1.ID
            """;

        List<(int, int?)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1)));
        }

        Assert.Equal([(1, 1000), (2, null)], rows);
    }

    [Fact]
    public void Grandparent_column_inside_nested_from_lateral_is_bound()
    {
        using H2Connection connection = new(
            $"Data Source=nested_grandparent_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE A(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE B(ID INT PRIMARY KEY, AID INT)");
        Execute(connection, "CREATE TABLE C(ID INT PRIMARY KEY, BID INT)");
        Execute(connection, "INSERT INTO A VALUES (1), (2)");
        Execute(connection, "INSERT INTO B VALUES (10, 1), (20, 2)");
        Execute(connection, "INSERT INTO C VALUES (100, 10), (200, 20)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.ID, d.CID
            FROM A a
            LEFT JOIN (
                SELECT b.ID AS BID, b.AID, y.ID AS CID
                FROM B b
                LEFT JOIN LATERAL (
                    SELECT x.ID
                    FROM LATERAL (
                        SELECT c.ID
                        FROM C c
                        WHERE b.ID = c.BID
                    ) x
                ) y ON TRUE
            ) d ON a.ID = d.AID
            ORDER BY a.ID
            """;

        List<(int, int?)> rows = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1)));
        }

        Assert.Equal([(1, 100), (2, 200)], rows);
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
