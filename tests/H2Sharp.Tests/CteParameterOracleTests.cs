/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Collections.Generic;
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
public sealed class CteParameterOracleTests
{
    private static readonly string[] Queries =
    [
        "WITH X AS (SELECT N FROM TEST WHERE K = ?) SELECT (SELECT SUM(N) FROM X) S",
        "WITH X AS (SELECT N FROM TEST WHERE K = ?), Y AS (SELECT T.N FROM TEST T JOIN X ON T.N = X.N) SELECT SUM(N) S FROM Y",
        "WITH X AS (SELECT N FROM TEST WHERE K = ?) SELECT (SELECT SUM(N) FROM (SELECT N FROM X UNION ALL SELECT 0) U) S",
    ];

    [Fact]
    public void ParameterizedCteKeepsTheCurrentBinding()
    {
        Assert.Equal(["=1", "=7", "=1", "=1", "=7", "=1", "=1", "=7", "=1"], RunPort());
    }

    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void ParameterizedCteMatchesAuditedUpstream()
    {
        List<string> java = OracleRunner.Run(
            Queries,
            """
            java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:cte_parameter");
            java.sql.Statement stat = conn.createStatement();
            stat.execute("SET OPTIMIZE_REUSE_RESULTS TRUE");
            stat.execute("CREATE TABLE TEST(K VARCHAR, N INT)");
            stat.execute("INSERT INTO TEST VALUES ('a', 1), ('b', 7)");
            String[] bindings = { "a", "b", "a" };
            for (String sql : inputs) {
              java.sql.PreparedStatement ps = conn.prepareStatement(sql);
              for (String binding : bindings) {
                ps.setString(1, binding);
                try (java.sql.ResultSet rs = ps.executeQuery()) {
                  rs.next();
                  String value = rs.getString(1);
                  System.out.println("=" + (rs.wasNull() ? "-" : value));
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
            new Database(ConnectionInfo.Memory("cte_parameter_" + Guid.NewGuid().ToString("N"))), "sa")
        {
            CastDataProvider = new TestCastDataProvider(),
            CompareMode = CompareMode.GetInstance(null, 0),
        };
        _ = session.PrepareCommand("SET OPTIMIZE_REUSE_RESULTS TRUE").ExecuteUpdate(false);
        _ = session.PrepareCommand("CREATE TABLE TEST(K VARCHAR, N INT)").ExecuteUpdate(false);
        _ = session.PrepareCommand("INSERT INTO TEST VALUES ('a', 1), ('b', 7)").ExecuteUpdate(false);

        List<string> lines = [];
        foreach (string sql in Queries)
        {
            CommandContainer command = Assert.IsType<CommandContainer>(session.PrepareCommand(sql));
            List<ParameterInterface> parameters = command.GetParameters();
            Assert.Single(parameters);
            foreach (string binding in new[] { "a", "b", "a" })
            {
                parameters[0].SetValue(ValueVarchar.Get(binding), false);
                using ResultInterface result = command.Query(-1);
                Assert.True(result.Next());
                lines.Add("=" + (result.CurrentRow()[0] is null or ValueNull
                    ? "-"
                    : result.CurrentRow()[0]!.GetString()));
                Assert.False(result.Next());
            }
        }

        return lines;
    }
}
