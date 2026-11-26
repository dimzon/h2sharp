/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * EF Core compiled queries pass an argument array and address one element as $ARGS[1].
 * H2 SQL itself has no such parameter form: a positional array parameter cannot be typed
 * while the statement is prepared. The ADO parameter rewriter binds the element as its own
 * scalar parameter, which is the .NET-side counterpart of EF's parameter layout.
 */
using System;
using System.Data;
using System.Data.Common;
using H2Sharp.Data;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class CompiledQueryArrayParameterTests
{
    [Fact]
    public void NamedArrayParameterElementIsBoundAsScalar()
    {
        using H2Connection connection = NewConnection();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT $ARGS[1]";
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "ARGS";
        parameter.DbType = DbType.Object;
        parameter.Value = new[] { 10, 20 };
        command.Parameters.Add(parameter);

        Assert.Equal(10, Convert.ToInt32(command.ExecuteScalar()));
    }

    [Fact]
    public void RawPositionalArrayElementIsRefusedByTheEngine()
    {
        using H2Connection connection = NewConnection();
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT $1[1]";
        DbParameter parameter = command.CreateParameter();
        parameter.DbType = DbType.Object;
        parameter.Value = new[] { 10, 20 };
        command.Parameters.Add(parameter);

        H2SharpException error = Assert.Throws<H2SharpException>(() => command.ExecuteScalar());
        Assert.Equal(Api.ErrorCode.UnknownDataType1, error.H2ErrorCode);
    }

    [Trait("SelectiveOracle", "true")]
    [SelectiveJavaOracleFact]
    public void RawPositionalArrayElementIsRefusedByTheReference()
    {
        const string body = """
            try (java.sql.Connection c = java.sql.DriverManager.getConnection("jdbc:h2:mem:compiled_array_param");
                 java.sql.PreparedStatement ps = c.prepareStatement("SELECT ?1[1]")) {
                ps.setObject(1, c.createArrayOf("INTEGER", new Integer[] { 10, 20 }));
                try (java.sql.ResultSet rs = ps.executeQuery()) {
                    rs.next();
                    System.out.println("=" + rs.getInt(1));
                }
            } catch (java.sql.SQLException e) {
                System.out.println("=E" + e.getErrorCode());
            }
            """;

        Assert.Equal(new[] { "=E50004" }, OracleRunner.Run([], body));
    }

    private static H2Connection NewConnection()
    {
        H2Connection connection = new(
            "Data Source=compiled_array_param_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        return connection;
    }
}
