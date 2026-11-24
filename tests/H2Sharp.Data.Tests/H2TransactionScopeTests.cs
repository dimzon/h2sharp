/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * System.Transactions enlistment for the single-resource case.
 */
using System;
using System.Data.Common;
using System.Transactions;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class H2TransactionScopeTests
{
    [Fact]
    public void AConnectionOpenedInAScopeIsEnlistedAndTheScopeCommits()
    {
        using H2Connection control = Open("tx_scope_commit");
        using (TransactionScope scope = new())
        {
            using H2Connection enlisted = Open("tx_scope_commit");
            Execute(enlisted, "CREATE TABLE T(ID INT)");
            Execute(enlisted, "INSERT INTO T VALUES (1)");
            scope.Complete();
        }

        Assert.Equal(1, Count(control));
    }

    [Fact]
    public void AScopeWithoutCompleteRollsBackTheEnlistedConnection()
    {
        using H2Connection control = Open("tx_scope_rollback");
        Execute(control, "CREATE TABLE T(ID INT)");
        using (TransactionScope scope = new())
        {
            using H2Connection enlisted = Open("tx_scope_rollback");
            Execute(enlisted, "INSERT INTO T VALUES (1)");
        }

        Assert.Equal(0, Count(control));
    }

    [Fact]
    public void AnOpenConnectionCanBeEnlistedExplicitly()
    {
        using H2Connection connection = Open("tx_scope_explicit");
        using (TransactionScope scope = new())
        {
            Execute(connection, "CREATE TABLE T(ID INT)");
            connection.EnlistTransaction(Transaction.Current);
            Execute(connection, "INSERT INTO T VALUES (1)");
            scope.Complete();
        }

        Assert.Equal(1, Count(connection));
    }

    [Fact]
    public void AnExplicitTransactionIsRefusedWhileEnlisted()
    {
        using H2Connection connection = Open("tx_scope_explicit_refused");
        using (TransactionScope scope = new())
        {
            connection.EnlistTransaction(Transaction.Current);
            _ = Assert.Throws<InvalidOperationException>(() => connection.BeginTransaction());
        }
    }

    [Fact]
    public void AConnectionCanBeReopenedWhileTheScopeHoldsItsSession()
    {
        // Issue 96: closing an enlisted connection detaches the session but keeps the
        // enlistment; opening it again must return to that session, as any ADO.NET
        // provider does, and the scope must still commit what was written.
        using H2Connection control = Open("tx_scope_reopen");
        Execute(control, "CREATE TABLE T(ID INT)");
        using (TransactionScope scope = new())
        {
            using H2Connection enlisted = Open("tx_scope_reopen");
            Execute(enlisted, "INSERT INTO T VALUES (1)");
            enlisted.Close();
            enlisted.Open();
            Execute(enlisted, "INSERT INTO T VALUES (2)");
            Assert.Equal(2, Count(enlisted));
            scope.Complete();
        }

        Assert.Equal(2, Count(control));
    }

    [Fact]
    public void AnExplicitEnlistmentEndsWithACloseSoTheReopenedConnectionCanBeginATransaction()
    {
        // A closed connection has no session of its own any more: the earlier session stays
        // with its enlistment, and the reopened connection is free to begin a local
        // transaction. The completed explicit transaction still rolls back its old session.
        using H2Connection connection = Open("tx_scope_explicit_reopen");
        using var transaction = new CommittableTransaction();

        connection.EnlistTransaction(transaction);
        connection.Close();
        connection.Open();

        using (DbTransaction local = connection.BeginTransaction())
        {
            local.Rollback();
        }

        transaction.Rollback();
    }

    [Fact]
    public void AReopenedConnectionInsideANestedScopeServesThatScope()
    {
        // The root scope keeps the session the close detached, and the nested independent
        // scope gets a session of its own. Both complete on their own transaction.
        using H2Connection control = Open("tx_scope_nested_reuse");
        Execute(control, "CREATE TABLE T(ID INT)");

        using H2Connection connection = Open("tx_scope_nested_reuse");
        using (var root = new TransactionScope())
        {
            connection.EnlistTransaction(Transaction.Current);
            Execute(connection, "INSERT INTO T VALUES (1)");
            connection.Close();

            using (var nested = new TransactionScope(TransactionScopeOption.RequiresNew))
            {
                connection.Open();
                connection.EnlistTransaction(Transaction.Current);
                Execute(connection, "INSERT INTO T VALUES (2)");
                nested.Complete();
            }

            root.Complete();
        }

        Assert.Equal(2, Count(control));
    }

    private static H2Connection Open(string name)
    {
        return H2TestDataSource.Open("Data Source=" + name + ";Storage=Memory");
    }

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery();
    }

    private static int Count(H2Connection connection)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM T";
        return Convert.ToInt32(command.ExecuteScalar());
    }
}
