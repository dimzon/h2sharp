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
public sealed class IndexParameterTypeOracleTests
{
    private static readonly string[] Queries =
    [
        "SELECT COUNT(*) FROM TEST WHERE V = ?",
        "SELECT COUNT(*) FROM TEST WHERE V IN (?)",
        "SELECT COUNT(*) FROM TEST WHERE V = ANY(?)",
        "SELECT COUNT(*) FROM TEST WHERE V >= ? AND V <= ?",
        "SELECT COUNT(*) FROM TEST WHERE (W, V) IN ((?, ?))",
    ];

    [Fact]
    public void RuntimeParameterTypeCannotUseAnIncompatibleIndexOrdering()
    {
        List<string> lines = RunPort();
        Assert.Contains("=0:7:int:2", lines);
        Assert.Contains("=0:7:string:1", lines);
        Assert.Contains("=1:7:int:2", lines);
        Assert.Contains("=2:7:int:2", lines);
        Assert.Contains("=2:7:array:2", lines);
        Assert.Contains("=3:7:int:2", lines);
        Assert.Contains("=4:7:int:2", lines);
    }

    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void RuntimeParameterTypeMatchesAuditedUpstream()
    {
        List<string> java = OracleRunner.Run(
            [],
            """
            java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:index_parameter_type");
            java.sql.Statement stat = conn.createStatement();
            stat.execute("CREATE TABLE TEST(ID INT PRIMARY KEY, V VARCHAR(10), W VARCHAR(10))");
            stat.execute("INSERT INTO TEST SELECT X, X, X FROM SYSTEM_RANGE(1, 100)");
            stat.execute("INSERT INTO TEST VALUES (101, '007', '007')");
            stat.execute("CREATE INDEX TEST_V_IDX ON TEST(V)");
            stat.execute("CREATE INDEX TEST_W_V_IDX ON TEST(W, V)");
            String[] sqls = {
                "SELECT COUNT(*) FROM TEST WHERE V = ?",
                "SELECT COUNT(*) FROM TEST WHERE V IN (?)",
                "SELECT COUNT(*) FROM TEST WHERE V = ANY(?)",
                "SELECT COUNT(*) FROM TEST WHERE V >= ? AND V <= ?",
                "SELECT COUNT(*) FROM TEST WHERE (W, V) IN ((?, ?))"
            };
            for (int q = 0; q < sqls.length; q++) {
              java.sql.PreparedStatement ps = conn.prepareStatement(sqls[q]);
              int count = ps.getParameterMetaData().getParameterCount();
              for (int i = 1; i <= 100; i++) {
                for (int p = 1; p <= count; p++) ps.setInt(p, i);
                System.out.println("=" + q + ":" + i + ":int:" + singleCount(ps));
                if (count == 1) {
                  if (sqls[q].contains("ANY")) {
                    ps.setObject(1, new Integer[] { i });
                    System.out.println("=" + q + ":" + i + ":array:" + singleCount(ps));
                  }
                  ps.setString(1, Integer.toString(i));
                  System.out.println("=" + q + ":" + i + ":string:" + singleCount(ps));
                }
              }
              ps.close();
            }
            conn.close();
            """,
            numbers: null,
            extraJavaArgs: ["-Duser.language=en"],
            packageName: null,
            members:
            """
            static int singleCount(java.sql.PreparedStatement ps) throws java.sql.SQLException {
              try (java.sql.ResultSet rs = ps.executeQuery()) {
                rs.next();
                return rs.getInt(1);
              }
            }
            """);

        Assert.Equal(java, RunPort());
    }

    private static List<string> RunPort()
    {
        SessionLocal session = NewSession();
        List<string> lines = [];
        for (int q = 0; q < Queries.Length; q++)
        {
            CommandContainer command = Assert.IsType<CommandContainer>(session.PrepareCommand(Queries[q]));
            List<ParameterInterface> parameters = command.GetParameters();
            for (int i = 1; i <= 100; i++)
            {
                SetIntegers(parameters, i);
                lines.Add("=" + q + ":" + i + ":int:" + Count(command));
                if (parameters.Count == 1)
                {
                    if (Queries[q].Contains("ANY", StringComparison.Ordinal))
                    {
                        parameters[0].SetValue(ValueArray.Get([ValueInteger.Get(i)], session.CastDataProvider), false);
                        lines.Add("=" + q + ":" + i + ":array:" + Count(command));
                    }

                    parameters[0].SetValue(ValueVarchar.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), false);
                    lines.Add("=" + q + ":" + i + ":string:" + Count(command));
                }
            }
        }

        return lines;
    }

    private static SessionLocal NewSession()
    {
        SessionLocal session = new(
            new Database(ConnectionInfo.Memory("index_parameter_type_" + Guid.NewGuid().ToString("N"))), "sa")
        {
            CastDataProvider = new TestCastDataProvider(),
            CompareMode = CompareMode.GetInstance(null, 0),
        };
        _ = session.PrepareCommand("CREATE TABLE TEST(ID INT PRIMARY KEY, V VARCHAR(10), W VARCHAR(10))").ExecuteUpdate(false);
        _ = session.PrepareCommand("INSERT INTO TEST SELECT X, X, X FROM SYSTEM_RANGE(1, 100)").ExecuteUpdate(false);
        _ = session.PrepareCommand("INSERT INTO TEST VALUES (101, '007', '007')").ExecuteUpdate(false);
        _ = session.PrepareCommand("CREATE INDEX TEST_V_IDX ON TEST(V)").ExecuteUpdate(false);
        _ = session.PrepareCommand("CREATE INDEX TEST_W_V_IDX ON TEST(W, V)").ExecuteUpdate(false);
        return session;
    }

    private static void SetIntegers(List<ParameterInterface> parameters, int value)
    {
        foreach (ParameterInterface parameter in parameters)
        {
            parameter.SetValue(ValueInteger.Get(value), false);
        }
    }

    private static int Count(CommandContainer command)
    {
        using ResultInterface result = command.Query(-1);
        Assert.True(result.Next());
        return int.Parse(result.CurrentRow()[0]!.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
    }
}
