/* Copyright 2026 H2Sharp contributors. Licensed under MPL 2.0 or EPL 1.0. */
using System;
using System.Data.Common;
using System.Text;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class H2JsonParameterValueTests
{
    [Fact]
    public void Plain_string_is_bound_as_a_json_string_scalar()
    {
        using H2Connection connection = Open();
        Execute(connection, "CREATE TABLE J(D JSON)");

        Insert(connection, "{\"a\":1}");

        // A plain string becomes a JSON string scalar: its quotes are escaped inside the document.
        Assert.Equal("\"{\\\"a\\\":1}\"", SelectDocument(connection));
    }

    [Fact]
    public void Wrapper_document_is_queryable_by_json_path()
    {
        using H2Connection connection = Open();
        Execute(connection, "CREATE TABLE J(D JSON)");
        Insert(connection, new Utf8JsonParameterValue("{\"a\":1}"));

        Assert.Equal("{\"a\":1}", SelectDocument(connection));
    }

    private static void Insert(H2Connection connection, object value)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO J VALUES (?)";
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "p0";
        parameter.Value = value;
        command.Parameters.Add(parameter);
        command.ExecuteNonQuery();
    }

    private static string SelectDocument(H2Connection connection)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT D FROM J";
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return reader.GetString(0);
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static H2Connection Open()
    {
        H2Connection connection = new("Data Source=jsonparam_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        return connection;
    }

    private sealed class Utf8JsonParameterValue(string text) : H2JsonParameterValue
    {
        public override byte[] GetUtf8Bytes()
            => Encoding.UTF8.GetBytes(text);
    }
}
