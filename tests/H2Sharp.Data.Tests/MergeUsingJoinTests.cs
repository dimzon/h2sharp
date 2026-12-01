/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * MERGE INTO ... USING <joined source> ON ...
 * The reference H2 2.5 rejects this shape with an internal ArrayIndexOutOfBoundsException;
 * the port keeps the source as a normal table-filter chain and must answer the statement.
 */
using System;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class MergeUsingJoinTests
{
    [Fact]
    public void MergeUsingAcceptsAJoinedSource()
    {
        using H2Connection connection = NewConnection();
        connection.Open();
        Execute(connection, "CREATE TABLE T(ID INT, A INT)");
        Execute(connection, "CREATE TABLE S(ID INT, B INT)");
        Execute(connection, "CREATE TABLE S2(ID INT, C INT)");
        Execute(connection, "INSERT INTO T VALUES (1, 0)");
        Execute(connection, "INSERT INTO S VALUES (1, 10)");
        Execute(connection, "INSERT INTO S2 VALUES (1, 5)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            MERGE INTO T a
            USING S b INNER JOIN S2 c ON b.ID = c.ID
            ON a.ID = b.ID
            WHEN MATCHED THEN UPDATE SET A = b.B + c.C
            """;
        Assert.Equal(1, command.ExecuteNonQuery());

        command.CommandText = "SELECT A FROM T";
        Assert.Equal(15, Convert.ToInt32(command.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void OnConditionReadsTheJoinedSource()
    {
        using H2Connection connection = NewConnection();
        connection.Open();
        Seed(connection);
        Execute(connection, "INSERT INTO T VALUES (1, 0), (2, 1)");

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            MERGE INTO T a
            USING S b INNER JOIN S2 c ON b.ID = c.ID
            ON a.ID = b.ID AND b.B = 10
            WHEN MATCHED THEN UPDATE SET A = b.B + c.C
            """;
        Assert.Equal(1, command.ExecuteNonQuery());

        command.CommandText = "SELECT A FROM T ORDER BY ID";
        Assert.Equal(15, Convert.ToInt32(command.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void NotMatchedInsertReadsTheJoinedSource()
    {
        using H2Connection connection = NewConnection();
        connection.Open();
        Seed(connection);

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            MERGE INTO T a
            USING S b INNER JOIN S2 c ON b.ID = c.ID
            ON a.ID = b.ID
            WHEN NOT MATCHED THEN INSERT (ID, A) VALUES (b.ID, b.B + c.C)
            """;
        Assert.Equal(1, command.ExecuteNonQuery());

        command.CommandText = "SELECT A FROM T WHERE ID = 1";
        Assert.Equal(15, Convert.ToInt32(command.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void Seed(H2Connection connection)
    {
        Execute(connection, "CREATE TABLE T(ID INT, A INT)");
        Execute(connection, "CREATE TABLE S(ID INT, B INT)");
        Execute(connection, "CREATE TABLE S2(ID INT, C INT)");
        Execute(connection, "INSERT INTO S VALUES (1, 10)");
        Execute(connection, "INSERT INTO S2 VALUES (1, 5)");
    }

    private static H2Connection NewConnection()
        => new($"Data Source=merge_using_join_{Guid.NewGuid():N};Storage=Memory");

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery();
    }
}
