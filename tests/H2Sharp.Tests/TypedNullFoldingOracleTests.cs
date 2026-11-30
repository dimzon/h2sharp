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
public sealed class TypedNullFoldingOracleTests
{
    private static readonly string[] Statements =
    [
        "SELECT SUM(-CAST(NULL AS DECIMAL(12, 2))) FROM SYSTEM_RANGE(1, 1)",
        "SELECT SUM(CAST(NULL AS DECIMAL(12, 2)) + CAST(NULL AS DECIMAL(12, 2))) FROM SYSTEM_RANGE(1, 1)",
        "SELECT SUM(CASE WHEN FALSE THEN CAST(1 AS DECIMAL(12, 2)) ELSE CAST(NULL AS DECIMAL(12, 2)) END) FROM SYSTEM_RANGE(1, 1)",
        "SELECT SUM(CASE 2 WHEN 1 THEN CAST(1 AS DECIMAL(12, 2)) END) FROM SYSTEM_RANGE(1, 1)",
        "SELECT SUM(CASE WHEN FALSE THEN CAST(1 AS DECIMAL(12, 2)) END) FROM SYSTEM_RANGE(1, 1)",
        "CREATE TABLE R AS SELECT -CAST(NULL AS DECIMAL(12, 2)) N FROM SYSTEM_RANGE(1, 1)",
        "SELECT DATA_TYPE, NUMERIC_PRECISION, NUMERIC_SCALE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'R'",
    ];

    [Fact]
    public void ConstantFoldingPreservesTypedNull()
    {
        using H2Connection connection = Open();
        for (int i = 0; i < 2; i++)
        {
            using DbCommand command = connection.CreateCommand();
            command.CommandText = Statements[i];
            Assert.Equal(DBNull.Value, command.ExecuteScalar());
        }

        using (DbCommand command = connection.CreateCommand())
        {
            command.CommandText = Statements[5];
            Assert.Equal(0, command.ExecuteNonQuery());
        }

        using DbCommand metadata = connection.CreateCommand();
        metadata.CommandText = Statements[6];
        using DbDataReader reader = metadata.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("NUMERIC", reader.GetString(0));
        Assert.Equal(12, reader.GetInt32(1));
        Assert.Equal(2, reader.GetInt32(2));
        Assert.False(reader.Read());
    }

    // dc10eaf0 (the CASE half is ported; see CaseTypedNullTests) also changes the pinned
    // predicates/in.sql expectation from NULL to UNKNOWN for a folded boolean CASE. The
    // pinned script's expectation travels with the pin bump, so the prefix run skips those
    // two statements; this test pins the port's answer itself.
    [Fact]
    public void ConstantCaseFoldingPreservesTypedNull()
    {
        using H2Connection connection = Open();
        using (DbCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE C AS
                SELECT CASE 1 WHEN 2 THEN CAST(1 AS DECIMAL(5, 2)) END A,
                       CASE WHEN FALSE THEN CAST(1 AS DECIMAL(5, 2)) ELSE NULL END B
                """;
            Assert.Equal(0, command.ExecuteNonQuery());
        }

        using DbCommand metadata = connection.CreateCommand();
        metadata.CommandText = """
            SELECT NUMERIC_PRECISION, NUMERIC_SCALE
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_NAME = 'C'
            ORDER BY ORDINAL_POSITION
            """;
        using DbDataReader reader = metadata.ExecuteReader();
        for (int i = 0; i < 2; i++)
        {
            Assert.True(reader.Read());
            Assert.Equal(5, reader.GetInt32(0));
            Assert.Equal(2, reader.GetInt32(1));
        }

        Assert.False(reader.Read());
    }

    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void TypedNullFoldingMatchesAuditedUpstream()
    {
        List<string> java = OracleRunner.Run(
            Statements,
            """
            java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:typed_null_folding");
            java.sql.Statement stat = conn.createStatement();
            for (int i = 0; i < inputs.length; i++) {
              try {
                if (!stat.execute(inputs[i])) {
                  System.out.println("=" + i + ":U:" + stat.getUpdateCount());
                  continue;
                }
                java.sql.ResultSet rs = stat.getResultSet();
                while (rs.next()) {
                  StringBuilder row = new StringBuilder("=" + i + ":R:");
                  for (int c = 1; c <= rs.getMetaData().getColumnCount(); c++) {
                    if (c > 1) row.append('|');
                    Object value = rs.getObject(c);
                    row.append(value == null ? "NULL" : value.toString());
                  }
                  System.out.println(row);
                }
              } catch (java.sql.SQLException e) {
                System.out.println("=" + i + ":E:" + e.getErrorCode());
              }
            }
            conn.close();
            """,
            extraJavaArgs: ["-Duser.language=en"]);

        Assert.Equal(java, RunPort());
    }

    private static List<string> RunPort()
    {
        using H2Connection connection = Open();
        List<string> lines = [];
        for (int i = 0; i < Statements.Length; i++)
        {
            using DbCommand command = connection.CreateCommand();
            command.CommandText = Statements[i];
            try
            {
                if (i < 5 || i == 6)
                {
                    using DbDataReader reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        List<string> cells = [];
                        for (int c = 0; c < reader.FieldCount; c++)
                        {
                            cells.Add(reader.IsDBNull(c)
                                ? "NULL"
                                : Convert.ToString(reader.GetValue(c), CultureInfo.InvariantCulture)!);
                        }

                        lines.Add("=" + i + ":R:" + string.Join('|', cells));
                    }
                }
                else
                {
                    lines.Add("=" + i + ":U:" + command.ExecuteNonQuery());
                }
            }
            catch (H2SharpException e)
            {
                lines.Add("=" + i + ":E:" + e.H2ErrorCode);
            }
        }

        return lines;
    }

    private static H2Connection Open()
    {
        H2Connection connection = new("Data Source=typed_null_folding_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        return connection;
    }
}
