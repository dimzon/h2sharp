/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * NextResult is a lazy cursor over the remaining statements. A head index must preserve
 * ordering, update counts and the rule that unread statements never execute.
 */
using System;
using System.Data.Common;
using System.Text;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class H2NextResultQueueTests
{
    [Fact]
    public void ManyResultSetsAdvanceInOrder()
    {
        const int Count = 2_000;
        using H2Connection connection = Open();
        StringBuilder sql = new();
        for (int i = 0; i < Count; i++)
        {
            if (i > 0)
            {
                _ = sql.Append(';');
            }

            _ = sql.Append("SELECT ").Append(i);
        }

        using H2Command command = new(sql.ToString(), connection);
        using DbDataReader reader = command.ExecuteReader();
        for (int i = 0; i < Count; i++)
        {
            if (i > 0)
            {
                Assert.True(reader.NextResult());
            }

            Assert.True(reader.Read());
            Assert.Equal(i, reader.GetInt32(0));
            Assert.False(reader.Read());
        }

        Assert.False(reader.NextResult());
    }

    [Fact]
    public void UpdatesBetweenResultsStayLazyAndCountsStayCumulative()
    {
        using H2Connection connection = Open();
        Execute(connection, "CREATE TABLE T(ID INT)");
        using H2Command command = new(
            "SELECT 1; INSERT INTO T VALUES(1); SELECT 2; INSERT INTO T VALUES(2); SELECT 3",
            connection);
        using DbDataReader reader = command.ExecuteReader();

        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal(0, Scalar(connection, "SELECT COUNT(*) FROM T"));

        Assert.True(reader.NextResult());
        Assert.True(reader.Read());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.Equal(1, Scalar(connection, "SELECT COUNT(*) FROM T"));
        Assert.Equal(-1, reader.RecordsAffected);

        Assert.True(reader.NextResult());
        Assert.True(reader.Read());
        Assert.Equal(3, reader.GetInt32(0));
        Assert.Equal(2, Scalar(connection, "SELECT COUNT(*) FROM T"));
        Assert.Equal(-1, reader.RecordsAffected);
        Assert.False(reader.NextResult());
    }

    [Fact]
    public void ClosingEarlyDoesNotExecuteRemainingStatements()
    {
        using H2Connection connection = Open();
        Execute(connection, "CREATE TABLE T(ID INT)");
        using H2Command command = new("SELECT 1; INSERT INTO T VALUES(1); SELECT 2", connection);
        using (DbDataReader reader = command.ExecuteReader())
        {
            Assert.True(reader.Read());
            Assert.Equal(1, reader.GetInt32(0));
        }

        Assert.Equal(0, Scalar(connection, "SELECT COUNT(*) FROM T"));
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using H2Command command = new(sql, connection);
        _ = command.ExecuteNonQuery();
    }

    private static int Scalar(H2Connection connection, string sql)
    {
        using H2Command command = new(sql, connection);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static H2Connection Open()
    {
        H2Connection connection = new("Data Source=next_result_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        return connection;
    }
}
