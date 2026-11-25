/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using H2Sharp.Data;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class PredicateSubqueryParenthesesOracleTests
{
    private const string Sql = """
        SELECT F.ID_1, F.BOOL_VAR
        FROM (
          SELECT D.ID_1, D.BOOL_VAR
          FROM (
            SELECT L.ID_1,
                   EXISTS (
                     SELECT 1
                     FROM (SELECT X AS ID_1 FROM SYSTEM_RANGE(1, 4)) R
                     WHERE L.ID_1 = R.ID_1
                   ) AS BOOL_VAR
            FROM (SELECT X AS ID_1 FROM SYSTEM_RANGE(1, 5)) L
          ) D
        ) F
        WHERE NOT F.BOOL_VAR
        """;

    [Fact]
    public void ExistsPredicateInNestedDerivedTableConditionKeepsCorrelation()
    {
        using H2Connection connection = Open();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = Sql;
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(5, reader.GetInt32(0));
        Assert.False(reader.GetBoolean(1));
        Assert.False(reader.Read());
    }

    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void ExistsPredicateParenthesesMatchAuditedUpstream()
    {
        List<string> java = OracleRunner.Run(
            [Sql],
            """
            java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:exists_derived");
            java.sql.Statement stat = conn.createStatement();
            java.sql.ResultSet rs = stat.executeQuery(inputs[0]);
            while (rs.next()) {
              System.out.println("=" + rs.getInt(1) + "|" + rs.getBoolean(2));
            }
            conn.close();
            """,
            extraJavaArgs: ["-Duser.language=en"]);

        Assert.Equal(["=5|false"], java);
        Assert.Equal(["5|False"], RunPort());
    }

    private static List<string> RunPort()
    {
        using H2Connection connection = Open();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = Sql;
        using DbDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) + "|"
                + Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture));
        }

        return rows;
    }

    private static H2Connection Open()
    {
        H2Connection connection = new("Data Source=exists_derived_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        return connection;
    }
}
