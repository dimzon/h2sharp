/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * ADO.NET-facing code (including provider test fakes) has to be able to construct an
 * engine exception; the reference's JDBC exception types are publicly constructible.
 */
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class H2SharpExceptionConstructionTests
{
    [Fact]
    public void AnAdoCallerCanConstructAnException()
    {
        var cause = new System.InvalidOperationException("inner");
        var error = new H2SharpException(
            "Simulated failure",
            "XX000",
            0,
            SqlExceptionKind.Unspecified,
            "SELECT 1",
            cause,
            "stack");

        Assert.Contains("Simulated failure", error.Message);
        Assert.Equal("XX000", error.SqlState);
        Assert.Equal(0, error.H2ErrorCode);
        Assert.Equal(SqlExceptionKind.Unspecified, error.Kind);
        Assert.Equal("SELECT 1", error.Sql);
        Assert.Same(cause, error.InnerException);
    }
}
