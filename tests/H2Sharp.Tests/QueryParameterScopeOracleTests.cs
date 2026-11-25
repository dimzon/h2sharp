/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using H2Sharp;
using H2Sharp.Command;
using H2Sharp.Engine;
using H2Sharp.Expressions;
using H2Sharp.Result;
using H2Sharp.Tests.Oracle;
using H2Sharp.Values;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class QueryParameterScopeOracleTests
{
    private static readonly QueryCase[] Cases =
    [
        new("(SELECT ID FROM T_UNION_FETCH ORDER BY ID FETCH FIRST ? ROWS ONLY) UNION (SELECT ID FROM T_UNION_FETCH WHERE ID < 0)", "count", [1, 3, 5]),
        new("(SELECT ID FROM T_UNION_FETCH WHERE ID < 0) UNION (SELECT ID FROM T_UNION_FETCH ORDER BY ID FETCH FIRST ? ROWS ONLY)", "count", [1, 3]),
        new("(SELECT ID FROM T_UNION_FETCH ORDER BY ID OFFSET ? ROWS) UNION (SELECT ID FROM T_UNION_FETCH WHERE ID < 0)", "count", [1, 3]),
        new("(SELECT ID FROM T_UNION_FETCH ORDER BY ID * ? FETCH FIRST 1 ROW ONLY) UNION (SELECT ID FROM T_UNION_FETCH WHERE ID < 0)", "value", [1, -1]),
        new("SELECT ID FROM T_UNION_FETCH WHERE ID IN ((SELECT ID FROM T_UNION_FETCH ORDER BY ID FETCH FIRST ? ROWS ONLY) UNION (SELECT ID FROM T_UNION_FETCH WHERE ID < 0))", "count", [1, 3]),
        new("(SELECT ID FROM T_UNION_FETCH WHERE ID <= ?) UNION (SELECT ID FROM T_UNION_FETCH WHERE ID < 0)", "count", [1, 3]),
        new("SELECT ID FROM T_UNION_FETCH ORDER BY ID FETCH FIRST ? ROWS ONLY", "count", [1, 3]),
    ];

    [Fact]
    public void ParenthesizedQueryTermParametersInvalidateReusedResults()
    {
        Assert.Equal(
            ["=1", "=3", "=5", "=1", "=3", "=4", "=2", "=1", "=5", "=1", "=3", "=1", "=3", "=1", "=3"],
            RunPort());
    }

    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void ParenthesizedQueryTermParametersMatchAuditedUpstream()
    {
        List<string> inputs = [];
        foreach (QueryCase testCase in Cases)
        {
            inputs.Add(testCase.Sql + "\t" + testCase.Mode + "\t" + string.Join(",", testCase.Bindings));
        }

        List<string> java = OracleRunner.Run(
            inputs,
            """
            java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:query_parameter_scope");
            java.sql.Statement stat = conn.createStatement();
            stat.execute("SET OPTIMIZE_REUSE_RESULTS TRUE");
            stat.execute("CREATE TABLE T_UNION_FETCH(ID INT PRIMARY KEY)");
            stat.execute("INSERT INTO T_UNION_FETCH SELECT X FROM SYSTEM_RANGE(1, 5)");
            for (String input : inputs) {
              String[] parts = input.split("\t", 3);
              String[] binds = parts[2].split(",");
              java.sql.PreparedStatement ps = conn.prepareStatement(parts[0]);
              for (String bind : binds) {
                ps.setInt(1, Integer.parseInt(bind));
                try (java.sql.ResultSet rs = ps.executeQuery()) {
                  if (parts[1].equals("count")) {
                    int count = 0;
                    while (rs.next()) {
                      count++;
                    }
                    System.out.println("=" + count);
                  } else {
                    rs.next();
                    System.out.println("=" + rs.getInt(1));
                  }
                }
              }
              ps.close();
            }
            conn.close();
            """,
            extraJavaArgs: ["-Duser.language=en"]);

        Assert.Equal(java, RunPort());
    }

    private static List<string> RunPort()
    {
        SessionLocal session = new(
            new Database(ConnectionInfo.Memory("query_parameter_scope_" + Guid.NewGuid().ToString("N"))), "sa")
        {
            CastDataProvider = new TestCastDataProvider(),
            CompareMode = CompareMode.GetInstance(null, 0),
        };
        _ = session.PrepareCommand("SET OPTIMIZE_REUSE_RESULTS TRUE").ExecuteUpdate(false);
        _ = session.PrepareCommand("CREATE TABLE T_UNION_FETCH(ID INT PRIMARY KEY)").ExecuteUpdate(false);
        _ = session.PrepareCommand("INSERT INTO T_UNION_FETCH SELECT X FROM SYSTEM_RANGE(1, 5)").ExecuteUpdate(false);

        List<string> lines = [];
        foreach (QueryCase testCase in Cases)
        {
            CommandContainer command = Assert.IsType<CommandContainer>(session.PrepareCommand(testCase.Sql));
            List<ParameterInterface> parameters = command.GetParameters();
            foreach (int binding in testCase.Bindings)
            {
                Assert.Single(parameters);
                parameters[0].SetValue(ValueInteger.Get(binding), false);
                using ResultInterface result = command.Query(-1);
                if (testCase.Mode == "count")
                {
                    int count = 0;
                    while (result.Next())
                    {
                        count++;
                    }

                    lines.Add("=" + count.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    Assert.True(result.Next());
                    lines.Add("=" + result.CurrentRow()[0]!.GetString());
                    Assert.False(result.Next());
                }
            }
        }

        return lines;
    }

    private sealed record QueryCase(string Sql, string Mode, int[] Bindings);
}
