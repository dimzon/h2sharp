/* Copyright 2026 H2Sharp contributors. Licensed under MPL 2.0 or EPL 1.0. */
using System;
using System.Data;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class H2SbyteArrayParameterTests
{
    [Fact]
    public void Byte_array_with_sbyte_element_dbtype_binds_as_an_array()
    {
        using H2Connection connection = new(
            "Data Source=sbytearr_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE T(A TINYINT ARRAY)");

        using (DbCommand insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO T VALUES (?)";
            DbParameter parameter = insert.CreateParameter();
            parameter.ParameterName = "p0";
            parameter.DbType = DbType.SByte;
            parameter.Value = new byte[] { 1, 2, 3 };
            insert.Parameters.Add(parameter);
            insert.ExecuteNonQuery();
        }

        using DbCommand select = connection.CreateCommand();
        select.CommandText = "SELECT CARDINALITY(A), A[1] FROM T";
        using DbDataReader reader = select.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(3, Convert.ToInt32(reader.GetValue(0)));
        Assert.Equal(1, Convert.ToInt32(reader.GetValue(1)));
    }

    [Fact]
    public void Explicit_array_wrapper_needs_no_dbtype_hint()
    {
        using H2Connection connection = new(
            "Data Source=sbytearr_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        Execute(connection, "CREATE TABLE T(A TINYINT ARRAY)");

        using (DbCommand insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO T VALUES (?)";
            DbParameter parameter = insert.CreateParameter();
            parameter.ParameterName = "p0";
            parameter.Value = H2ArrayParameterValue.Create<sbyte>(new sbyte[] { 1, 2, 3 });
            insert.Parameters.Add(parameter);
            insert.ExecuteNonQuery();
        }

        using DbCommand select = connection.CreateCommand();
        select.CommandText = "SELECT CARDINALITY(A), A[1] FROM T";
        using DbDataReader reader = select.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(3, Convert.ToInt32(reader.GetValue(0)));
        Assert.Equal(1, Convert.ToInt32(reader.GetValue(1)));
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
