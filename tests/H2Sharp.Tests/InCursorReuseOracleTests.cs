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
public sealed class InCursorReuseOracleTests
{
    private static readonly string[] Queries =
    [
        "SELECT B FROM TEST WHERE A IN (1, 2) ORDER BY A, B LIMIT 1",
        "SELECT B FROM TEST WHERE A IN (SELECT X FROM SYSTEM_RANGE(1, 2)) ORDER BY A, B LIMIT 1",
    ];

    [Fact]
    public void ReexecutedInQueryStartsAFreshIndexCursor()
    {
        Assert.Equal(["=1", "=1", "=1", "=1"], RunPort());
    }

    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void ReexecutedInQueryMatchesAuditedUpstream()
    {
        List<string> java = OracleRunner.Run(
            Queries,
            """
            java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:in_cursor_reuse");
            java.sql.Statement stat = conn.createStatement();
            for (String sql : inputs) {
              stat.execute("CREATE TABLE TEST(A INT, B INT, PRIMARY KEY(A, B))");
              stat.execute("INSERT INTO TEST VALUES (1, 1), (1, 2)");
              java.sql.PreparedStatement ps = conn.prepareStatement(sql);
              java.sql.ResultSet first = ps.executeQuery();
              first.next();
              System.out.println("=" + first.getInt(1));
              first.close();
              stat.execute("DELETE FROM TEST WHERE B = 2");
              java.sql.ResultSet second = ps.executeQuery();
              second.next();
              System.out.println("=" + second.getInt(1));
              second.close();
              ps.close();
              stat.execute("DROP TABLE TEST");
            }
            conn.close();
            """,
            extraJavaArgs: ["-Duser.language=en"]);

        Assert.Equal(java, RunPort());
    }

    private static List<string> RunPort()
    {
        SessionLocal session = NewSession();
        List<string> lines = [];
        foreach (string sql in Queries)
        {
            _ = session.PrepareCommand("CREATE TABLE TEST(A INT, B INT, PRIMARY KEY(A, B))").ExecuteUpdate(false);
            _ = session.PrepareCommand("INSERT INTO TEST VALUES (1, 1), (1, 2)").ExecuteUpdate(false);
            CommandContainer command = Assert.IsType<CommandContainer>(session.PrepareCommand(sql));
            using (ResultInterface first = command.Query(-1))
            {
                Assert.True(first.Next());
                lines.Add("=" + first.CurrentRow()[0]!.GetString());
            }

            _ = session.PrepareCommand("DELETE FROM TEST WHERE B = 2").ExecuteUpdate(false);
            using ResultInterface second = command.Query(-1);
            Assert.True(second.Next());
            lines.Add("=" + second.CurrentRow()[0]!.GetString());
            _ = session.PrepareCommand("DROP TABLE TEST").ExecuteUpdate(false);
        }

        return lines;
    }

    private static SessionLocal NewSession()
    {
        return new SessionLocal(
            new Database(ConnectionInfo.Memory("in_cursor_reuse_" + Guid.NewGuid().ToString("N"))), "sa")
        {
            CastDataProvider = new TestCastDataProvider(),
            CompareMode = CompareMode.GetInstance(null, 0),
        };
    }
}
