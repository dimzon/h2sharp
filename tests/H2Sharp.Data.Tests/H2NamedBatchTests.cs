/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Named DbBatch commands with identical SQL may still have different collection orders.
 * Each set must be bound by its own command's names, not by the first command in the group.
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class H2NamedBatchTests
{
    [Fact]
    public void NamedBatchCommandsBindByEachCommandsNames()
    {
        using H2Connection connection = NewConnection();
        connection.Open();
        using (H2Command create = new("CREATE TABLE T(A INT, B INT)", connection))
        {
            create.ExecuteNonQuery();
        }

        using H2Batch batch = (H2Batch)connection.CreateBatch();
        DbBatchCommand first = batch.CreateBatchCommand();
        first.CommandText = "INSERT INTO T VALUES ($a, $b)";
        Add(first, "a", 1);
        Add(first, "b", 2);

        DbBatchCommand second = batch.CreateBatchCommand();
        second.CommandText = "INSERT INTO T VALUES ($a, $b)";
        Add(second, "b", 20);
        Add(second, "a", 10);

        Assert.Equal(2, batch.ExecuteNonQuery());
        Assert.Equal(["1|2", "10|20"], ReadRows(connection));

        ((H2Parameter)first.Parameters["a"]!).Value = 3;
        ((H2Parameter)first.Parameters["b"]!).Value = 4;
        ((H2Parameter)second.Parameters["b"]!).Value = 40;
        ((H2Parameter)second.Parameters["a"]!).Value = 30;

        Assert.Equal(2, batch.ExecuteNonQuery());
        Assert.Equal(["1|2", "3|4", "10|20", "30|40"], ReadRows(connection));
    }

    private static void Add(DbBatchCommand command, string name, int value)
    {
        H2Parameter parameter = new()
        {
            ParameterName = name,
            Value = value,
        };
        _ = command.Parameters.Add(parameter);
    }

    private static List<string> ReadRows(H2Connection connection)
    {
        using H2Command command = new("SELECT A, B FROM T ORDER BY A, B", connection);
        using DbDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0) + "|" + reader.GetInt32(1));
        }

        return rows;
    }

    private static H2Connection NewConnection()
        => new("Data Source=named_batch_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
}
