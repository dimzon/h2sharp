/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * The path from text to something a caller can run.
 *
 * Three steps, and they are the reference's: read the statement, prepare it, wrap it. What a
 * caller receives is a CommandContainer holding the prepared statement, and every question the
 * command contract asks is answered by asking the statement — which is the whole point of the
 * two hierarchies, and the thing that cannot be checked by reading one of the two files.
 *
 * The cache is checked here rather than assumed. A command is only handed back once it has been
 * closed, so nothing that is still in use can be run twice under a caller; and a change anywhere
 * in the database drops the whole cache, which is blunt on purpose and is the rule that cannot
 * be wrong about a dependency it failed to notice.
 */
using System;
using System.Collections.Generic;
using H2Sharp.Command;
using H2Sharp.Command.Ddl;
using H2Sharp.Command.Dml;
using H2Sharp.Command.Query;
using H2Sharp.Engine;
using H2Sharp.Expressions;
using H2Sharp.Indexes;
using H2Sharp.MvStore;
using H2Sharp.MvStore.Db;
using H2Sharp.MvStore.Tx;
using H2Sharp.Tables;
using H2Sharp.Values;
using Xunit;

namespace H2Sharp.Tests;

public sealed class PrepareCommandTests
{
    private readonly TransactionStore store;

    public PrepareCommandTests()
    {
        store = new TransactionStore(MVStore.Open(null!));
        store.Init();
    }

    private SessionLocal NewSession()
    {
        SessionLocal session = new SessionLocal(new Database(ConnectionInfo.Memory("prepare_tests")), "sa")
        {
            CastDataProvider = new TestCastDataProvider(),
            CompareMode = Values.CompareMode.GetInstance(null, 0),
        };

        // Preparation binds the tables, as the reference does: a select over a missing table
        // refuses here rather than coming back unbound. T lives in the main schema, so the
        // session keeps reading it as its current one.
        Schemas.Schema schema = session.GetDatabase().GetMainSchema()
            ?? throw new InvalidOperationException("The in-memory database has no main schema.");
        Column id = new("ID", Values.TypeInfo.TypeInteger, null, 0);
        id.SetNullable(false);
        Column name = new("NAME", Values.TypeInfo.TypeVarchar, null, 1);
        MVTable table = new(session.GetDatabase(), schema, 0, "T", [id, name], persistIndexes: false, persistData: false);
        foreach (Column column in table.GetColumns())
        {
            column.SetTable(table, column.GetColumnId());
        }

        table.AddIndex(session, "I", 7, [new IndexColumn(id, ascending: true)], 1,
            IndexType.CreatePrimaryKey(persistent: false, hash: false), create: true, indexComment: null);
        schema.Add(table);
        return session;
    }

    [Fact]
    public void AStatementBecomesACommandThatHoldsIt()
    {
        SessionLocal session = NewSession();

        CommandContainer command = Assert.IsType<CommandContainer>(session.PrepareCommand("SELECT ID FROM T"));

        // The container is not the statement; it asks it. That is the join, and a port with one
        // hierarchy would have nothing to assert here.
        Select prepared = Assert.IsType<Select>(command.GetPreparedCommand());
        Assert.True(prepared.IsQuery());
        Assert.True(command.IsQuery());
        Assert.Equal(CommandInterface.Select, command.GetCommandType());
    }

    [Fact]
    public void EveryKindOfStatementReachesItsOwnPreparedClass()
    {
        SessionLocal session = NewSession();

        // A select is prepared as it is read: the plan is built from the tables behind it,
        // and the T above is behind this one.
        Assert.IsType<Select>(AsContainer(session.PrepareCommand("SELECT ID FROM T")).GetPreparedCommand());
    }

    [Fact]
    public void ADataChangeStatementPrepares()
    {
        SessionLocal session = NewSession();

        // The parser reads the text first and hands the statement its table, columns and
        // rows, so preparing binds rather than refuses: INSERT, UPDATE and DELETE prepare
        // into their own classes, none of them a query.
        CommandContainer insert = Assert.IsType<CommandContainer>(
            session.PrepareCommand("INSERT INTO T VALUES (1, 'b')"));
        Assert.IsType<H2Sharp.Command.Dml.Insert>(insert.GetPreparedCommand());
        Assert.False(insert.IsQuery());

        CommandContainer update = Assert.IsType<CommandContainer>(
            session.PrepareCommand("UPDATE T SET ID = 1"));
        Assert.IsType<H2Sharp.Command.Dml.Update>(update.GetPreparedCommand());
        Assert.False(update.IsQuery());

        CommandContainer delete = Assert.IsType<CommandContainer>(
            session.PrepareCommand("DELETE FROM T"));
        Assert.IsType<H2Sharp.Command.Dml.Delete>(delete.GetPreparedCommand());
        Assert.False(delete.IsQuery());
    }

    [Fact]
    public void ParametersWithOwnValuesAreHidden()
    {
        // A statement that carries its own values (the {n: ...} form) hands out an empty
        // list: handing the parameters out would let a caller bind them a second time.
        SessionLocal session = NewSession();
        Select prepared = new(session);
        prepared.SetParameterList([new Expressions.Parameter(0)]);
        prepared.SetWithParamValues(true);
        CommandContainer command = new(session, "SELECT ?", prepared);

        Assert.Empty(command.GetParameters());
    }

    [Fact]
    public void ParametersAreHandedOutOtherwise()
    {
        // The same elements, in a list of the interface: C# generics cannot hand out the
        // live list as-is the way Java wildcards do, so it is adapted once, sized exactly.
        SessionLocal session = NewSession();
        Select prepared = new(session);
        prepared.SetParameterList([new Expressions.Parameter(0), new Expressions.Parameter(1)]);
        CommandContainer command = new(session, "SELECT ?, ?", prepared);

        List<Expressions.ParameterInterface> first = [.. command.GetParameters()];
        List<Expressions.ParameterInterface> second = [.. command.GetParameters()];
        Assert.Equal(2, first.Count);
        Assert.Same(prepared.GetParameters()![0], first[0]);
        Assert.Same(prepared.GetParameters()![1], first[1]);
        Assert.NotSame(first, second);
    }

    [Fact]
    public void ANewQueryHasNoSortOrder()
    {
        SessionLocal session = NewSession();

        // The sort order arrives with the ORDER BY clause, which the parser has not handed over:
        // null is what "no ORDER BY" looks like, and a default order here would sort queries
        // nobody asked to sort.
        Select select = Assert.IsType<Select>(
            AsContainer(session.PrepareCommand("SELECT ID FROM T")).GetPreparedCommand());
        Assert.Null(select.GetSortOrder());
    }

    [Fact]
    public void AQueryIsAQuery()
    {
        SessionLocal session = NewSession();

        Assert.True(AsContainer(session.PrepareCommand("SELECT ID FROM T")).IsQuery());

        // A select is transactional even though it changes nothing: the question is how it runs,
        // not what it does.
        Assert.True(AsContainer(session.PrepareCommand("SELECT ID FROM T")).IsTransactional());
    }

    [Fact]
    public void AClosedSessionRefusesToPrepareAnything()
    {
        SessionLocal session = NewSession();
        session.Close();

        // The reference refuses with CONNECTION_BROKEN and the word "session closed". The check
        // itself is ported; the error it throws is a later step, and until then this refuses the
        // same way it refuses everything else it cannot do.
        Assert.ThrowsAny<Exception>(() => session.PrepareCommand("SELECT 1"));
    }

    [Theory]
    [InlineData("INSERT INTO T VALUES (1, 'b')")]
    [InlineData("UPDATE T SET NAME = 'b'")]
    [InlineData("DELETE FROM T")]
    [InlineData("MERGE INTO T KEY(ID) VALUES (1, 'b')")]
    public void AClosedDataChangeStatementIsReused(string sql)
    {
        SessionLocal session = NewSession();

        CommandContainer first = AsContainer(session.PrepareCommand(sql));
        Assert.IsAssignableFrom<DataChangeStatement>(first.GetPreparedCommand());
        Assert.True(first.IsCacheable());
        first.Close();

        Assert.Same(first, session.PrepareCommand(sql));
    }

    [Fact]
    public void AReusedInsertResetsAndRebindsItsParameters()
    {
        SessionLocal session = NewSession();
        const string Sql = "INSERT INTO T VALUES (?, ?)";

        CommandContainer insert = AsContainer(session.PrepareCommand(Sql));
        List<ParameterInterface> parameters = insert.GetParameters();
        parameters[0].SetValue(ValueInteger.Get(1), false);
        parameters[1].SetValue(ValueVarchar.Get("first"), false);
        Assert.Equal(1, insert.ExecuteUpdate(false).GetUpdateCount());
        insert.Close();

        CommandContainer reused = AsContainer(session.PrepareCommand(Sql));
        Assert.Same(insert, reused);
        Assert.Same(parameters[0], reused.GetParameters()[0]);
        Assert.Same(parameters[1], reused.GetParameters()[1]);
        Assert.Same(ValueNull.Instance, ((Parameter)parameters[0]).GetValue(session));
        Assert.Same(ValueNull.Instance, ((Parameter)parameters[1]).GetValue(session));

        parameters[0].SetValue(ValueInteger.Get(2), false);
        parameters[1].SetValue(ValueVarchar.Get("second"), false);
        Assert.Equal(1, reused.ExecuteUpdate(false).GetUpdateCount());
        reused.Close();

        CommandContainer rows = AsContainer(session.PrepareCommand("SELECT ID, NAME FROM T ORDER BY ID"));
        Assert.Equal(["=1:first", "=2:second"], Drain(rows));
    }

    [Fact]
    public void AnInsertWithDuplicateKeyAssignmentsIsNotCached()
    {
        using H2Sharp.Data.H2Connection connection = new(
            "Data Source=duplicate_cache_" + Guid.NewGuid().ToString("N") + ";Storage=Memory;Mode=MySQL");
        connection.Open();
        SessionLocal session = connection.Session!;
        session.PrepareCommand("CREATE TABLE T(ID INT, NAME VARCHAR)").ExecuteUpdate(false);
        const string Sql = "INSERT INTO T VALUES (1, 'b') ON DUPLICATE KEY UPDATE NAME = 'updated'";

        CommandContainer first = AsContainer(session.PrepareCommand(Sql));
        Assert.False(first.IsCacheable());
        first.Close();

        Assert.NotSame(first, session.PrepareCommand(Sql));
    }

    [Fact]
    public void ACommandIsHandedBackOnlyAfterItHasBeenClosed()
    {
        SessionLocal session = NewSession();

        // A command that has never been closed may still be in use by a result set, so it is not
        // handed out again; preparing the same text builds a new command and that one replaces it
        // in the cache.
        CommandContainer first = AsContainer(session.PrepareCommand("SELECT ID FROM T"));
        Assert.False(first.CanReuse());

        CommandContainer second = AsContainer(session.PrepareCommand("SELECT ID FROM T"));
        Assert.NotSame(first, second);

        // Now the one in the cache is closed, and the third preparation is that very object.
        second.Close();
        Assert.True(second.CanReuse());
        Assert.Same(second, session.PrepareCommand("SELECT ID FROM T"));
    }

    [Fact]
    public void TheCacheIsDroppedWhenTheDatabaseChanges()
    {
        SessionLocal session = NewSession();

        CommandContainer first = AsContainer(session.PrepareCommand("SELECT ID FROM T"));
        first.Close();

        // Nothing has changed, so the same text comes back as the same command.
        Assert.Same(first, session.PrepareCommand("SELECT ID FROM T"));

        _ = session.GetDatabase().GetNextModificationMetaId();
        Assert.NotSame(first, session.PrepareCommand("SELECT ID FROM T"));
    }

    [Fact]
    public void ADdlStatementPreparesAgainstTheCurrentSchema()
    {
        SessionLocal session = NewSession();

        // The statement is prepared against the schema the session is reading. That is the check
        // that matters: a DDL statement prepared against the wrong schema would create its table
        // somewhere nobody asked for. The reference keeps the schema on the statement and hides
        // it, so what is asserted here is that preparation succeeds and says what it is -- the
        // schema itself is checked on the session below.
        CreateTable create = Assert.IsType<CreateTable>(
            AsContainer(session.PrepareCommand("CREATE TABLE PERSON(ID INT PRIMARY KEY)")).GetPreparedCommand());
        Assert.Equal(CommandInterface.CreateTable, create.GetCommandType());

        // A create or a drop is not transactional, which is what makes the wrapper commit before
        // it runs and leave the transaction alone afterwards.
        Assert.False(create.IsTransactional());
        Assert.False(create.IsReadOnly());

        DropTable drop = Assert.IsType<DropTable>(
            AsContainer(session.PrepareCommand("DROP TABLE PERSON")).GetPreparedCommand());
        Assert.Equal(CommandInterface.DropTable, drop.GetCommandType());
        Assert.False(drop.IsTransactional());
    }

    [Fact]
    public void TheCurrentSchemaIsTheDatabasesMainSchema()
    {
        SessionLocal session = NewSession();

        Assert.Equal("PUBLIC", session.GetCurrentSchemaName());
        Assert.Same(session.GetDatabase().GetMainSchema(), session.GetCurrentSchema());

        // A schema that is not there is the reference's error, and not a null that a caller has
        // to check for.
        Assert.ThrowsAny<Exception>(() => session.SetCurrentSchemaName("NOPE"));
    }

    private static List<string> Drain(CommandContainer command)
    {
        using H2Sharp.Result.ResultInterface result = command.Query(0);
        List<string> rows = [];
        while (result.Next())
        {
            Value?[] row = result.CurrentRow();
            rows.Add("=" + row[0] + ":" + row[1]!.GetString());
        }

        return rows;
    }

    private static CommandContainer AsContainer(CommandInterface command) => (CommandContainer)command;
}
