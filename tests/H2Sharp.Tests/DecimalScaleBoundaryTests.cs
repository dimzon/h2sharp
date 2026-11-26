/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * CLR decimal is a subset of H2 NUMERIC. The typed getter rounds excess scale; GetValue
 * uses the declared column type and returns text for a NUMERIC wider than decimal.
 */
using System;
using System.Data.Common;
using H2Sharp.Data;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class DecimalScaleBoundaryTests
{
    private const string Sql =
        "SELECT CAST(10250 AS DECIMAL(18,2)) / CAST(11250 AS DECIMAL(18,2))";

    [Fact]
    public void DecimalDivisionIsRoundedByTheTypedGetter()
    {
        using H2Connection connection = NewConnection();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = Sql;
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());

        decimal value = reader.GetDecimal(0);
        Assert.InRange(value, 0.9110m, 0.9112m);
        Assert.Equal(28, decimal.GetBits(value)[3] >> 16);
    }

    [Fact]
    public void WideNumericIsReadAsTextByGetValue()
    {
        using H2Connection connection = NewConnection();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = Sql;
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());

        Assert.Equal(typeof(string), reader.GetFieldType(0));
        Assert.Equal("0.911111111111111111111111111111111111", reader.GetValue(0));
    }

    [Fact]
    public void TheDecisionComesFromTheTypeNotTheValue()
    {
        using H2Connection connection = NewConnection();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(1 AS DECIMAL(40,36))";
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());

        Assert.Equal(typeof(string), reader.GetFieldType(0));
        Assert.Equal("1.000000000000000000000000000000000000", reader.GetValue(0));
        Assert.Equal(1m, reader.GetDecimal(0));
    }

    [Trait("SelectiveOracle", "true")]
    [SelectiveJavaOracleFact]
    public void ReferenceReturnsTheUnnarrowedBigDecimal()
    {
        const string body = """
            try (java.sql.Connection c = java.sql.DriverManager.getConnection("jdbc:h2:mem:decimal_scale");
                 java.sql.Statement s = c.createStatement();
                 java.sql.ResultSet rs = s.executeQuery(
                     "SELECT CAST(10250 AS DECIMAL(18,2)) / CAST(11250 AS DECIMAL(18,2))")) {
                rs.next();
                java.math.BigDecimal d = rs.getBigDecimal(1);
                System.out.println("=" + d.toPlainString() + "|" + d.scale());
            }
            """;

        Assert.Equal(new[] { "=0.911111111111111111111111111111111111|36" }, OracleRunner.Run([], body));
    }

    private static H2Connection NewConnection()
    {
        H2Connection connection = new(
            "Data Source=decimal_scale_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        return connection;
    }
}
