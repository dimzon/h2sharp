/*
 * The two commands EF Core emits for a split include: the first selects the
 * parent rows, the second reloads the included collection. This file pins the
 * engine side of that exchange independently of the provider shaper.
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class SplitQueryEngineTests
{
    [Fact]
    public void Both_split_commands_read_the_same_parent_and_collection_keys()
    {
        using H2Connection connection = new(
            $"Data Source=split_query_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        Execute(connection, """
            CREATE TABLE "Customers" (
                "CustomerID" VARCHAR(8) PRIMARY KEY, "Address" VARCHAR(64), "City" VARCHAR(32),
                "CompanyName" VARCHAR(64), "ContactName" VARCHAR(32), "ContactTitle" VARCHAR(32),
                "Country" VARCHAR(32), "Fax" VARCHAR(32), "Phone" VARCHAR(32),
                "PostalCode" VARCHAR(16), "Region" VARCHAR(16))
            """);
        Execute(connection, """
            CREATE TABLE "Orders" (
                "OrderID" INT PRIMARY KEY, "CustomerID" VARCHAR(8),
                "EmployeeID" INT, "OrderDate" DATE)
            """);
        Execute(connection, "INSERT INTO \"Customers\" VALUES ('F1', 'a', 'c', 'n', 'p', 't', 'co', 'f', 'ph', 'po', 'r')");
        for (int i = 1; i <= 7; i++)
        {
            Execute(connection, $"INSERT INTO \"Orders\" VALUES ({i}, 'F1', 1, DATE '2024-01-01')");
        }

        List<(string, int)> first = ReadPairs(connection, """
            SELECT "c"."CustomerID", "o0"."OrderID"
            FROM "Customers" "c"
            CROSS JOIN LATERAL (
                SELECT "o"."OrderID"
                FROM "Orders" "o"
                WHERE "o"."CustomerID" = "c"."CustomerID"
                ORDER BY "c"."CustomerID" NULLS FIRST
                LIMIT 5
            ) AS "o0"
            WHERE "c"."CustomerID" LIKE 'F%'
            ORDER BY "c"."CustomerID" NULLS FIRST, "o0"."OrderID" NULLS FIRST
            """);

        Assert.Equal([("F1", 1), ("F1", 2), ("F1", 3), ("F1", 4), ("F1", 5)], first);

        List<(int, string, int)> second = ReadTriples(connection, """
            SELECT "o1"."OrderID", "c"."CustomerID", "o0"."OrderID"
            FROM "Customers" "c"
            CROSS JOIN LATERAL (
                SELECT "o"."OrderID"
                FROM "Orders" "o"
                WHERE "o"."CustomerID" = "c"."CustomerID"
                ORDER BY "c"."CustomerID" NULLS FIRST
                LIMIT 5
            ) AS "o0"
            INNER JOIN "Orders" "o1" ON "c"."CustomerID" = "o1"."CustomerID"
            WHERE "c"."CustomerID" LIKE 'F%'
            ORDER BY "c"."CustomerID" NULLS FIRST, "o0"."OrderID" NULLS FIRST
            """);

        Assert.Equal(35, second.Count);
        Assert.Equal(7, System.Linq.Enumerable.Count(System.Linq.Enumerable.Where(second, r => r.Item3 == 1)));
    }

    [Fact]
    public void Limit_after_constant_order_keeps_scan_order()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE O(ID INT PRIMARY KEY, K VARCHAR(8))");
        for (int i = 1; i <= 7; i++) Execute(connection, $"INSERT INTO O VALUES ({i}, 'F1')");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT ID FROM O ORDER BY 'x' NULLS FIRST LIMIT 5";
        List<int> ids = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetInt32(0));
        Assert.Equal([1, 2, 3, 4, 5], ids);
    }

    [Fact]
    public void Correlated_limit_with_constant_order_keeps_scan_order()
    {
        using H2Connection connection = CreateConnection();
        Execute(connection, "CREATE TABLE C(ID VARCHAR(8) PRIMARY KEY)");
        Execute(connection, "CREATE TABLE O(ID INT PRIMARY KEY, CID VARCHAR(8))");
        Execute(connection, "INSERT INTO C VALUES ('F1')");
        for (int i = 1; i <= 7; i++) Execute(connection, $"INSERT INTO O VALUES ({i}, 'F1')");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.ID
            FROM C c CROSS JOIN LATERAL (
                SELECT o.ID FROM O o WHERE o.CID = c.ID
                ORDER BY c.ID NULLS FIRST LIMIT 5
            ) n
            WHERE c.ID LIKE 'F%'
            """;
        List<int> ids = [];
        using (DbDataReader reader = command.ExecuteReader())
        {
            while (reader.Read()) ids.Add(reader.GetInt32(0));
        }

        List<int> again = [];
        using (DbDataReader reader = command.ExecuteReader())
        {
            while ( reader.Read()) again.Add(reader.GetInt32(0));
        }

        Assert.Equal(ids, again);
    }

    private static H2Connection CreateConnection()
    {
        H2Connection connection = new(
            $"Data Source=split_helper_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();
        return connection;
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<(string, int)> ReadPairs(H2Connection connection, string sql)
    {
        List<(string, int)> rows = [];
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add((reader.GetString(0), reader.GetInt32(1)));
        return rows;
    }

    private static List<(int, string, int)> ReadTriples(H2Connection connection, string sql)
    {
        List<(int, string, int)> rows = [];
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add((reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2)));
        return rows;
    }
}
