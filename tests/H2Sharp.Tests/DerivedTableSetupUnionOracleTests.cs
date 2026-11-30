/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * The insert setup for a derived-window benchmark uses INSERT ... SELECT with UNION ALL.
 * Java accepts the table aliases in each branch; the port rejected them in the initial run.
 */
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

[Collection(OracleCollection.Name)]
public sealed class DerivedTableSetupUnionOracleTests
{
    [JavaOracleFact]
    public void InsertSelectUnionAllKeepsBranchAliases()
    {
        FreshIssuesOracleTests.Compare(
        [
            "CREATE TABLE KEYS(ID INT PRIMARY KEY)",
            "CREATE TABLE DETAILS(K INT, V INT)",
            "INSERT INTO KEYS VALUES (1), (2)",
            "INSERT INTO DETAILS SELECT K, K * 10 FROM KEYS K "
                + "UNION ALL SELECT K, K * 10 + 1 FROM KEYS K "
                + "UNION ALL SELECT K, K * 10 + 2 FROM KEYS K",
            "SELECT K, V FROM DETAILS ORDER BY K, V",
        ]);
    }
}
