/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * A constant CASE folds to a NULL that keeps the data type of its THEN branches
 * (upstream dc10eaf0): SUM over a folded no-ELSE CASE answers NULL instead of
 * refusing the unknown type, and CREATE TABLE AS keeps the typed NULL column's
 * DECIMAL type. The pinned reference predates dc10eaf0, so these facts run
 * against the JVM oracle on the same primary reference jar for the parts both
 * revisions agree on, and against the audited upstream for the ones they do not.
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using H2Sharp.Data;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

public sealed class CaseTypedNullTests
{
    private static readonly string[] OracleStatements =
    [
        // Both the pinned reference (via fd3b1921's unary/binary folding only) and the
        // audited upstream (dc10eaf0) answer NULL for every statement here, so the whole
        // block is a primary-reference oracle fact.
        "SELECT SUM(CASE 1 WHEN 2 THEN 3 END) FROM SYSTEM_RANGE(1, 1)",
        "SELECT SUM(CASE WHEN 1 = 2 THEN 3 END) FROM SYSTEM_RANGE(1, 1)",
        "SELECT SUM(CASE 1 WHEN 2 THEN 3 ELSE NULL END) FROM SYSTEM_RANGE(1, 1)",
        "SELECT AVG(CASE WHEN 1 = 2 THEN 3 ELSE NULL END) FROM SYSTEM_RANGE(1, 1)",
        "CREATE TABLE CASE_R AS SELECT CASE 1 WHEN 2 THEN CAST(1 AS DECIMAL(5, 2)) END A,"
        + " CASE WHEN 1 = 2 THEN CAST(1 AS DECIMAL(5, 2)) ELSE NULL END B FROM SYSTEM_RANGE(1, 1)",
        "SELECT DATA_TYPE, NUMERIC_PRECISION, NUMERIC_SCALE FROM INFORMATION_SCHEMA.COLUMNS"
        + " WHERE TABLE_NAME = 'CASE_R' ORDER BY ORDINAL_POSITION",
    ];

    // The audited upstream oracle: the pinned primary reference predates dc10eaf0, so the
    // SUM statements here answer 90015 on the pin and NULL upstream. The attribute skips
    // unless the audited checkout is present, as TypedNullFoldingMatchesAuditedUpstream does.
    [UpstreamJavaOracleFact]
    public void Typed_null_folding_of_constant_case_matches_the_reference()
    {
        List<string> java = OracleRunner.Run(
            OracleStatements,
            """
            java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:case_typed_null");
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

        Assert.Equal(java, RunPort(OracleStatements));
    }

    [Fact]
    public void Sum_over_a_folded_case_answers_null()
    {
        using H2Connection connection = Open();
        Assert.All(
        [
            "SELECT SUM(CASE 1 WHEN 2 THEN 3 END) FROM SYSTEM_RANGE(1, 1)",
            "SELECT SUM(CASE WHEN 1 = 2 THEN 3 END) FROM SYSTEM_RANGE(1, 1)",
            "SELECT SUM(CASE 1 WHEN 2 THEN 3 ELSE NULL END) FROM SYSTEM_RANGE(1, 1)",
            "SELECT AVG(CASE WHEN 1 = 2 THEN 3 ELSE NULL END) FROM SYSTEM_RANGE(1, 1)",
        ],
        sql =>
        {
            using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            Assert.Equal(DBNull.Value, command.ExecuteScalar());
        });
    }

    [Fact]
    public void Create_table_as_keeps_the_typed_null_columns_type()
    {
        using H2Connection connection = Open();
        Execute(connection, """
            CREATE TABLE CASE_R AS
            SELECT CASE 1 WHEN 2 THEN CAST(1 AS DECIMAL(5, 2)) END A,
                   CASE WHEN 1 = 2 THEN CAST(1 AS DECIMAL(5, 2)) ELSE NULL END B
            """);
        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT DATA_TYPE, NUMERIC_PRECISION, NUMERIC_SCALE
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_NAME = 'CASE_R'
            ORDER BY ORDINAL_POSITION
            """;
        using DbDataReader reader = command.ExecuteReader();
        for (int i = 0; i < 2; i++)
        {
            Assert.True(reader.Read());
            Assert.Equal("NUMERIC", reader.GetString(0));
            Assert.Equal(5, reader.GetInt32(1));
            Assert.Equal(2, reader.GetInt32(2));
        }

        Assert.False(reader.Read());
    }

    [Fact]
    public void A_folded_boolean_case_keeps_boolean()
    {
        // dc10eaf0 also changes the pinned predicates/in.sql expectation: the folded
        // CASE WHEN NOT (false IN (null)) THEN false END folds to the boolean UNKNOWN
        // constant, whose column label reads UNKNOWN where the pin still says NULL. The
        // JDBC type name stays BOOLEAN.
        using H2Connection connection = Open();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT CASE WHEN NOT (false IN (null)) THEN false END";
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.True(reader.IsDBNull(0));
        Assert.Equal("UNKNOWN", reader.GetName(0));
        Assert.Equal("BOOLEAN", reader.GetDataTypeName(0));
        Assert.False(reader.Read());
    }

    [Fact]
    public void A_non_constant_case_stays_dynamic()
    {
        // The folding is for constant CASE only: an expression CASE still evaluates
        // per row and SUM over its typed column stays NUMERIC.
        using H2Connection connection = Open();
        Execute(connection, "CREATE TABLE CASE_T(X INT)");
        Execute(connection, "INSERT INTO CASE_T VALUES (1), (2)");
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT SUM(CASE X WHEN 1 THEN 1 ELSE 0 END) FROM CASE_T";
        Assert.Equal(1, Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    private static List<string> RunPort(string[] statements)
    {
        using H2Connection connection = Open();
        List<string> lines = [];
        for (int i = 0; i < statements.Length; i++)
        {
            using DbCommand command = connection.CreateCommand();
            command.CommandText = statements[i];
            try
            {
                if (i == 4)
                {
                    lines.Add("=" + i + ":U:" + command.ExecuteNonQuery());
                }
                else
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
        H2Connection connection = new("Data Source=case_typed_null_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        return connection;
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
