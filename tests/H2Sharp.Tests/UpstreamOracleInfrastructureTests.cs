/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System.Globalization;
using H2Sharp.Data;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class UpstreamOracleInfrastructureTests
{
    [Trait("UpstreamOracle", "true")]
    [UpstreamJavaOracleFact]
    public void AuditedUpstreamJarExecutesTheSameScalarQuery()
    {
        const string body = """
            try (java.sql.Connection c = java.sql.DriverManager.getConnection("jdbc:h2:mem:upstream_oracle");
                 java.sql.Statement s = c.createStatement();
                 java.sql.ResultSet rs = s.executeQuery("SELECT 42")) {
                rs.next();
                System.out.println("=" + rs.getInt(1));
            }
            """;

        using H2Connection connection = new("Data Source=upstream_oracle;Storage=Memory");
        connection.Open();
        using System.Data.Common.DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 42";
        object? value = command.ExecuteScalar();
        string csharp = "=" + Convert.ToString(value, CultureInfo.InvariantCulture);

        Assert.Equal(new[] { "=42" }, OracleRunner.Run([], body));
        Assert.Equal("=42", csharp);
    }
}
