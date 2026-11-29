/*
 * A data-change delta table is a query, but the INSERT inside it is still a statement:
 * a constraint that fails after the row was written must not leave that row behind.
 */
using System;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class DataChangeDeltaTableAtomicityTests
{
    [Fact]
    public void Failed_insert_inside_FINAL_TABLE_is_rolled_back()
    {
        using H2Connection connection = new(
            $"Data Source=delta_atomic_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();

        Execute(connection, "CREATE TABLE P(ID INT PRIMARY KEY)");
        Execute(connection, "CREATE TABLE C(ID INT PRIMARY KEY, P_ID INT, "
            + "CONSTRAINT C_P_FK FOREIGN KEY(P_ID) REFERENCES P(ID))");
        Execute(connection, "INSERT INTO P VALUES (1)");

        Assert.ThrowsAny<Exception>(() => Execute(
            connection, "SELECT ID FROM FINAL TABLE (INSERT INTO C VALUES (2, 999))"));

        using DbCommand count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM C";
        Assert.Equal(0L, count.ExecuteScalar());
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
