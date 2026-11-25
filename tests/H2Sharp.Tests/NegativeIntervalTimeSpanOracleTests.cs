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
public sealed class NegativeIntervalTimeSpanOracleTests
{
    private static readonly string[] Queries =
    [
        "CALL INTERVAL '-2:30' HOUR TO MINUTE",
        "CALL INTERVAL '-1 00:00:00.5' DAY TO SECOND",
    ];

    [Fact]
    public void NegativeIntervalsKeepTheirSignAsTimeSpan()
    {
        Assert.Equal(["=-9000000", "=-86400500"], RunPort());
    }

    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void NegativeIntervalTimeSpanMatchesAuditedUpstream()
    {
        List<string> java = OracleRunner.Run(
            Queries,
            """
            java.sql.Connection conn = java.sql.DriverManager.getConnection("jdbc:h2:mem:negative_interval");
            java.sql.Statement stat = conn.createStatement();
            for (String sql : inputs) {
              try (java.sql.ResultSet rs = stat.executeQuery(sql)) {
                rs.next();
                java.time.Duration duration = rs.getObject(1, java.time.Duration.class);
                System.out.println("=" + duration.toMillis());
              }
            }
            conn.close();
            """,
            extraJavaArgs: ["-Duser.language=en"]);

        Assert.Equal(java, RunPort());
    }

    private static List<string> RunPort()
    {
        using H2Connection connection = new("Data Source=negative_interval_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        List<string> lines = [];
        foreach (string sql in Queries)
        {
            using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            TimeSpan value = Assert.IsType<TimeSpan>(command.ExecuteScalar());
            lines.Add("=" + value.TotalMilliseconds.ToString(CultureInfo.InvariantCulture));
        }

        return lines;
    }
}
