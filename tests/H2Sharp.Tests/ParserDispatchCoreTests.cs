/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Top-level token/first-character dispatch, independent of the expression registries.
 */
using H2Sharp.Command;
using H2Sharp.Command.Dml;
using H2Sharp.Command.Query;
using H2Sharp.Data;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

public sealed class ParserDispatchCoreTests
{
    [Fact]
    public void ParenthesizedTableQueryUsesTheQueryDispatcher()
    {
        using H2Connection connection = Open();
        CommandContainer command = Assert.IsType<CommandContainer>(
            connection.Session!.PrepareCommand("TABLE(SELECT 1 AS A)"));
        Assert.IsType<Select>(command.GetPreparedCommand());
    }

    [Fact]
    public void OutParameterCallUsesTheParameterDispatcher()
    {
        using H2Connection connection = Open();
        CommandContainer command = Assert.IsType<CommandContainer>(
            connection.Session!.PrepareCommand("? = CALL 1"));
        Assert.IsType<Call>(command.GetPreparedCommand());
    }

    [Fact]
    public void QuotedStatementKeywordIsNotDispatchedAsAWord()
    {
        using H2Connection connection = Open();
        H2SharpException error = Assert.Throws<H2SharpException>(
            () => connection.Session!.PrepareCommand("\"UPDATE\" T SET A = 1"));
        Assert.Equal(Api.ErrorCode.SyntaxError1, error.H2ErrorCode);
    }

    [Fact]
    public void UseSchemaPreparesSetWithoutLeavingTheKeyword()
    {
        using H2Connection connection = Open();
        CommandContainer command = Assert.IsType<CommandContainer>(
            connection.Session!.PrepareCommand("USE PUBLIC"));
        Assert.IsType<Set>(command.GetPreparedCommand());
    }

    [Fact]
    public void BeginTransactionConsumesTheCompatibilityWord()
    {
        using H2Connection connection = Open();
        CommandContainer command = Assert.IsType<CommandContainer>(
            connection.Session!.PrepareCommand("BEGIN TRANSACTION"));
        TransactionCommand transaction = Assert.IsType<TransactionCommand>(command.GetPreparedCommand());
        Assert.Equal(CommandInterface.Begin, transaction.GetCommandType());
    }

    [Fact]
    public void ShutdownScriptConsumesTheCompatibilityWord()
    {
        using H2Connection connection = Open();
        CommandContainer command = Assert.IsType<CommandContainer>(
            connection.Session!.PrepareCommand("SHUTDOWN SCRIPT"));
        TransactionCommand transaction = Assert.IsType<TransactionCommand>(command.GetPreparedCommand());
        Assert.Equal(CommandInterface.Shutdown, transaction.GetCommandType());
    }

    [Fact]
    public void CreateOrReplaceAliasIsNotMisroutedAsAView()
    {
        using H2Connection connection = Open();
        Assert.Throws<TODOException>(() => connection.Session!.PrepareCommand(
            "CREATE OR REPLACE ALIAS X FOR \"java.lang.Math.abs\""));
    }

    [Fact]
    public void ExplainRefusesDdlInsteadOfUsingTheLegacyFallback()
    {
        using H2Connection connection = Open();
        H2SharpException error = Assert.Throws<H2SharpException>(
            () => connection.Session!.PrepareCommand("EXPLAIN CREATE TABLE T(ID INT)"));
        Assert.Equal(Api.ErrorCode.SyntaxError2, error.H2ErrorCode);
    }

    [Fact]
    public void ExplainStillAcceptsTheFourDmlFamilies()
    {
        using H2Connection connection = Open();
        connection.Session!.PrepareCommand("CREATE TABLE T(ID INT)").ExecuteUpdate(false);
        string[] statements =
        [
            "EXPLAIN DELETE FROM T",
            "EXPLAIN UPDATE T SET ID = 1",
            "EXPLAIN INSERT INTO T VALUES (1)",
            "EXPLAIN MERGE INTO T KEY(ID) VALUES (1)",
        ];

        foreach (string sql in statements)
        {
            CommandContainer command = Assert.IsType<CommandContainer>(connection.Session.PrepareCommand(sql));
            Assert.IsType<Explain>(command.GetPreparedCommand());
        }
    }

    [Fact]
    public void DropAllObjectsDeleteFilesIsRefusedExplicitly()
    {
        using H2Connection connection = Open();
        Assert.Throws<TODOException>(() => connection.Session!.PrepareCommand(
            "DROP ALL OBJECTS DELETE FILES"));
    }

    private static H2Connection Open()
    {
        H2Connection connection = new("Data Source=dispatch_core_" + Guid.NewGuid().ToString("N") + ";Storage=Memory");
        connection.Open();
        return connection;
    }
}

public sealed class ParserDispatchOracleTests : ParserCoverageOracleBase
{
    [JavaOracleFact]
    public void SafeDispatchFormsMatchTheReference()
    {
        AssertSameAsReference("dispatch_forms",
            "SELECT 1",
            "(SELECT 2)",
            "VALUES (3)",
            "SET SCHEMA PUBLIC",
            "BEGIN TRANSACTION",
            "COMMIT",
            "SAVEPOINT S1",
            "RELEASE SAVEPOINT S1",
            "ANALYZE",
            "CHECKPOINT",
            "SHOW",
            "USE PUBLIC");
    }

    [JavaOracleFact]
    public void InvalidAndQuotedStatementWordsMatchTheReference()
    {
        AssertSameAsReference("dispatch_errors",
            "A", "B", "C", "D", "E", "G", "H", "I", "M", "P", "R", "S", "T", "U",
            "UPDATEX", "\"UPDATE\"", "CREATE \"VIEW\"", "DROP \"TABLE\"");
    }
}
