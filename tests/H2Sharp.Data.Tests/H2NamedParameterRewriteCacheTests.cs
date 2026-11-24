/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * D-053: the command-local rewrite plan may be reused, but every execution still binds the
 * current parameter objects and revalidates their values.
 */
using System;
using System.Data.Common;
using System.Runtime.CompilerServices;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class H2NamedParameterRewriteCacheTests
{
    [Fact]
    public void SameCommandReusesStructureButRebindsCurrentValues()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $a + $b + $a", connection);
        H2Parameter b = Add(command, "b", 2);
        H2Parameter a = Add(command, "a", 1);

        Assert.Equal(4, Convert.ToInt32(command.ExecuteScalar()));
        a.Value = 3;
        b.Value = 5;
        Assert.Equal(11, Convert.ToInt32(command.ExecuteScalar()));
    }

    [Fact]
    public void CachedPlanReadsTheCurrentValueAndDbType()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $a", connection);
        H2Parameter parameter = Add(command, "a", 1);
        parameter.DbType = System.Data.DbType.Int32;
        Assert.Equal(1, Convert.ToInt32(command.ExecuteScalar()));

        parameter.Value = 2.5m;
        parameter.DbType = System.Data.DbType.Decimal;
        Assert.Equal(2.5m, Convert.ToDecimal(command.ExecuteScalar()));
    }

    [Fact]
    public void SameCommandTracksEveryStructuralParameterMutation()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $a + $b", connection);
        H2Parameter a = Add(command, "a", 1);
        _ = Add(command, "b", 2);
        Assert.Equal(3, Convert.ToInt32(command.ExecuteScalar()));

        command.Parameters.RemoveAt("a");
        AssertMissing(command, "a");

        _ = Add(command, "a", 10);
        Assert.Equal(12, Convert.ToInt32(command.ExecuteScalar()));

        H2Parameter earlierDuplicate = new() { ParameterName = "a", Value = 100 };
        command.Parameters.Insert(0, earlierDuplicate);
        Assert.Equal(102, Convert.ToInt32(command.ExecuteScalar()));
        command.Parameters.RemoveAt(0);
        Assert.Equal(12, Convert.ToInt32(command.ExecuteScalar()));

        command.Parameters["a"] = new H2Parameter { ParameterName = "a", Value = 7 };
        Assert.Equal(9, Convert.ToInt32(command.ExecuteScalar()));
        command.Parameters[0] = new H2Parameter { ParameterName = "b", Value = 3 };
        Assert.Equal(10, Convert.ToInt32(command.ExecuteScalar()));

        a = (H2Parameter)command.Parameters["a"]!;
        a.ParameterName = "A";
        AssertMissing(command, "a");
        a.ParameterName = "$a";
        Assert.Equal(10, Convert.ToInt32(command.ExecuteScalar()));

        command.Parameters.Clear();
        AssertMissing(command, "a");
    }

    [Fact]
    public void MissingNullAndDBNullAreRevalidatedAfterACacheHit()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $a IS NULL", connection);
        _ = Add(command, "a", 1);
        Assert.False(Convert.ToBoolean(command.ExecuteScalar()));

        command.Parameters.Clear();
        AssertMissing(command, "a");

        H2Parameter parameter = Add(command, "a", null);
        InvalidOperationException nullValue = Assert.Throws<InvalidOperationException>(
            () => command.ExecuteScalar());
        Assert.Contains("use DBNull.Value", nullValue.Message, StringComparison.Ordinal);

        parameter.Value = DBNull.Value;
        Assert.True(Convert.ToBoolean(command.ExecuteScalar()));
    }

    [Theory]
    [InlineData("SELECT $id + ?")]
    [InlineData("SELECT ? + $id")]
    public void MixedFormsFailIdenticallyOnEveryExecution(string sql)
    {
        using H2Connection connection = Open();
        using H2Command command = new(sql, connection);
        _ = Add(command, "id", 1);

        for (int i = 0; i < 2; i++)
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => command.ExecuteScalar());
            Assert.Equal("Named and positional parameters cannot be mixed in one command", error.Message);
        }
    }

    [Theory]
    [InlineData("SELECT $id + ?2")]
    [InlineData("SELECT $id + $2")]
    public void ExplicitIndexedFormsKeepTheTokenizerError(string sql)
    {
        using H2Connection connection = Open();
        using H2Command command = new(sql, connection);
        _ = Add(command, "id", 1);

        for (int i = 0; i < 2; i++)
        {
            H2SharpException error = Assert.Throws<H2SharpException>(() => command.ExecuteScalar());
            Assert.Contains("Cannot mix indexed and non-indexed parameters", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RewriteErrorPrecedenceIsPreserved()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $missing + ?", connection);

        AssertMissing(command, "missing");
        _ = Add(command, "missing", 1);
        InvalidOperationException mixed = Assert.Throws<InvalidOperationException>(
            () => command.ExecuteScalar());
        Assert.Equal("Named and positional parameters cannot be mixed in one command", mixed.Message);
    }

    [Theory]
    [InlineData("SELECT '$it''s $missing', $id", "$it's $missing")]
    [InlineData("SELECT $$ $missing $$, $id", " $missing ")]
    [InlineData("SELECT 1 -- $missing\n, $id", "1")]
    [InlineData("SELECT 1 /* nested /* $missing */ still */, $id", "1")]
    [InlineData("SELECT 1 // $missing\n, $id", "1")]
    public void DollarContextsArePreservedOnEveryCacheHit(string sql, string expected)
    {
        using H2Connection connection = Open();
        using H2Command command = new(sql, connection);
        _ = Add(command, "id", 7);

        Assert.Equal(expected, Convert.ToString(command.ExecuteScalar()));
        Assert.Equal(expected, Convert.ToString(command.ExecuteScalar()));
    }

    [Fact]
    public void MultiStatementNumberingAndBindingSurviveCommandReuse()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $a; SELECT $b; SELECT $a + $b", connection);
        H2Parameter b = Add(command, "b", 20);
        H2Parameter a = Add(command, "a", 10);

        AssertResults(command, 10, 20, 30);
        a.Value = 1;
        b.Value = 2;
        AssertResults(command, 1, 2, 3);
    }

    [Fact]
    public void CommandTextChangesInvalidateTheRewritePlan()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $a - $b", connection);
        _ = Add(command, "a", 5);
        _ = Add(command, "b", 2);
        Assert.Equal(3, Convert.ToInt32(command.ExecuteScalar()));

        command.CommandText = "SELECT $b - $a";
        Assert.Equal(-3, Convert.ToInt32(command.ExecuteScalar()));

        command.CommandText = "SELECT $a - $b";
        Assert.Equal(3, Convert.ToInt32(command.ExecuteScalar()));
    }

    [Fact]
    public void TokenizerModeChangesInvalidateTheRewritePlan()
    {
        using H2Connection oracle = Open("Oracle");
        using H2Connection regular = Open();
        using H2Command command = new("SELECT $a#b", oracle);
        _ = Add(command, "a#b", 7);
        Assert.Equal(7, Convert.ToInt32(command.ExecuteScalar()));

        command.Connection = regular;
        Assert.Throws<H2SharpException>(() => command.ExecuteScalar());

        command.Connection = oracle;
        Assert.Equal(7, Convert.ToInt32(command.ExecuteScalar()));
    }

    [Fact]
    public void CachedPlanDoesNotRetainRemovedParameterObjects()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $a", connection);
        WeakReference reference = ExecuteWithTemporaryParameter(command);
        command.Parameters.Clear();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(reference.IsAlive);
    }

    [Fact]
    public void FailedRewriteDoesNotPoisonThePlan()
    {
        using H2Connection connection = Open();
        using H2Command command = new("SELECT $a + ?", connection);
        _ = Add(command, "a", 1);
        Assert.Throws<InvalidOperationException>(() => command.ExecuteScalar());

        command.CommandText = "SELECT $a";
        Assert.Equal(1, Convert.ToInt32(command.ExecuteScalar()));

        command.Parameters.Clear();
        AssertMissing(command, "a");
        _ = Add(command, "a", 2);
        Assert.Equal(2, Convert.ToInt32(command.ExecuteScalar()));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ExecuteWithTemporaryParameter(H2Command command)
    {
        H2Parameter parameter = Add(command, "a", 1);
        _ = command.ExecuteScalar();
        return new WeakReference(parameter);
    }

    private static void AssertResults(H2Command command, int a, int b, int sum)
    {
        using DbDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(a, reader.GetInt32(0));
        Assert.False(reader.Read());
        Assert.True(reader.NextResult());
        Assert.True(reader.Read());
        Assert.Equal(b, reader.GetInt32(0));
        Assert.False(reader.Read());
        Assert.True(reader.NextResult());
        Assert.True(reader.Read());
        Assert.Equal(sum, reader.GetInt32(0));
        Assert.False(reader.Read());
        Assert.False(reader.NextResult());
    }

    private static void AssertMissing(H2Command command, string name)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => command.ExecuteScalar());
        Assert.Contains("'$" + name + "'", error.Message, StringComparison.Ordinal);
    }

    private static H2Parameter Add(H2Command command, string name, object? value)
    {
        H2Parameter parameter = new() { ParameterName = name, Value = value };
        _ = command.Parameters.Add(parameter);
        return parameter;
    }

    private static H2Connection Open(string? mode = null)
    {
        string connectionString = "Data Source=named_cache_" + Guid.NewGuid().ToString("N") + ";Storage=Memory";
        if (mode is not null)
        {
            connectionString += ";Mode=" + mode;
        }

        H2Connection connection = new(connectionString);
        connection.Open();
        return connection;
    }
}
