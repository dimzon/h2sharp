/*
 * A derived table may project a bound parameter. Its column type is not known
 * while parsing, but must be resolved before the derived table is built.
 */
using System;
using System.Data;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class ParameterDerivedTableTests
{
    [Fact]
    public void Derived_table_can_project_a_bound_parameter()
    {
        using H2Connection connection = new(
            $"Data Source=param_derived_{Guid.NewGuid():N};Storage=Memory");
        connection.Open();

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM (
                SELECT ? AS "CustomerID"
            ) AS "m"
            """;
        DbParameter parameter = command.CreateParameter();
        parameter.DbType = DbType.String;
        parameter.Value = "ALFKI";
        command.Parameters.Add(parameter);

        Assert.Equal(1L, command.ExecuteScalar());
    }
}
