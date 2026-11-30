/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * A correlated IN subquery in the select list of a grouped outer query. The outer value is
 * computed at the group stage, so a correlation cache keyed by it must not be reused.
 */
using System.Collections.Generic;
using System.Data.Common;
using H2Sharp.Data;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class CorrelatedInSubqueryGroupOracleTests
{
    private static readonly string[] Statements =
    [
        "CREATE TABLE TEST(ID INT)",
        "INSERT INTO TEST VALUES (1), (2), (3), (4), (5)",
        "SELECT A.ID, 4 IN (SELECT A.ID) X FROM TEST A, TEST B "
            + "WHERE A.ID IN (B.ID, B.ID - 1) GROUP BY A.ID ORDER BY A.ID",
    ];

    [Fact]
    public void GroupedOuterKeepsTheInResult()
    {
        using H2Connection connection = new(
            "Data Source=correlated_group_" + System.Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        using (H2Command create = new("CREATE TABLE TEST(ID INT)", connection))
        {
            create.ExecuteNonQuery();
        }

        using (H2Command insert = new("INSERT INTO TEST VALUES (1), (2), (3), (4), (5)", connection))
        {
            insert.ExecuteNonQuery();
        }

        List<string> rows = [];
        using H2Command query = new(Statements[2], connection);
        using DbDataReader reader = query.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(reader.GetInt32(0) + "|" + reader.GetString(1));
        }

        Assert.Equal(["1|FALSE", "2|FALSE", "3|FALSE", "4|TRUE", "5|FALSE"], rows);
    }

    [JavaOracleFact]
    public void GroupedOuterMatchesTheReference()
        => FreshIssuesOracleTests.Compare(Statements);
}
