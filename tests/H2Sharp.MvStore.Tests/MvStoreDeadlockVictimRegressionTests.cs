/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System.Reflection;
using H2Sharp.MvStore;
using H2Sharp.MvStore.Tx;
using Xunit;

namespace H2Sharp.MvStore.Tests;

public sealed class MvStoreDeadlockVictimRegressionTests : StoreTestBase
{
    [Fact]
    public void DeadlockVictimTransitionIsAtomicAndIgnoresClosedTransactions()
    {
        using MVStore store = new MVStore.Builder().Open();
        using TransactionStore transactions = new(store);
        transactions.Init();
        Transaction closed = transactions.Begin();
        closed.Rollback();
        Transaction open = transactions.Begin();
        try
        {
            MethodInfo? transition = typeof(Transaction).GetMethod(
                "MarkAsDeadlockVictim", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(transition);

            Assert.Equal(false, transition!.Invoke(closed, null));
            Assert.Equal(Transaction.StatusClosed, closed.GetStatus());

            Assert.Equal(true, transition.Invoke(open, null));
            Assert.NotEqual(Transaction.StatusOpen, open.GetStatus());
            Assert.NotEqual(Transaction.StatusClosed, open.GetStatus());
        }
        finally
        {
            open.Rollback();
        }
    }
}
