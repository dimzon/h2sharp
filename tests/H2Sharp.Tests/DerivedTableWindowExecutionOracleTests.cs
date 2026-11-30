/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * A derived window query looked up by its partition key. The outer equality is pushed into
 * the derived query as an index condition; the window still has to produce complete
 * partitions, and missing keys must remain outer rows.
 */
using System;
using System.Collections.Generic;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class DerivedTableWindowExecutionOracleTests
{
    private const string Query =
        """
        SELECT K.ID, W.V, W.RN
        FROM KEYS K
        LEFT JOIN (
            SELECT S.ID, S.V, S.RN
            FROM (
                SELECT O.ID AS ID, D.V,
                       ROW_NUMBER() OVER (PARTITION BY O.ID ORDER BY O.ID NULLS FIRST) AS RN
                FROM DETAILS D
                CROSS JOIN KEYS O
                WHERE D.K = ?
            ) S
            WHERE S.RN <= 1
        ) W ON K.ID = W.ID
        ORDER BY K.ID
        """;

    private static readonly string[] Setup =
    [
        "CREATE TABLE KEYS(ID INT PRIMARY KEY)",
        "CREATE TABLE DETAILS(K INT, V INT)",
        "INSERT INTO KEYS VALUES (1), (2), (3), (4), (5)",
        "INSERT INTO DETAILS VALUES (1, 10), (1, 20), (2, 30), (3, 40), (3, 50), (4, 60)",
    ];

    [JavaOracleFact]
    public void PartitionKeyLookupMatchesTheReferenceAcrossBindings()
    {
        List<string> port = RunPort();
        List<string> java = OracleRunner.Run(
            ["1", "2", "9"],
            """
            try (java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:derived_window_execution");
                 java.sql.Statement stat = conn.createStatement()) {
              stat.execute("CREATE TABLE KEYS(ID INT PRIMARY KEY)");
              stat.execute("CREATE TABLE DETAILS(K INT, V INT)");
              stat.execute("INSERT INTO KEYS VALUES (1), (2), (3), (4), (5)");
              stat.execute("INSERT INTO DETAILS VALUES (1, 10), (1, 20), (2, 30), (3, 40), (3, 50), (4, 60)");
              String querySql = "SELECT K.ID, W.V, W.RN "
                  + "FROM KEYS K LEFT JOIN (SELECT S.ID, S.V, S.RN FROM ("
                  + "SELECT O.ID AS ID, D.V, ROW_NUMBER() OVER (PARTITION BY O.ID "
                  + "ORDER BY O.ID NULLS FIRST) AS RN FROM DETAILS D CROSS JOIN KEYS O "
                  + "WHERE D.K = ?) S WHERE S.RN <= 1) W ON K.ID = W.ID ORDER BY K.ID";
              try (java.sql.PreparedStatement query = conn.prepareStatement(querySql)) {
                for (String input : inputs) {
                  query.setInt(1, Integer.parseInt(input));
                  String prefix = "=" + input + ":";
                  try (java.sql.ResultSet rows = query.executeQuery()) {
                    while (rows.next()) {
                      StringBuilder line = new StringBuilder(prefix + "R:");
                      for (int c = 1; c <= rows.getMetaData().getColumnCount(); c++) {
                        if (c > 1) line.append('|');
                        String value = rows.getString(c);
                        line.append(rows.wasNull() ? "NULL" : value);
                      }
                      System.out.println(line);
                    }
                    System.out.println(prefix + "Q");
                  } catch (java.sql.SQLException error) {
                    System.out.println(prefix + "E:" + error.getErrorCode());
                  }
                }
              }
            }
            """,
            extraJavaArgs: ["-Duser.language=en"]);

        Assert.Equal(java, port);
        Assert.Equal(
            [
                "=1:R:1|10|1", "=1:R:2|10|1", "=1:R:3|10|1",
                "=1:R:4|10|1", "=1:R:5|10|1", "=1:Q",
                "=2:R:1|30|1", "=2:R:2|30|1", "=2:R:3|30|1",
                "=2:R:4|30|1", "=2:R:5|30|1", "=2:Q",
            ],
            port.Where(static line => line.StartsWith("=1:", StringComparison.Ordinal)
                || line.StartsWith("=2:", StringComparison.Ordinal)).ToList());
        Assert.Equal(["=9:R:1|NULL|NULL", "=9:R:2|NULL|NULL", "=9:R:3|NULL|NULL",
            "=9:R:4|NULL|NULL", "=9:R:5|NULL|NULL", "=9:Q"],
            port.Where(static line => line.StartsWith("=9:", StringComparison.Ordinal)).ToList());
    }

    private static List<string> RunPort()
    {
        using H2Sharp.Data.H2Connection connection = new(
            "Data Source=derived_window_execution_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        foreach (string sql in Setup)
        {
            using H2Sharp.Data.H2Command command = new(sql, connection);
            command.ExecuteNonQuery();
        }

        using H2Sharp.Data.H2Command query = new(Query, connection);
        System.Data.Common.DbParameter parameter = query.CreateParameter();
        query.Parameters.Add(parameter);
        List<string> lines = [];
        foreach (int binding in new[] { 1, 2, 9 })
        {
            parameter.Value = binding;
            string prefix = "=" + binding + ':';
            try
            {
                using System.Data.Common.DbDataReader rows = query.ExecuteReader();
                while (rows.Read())
                {
                    List<string> cells = [];
                    for (int c = 0; c < rows.FieldCount; c++)
                    {
                        cells.Add(rows.IsDBNull(c) ? "NULL" : rows.GetString(c));
                    }

                    lines.Add(prefix + "R:" + string.Join('|', cells));
                }

                lines.Add(prefix + "Q");
            }
            catch (H2SharpException error)
            {
                lines.Add(prefix + "E:" + error.H2ErrorCode.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return lines;
    }
}
