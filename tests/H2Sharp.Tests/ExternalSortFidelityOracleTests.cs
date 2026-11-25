/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using H2Sharp.Data;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class ExternalSortFidelityOracleTests
{
    private const string Setup = """
        CREATE TABLE TEST(V VARCHAR_IGNORECASE);
        INSERT INTO TEST VALUES ('abc'), ('ABC'), ('Abc'), ('abc'), ('z'), (NULL);
        SET MAX_MEMORY_ROWS 2;
        """;

    private static readonly string[] Queries =
    [
        "SELECT V FROM TEST ORDER BY V",
        "SELECT V FROM TEST ORDER BY V DESC NULLS LAST",
        "SELECT V FROM TEST ORDER BY ROW(V)",
        "SELECT V FROM TEST ORDER BY ARRAY[V]",
        "SELECT V FROM TEST ORDER BY COALESCE(V, V)",
        "SELECT V FROM COPIED",
    ];

    [Fact]
    public void SpilledSortPreservesComparisonEquivalentRepresentations()
    {
        List<string> lines = RunPort();
        string[] expected = ["<NULL>", "ABC", "Abc", "abc", "abc", "z"];
        for (int q = 0; q < Queries.Length; q++)
        {
            List<string> actual = [];
            foreach (string line in lines)
            {
                if (line.StartsWith("=" + q + ":", StringComparison.Ordinal))
                {
                    actual.Add(line[("=" + q + ":").Length..]);
                }
            }

            actual.Sort(StringComparer.Ordinal);
            Assert.Equal(expected, actual);
        }

        Assert.Contains("=D:3", lines);
        Assert.Contains("=DO:3", lines);
    }

    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void SpilledSortFidelityMatchesAuditedUpstream()
    {
        string path = NewPath();
        try
        {
            List<string> java = OracleRunner.Run(
                [path, .. Queries],
                """
                java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:file:" + inputs[0]);
                java.sql.Statement stat = conn.createStatement();
                stat.execute("CREATE TABLE TEST(V VARCHAR_IGNORECASE)");
                stat.execute("INSERT INTO TEST VALUES ('abc'), ('ABC'), ('Abc'), ('abc'), ('z'), (NULL)");
                stat.execute("SET MAX_MEMORY_ROWS 2");
                for (int q = 1; q <= 5; q++) {
                  stat.executeQuery(inputs[q]).close();
                }
                stat.execute("CREATE TABLE COPIED AS SELECT V FROM TEST ORDER BY ROW(V)");
                for (int q = 1; q < inputs.length; q++) {
                  java.util.List<String> values = new java.util.ArrayList<>();
                  try (java.sql.ResultSet rs = stat.executeQuery(inputs[q])) {
                    while (rs.next()) {
                      String value = rs.getString(1);
                      values.add(value == null ? "<NULL>" : value);
                    }
                  }
                  values.sort(java.util.Comparator.naturalOrder());
                  for (String value : values) {
                    System.out.println("=" + (q - 1) + ":" + value);
                  }
                }
                try (java.sql.ResultSet rs = stat.executeQuery("SELECT DISTINCT V FROM TEST ORDER BY V")) {
                  int count = 0;
                  while (rs.next()) count++;
                  System.out.println("=D:" + count);
                }
                try (java.sql.ResultSet rs = stat.executeQuery("SELECT DISTINCT ON(V) V FROM TEST ORDER BY V")) {
                  int count = 0;
                  while (rs.next()) count++;
                  System.out.println("=DO:" + count);
                }
                conn.close();
                """,
                extraJavaArgs: ["-Duser.language=en"]);

            Assert.Equal(java, RunPort());
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private static List<string> RunPort()
    {
        string path = NewPath();
        try
        {
            using H2Connection connection = Open(path);
            Execute(connection, Setup);
            for (int q = 0; q < 5; q++)
            {
                _ = ReadValues(connection, Queries[q]);
            }

            Execute(connection, "CREATE TABLE COPIED AS SELECT V FROM TEST ORDER BY ROW(V)");
            List<string> lines = [];
            for (int q = 0; q < Queries.Length; q++)
            {
                List<string> values = ReadValues(connection, Queries[q]);
                values.Sort(StringComparer.Ordinal);
                foreach (string value in values)
                {
                    lines.Add("=" + q + ":" + value);
                }
            }

            lines.Add("=D:" + ReadValues(connection, "SELECT DISTINCT V FROM TEST ORDER BY V").Count);
            lines.Add("=DO:" + ReadValues(connection, "SELECT DISTINCT ON(V) V FROM TEST ORDER BY V").Count);
            return lines;
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private static List<string> ReadValues(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using DbDataReader reader = command.ExecuteReader();
        List<string> values = [];
        while (reader.Read())
        {
            values.Add(reader.IsDBNull(0) ? "<NULL>" : reader.GetString(0));
        }

        return values;
    }

    private static void Execute(H2Connection connection, string sql)
    {
        foreach (string statement in sql.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            using DbCommand command = connection.CreateCommand();
            command.CommandText = statement;
            _ = command.ExecuteNonQuery();
        }
    }

    private static H2Connection Open(string path)
    {
        H2Connection connection = new("Data Source=" + path + ";Storage=File");
        connection.Open();
        return connection;
    }

    private static string NewPath()
    {
        string directory = Path.Combine(Path.GetTempPath(), "h2sharp-sort-fidelity", Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        return Path.Combine(directory, "test").Replace('\\', '/');
    }

    private static void DeleteDatabase(string path)
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
