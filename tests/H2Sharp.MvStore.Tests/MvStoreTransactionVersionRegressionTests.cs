/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Threading;
using H2Sharp.MvStore;
using H2Sharp.MvStore.Tx;
using Xunit;

namespace H2Sharp.MvStore.Tests;

public sealed class MvStoreTransactionVersionRegressionTests : StoreTestBase
{
    [Fact]
    public void TransactionWithoutVersioningDoesNotNeedACounter()
    {
        using MVStore store = new MVStore.Builder().Open();
        store.SetVersionsToKeep(0);
        using TransactionStore transactions = new(store);
        transactions.Init();
        Transaction transaction = transactions.Begin();
        transaction.Rollback();
        Assert.Equal(Transaction.StatusClosed, transaction.GetStatus());
    }

    [Fact]
    public void TransactionHoldsVersionFromBeginUntilClose()
    {
        string fileName = TempFile("transaction-version.mv");
        DeleteFile(fileName);
        using MVStore store = new MVStore.Builder().FileName(fileName).AutoCommitDisabled().Open();
        store.SetVersionsToKeep(0);
        long oldest = -1;
        store.SetOldestVersionTracker(version => Volatile.Write(ref oldest, version));
        MVMap<int, int> map = store.OpenMap<int, int>("data");
        map.Put(1, 1);
        _ = store.Commit();
        long heldVersion = Volatile.Read(ref oldest);

        using TransactionStore transactions = new(store);
        transactions.Init();
        Transaction idle = transactions.Begin();
        try
        {
            map.Put(2, 2);
            _ = store.Commit();
            Assert.Equal(heldVersion, Volatile.Read(ref oldest));
        }
        finally
        {
            idle.Rollback();
        }

        map.Put(3, 3);
        _ = store.Commit();
        Assert.True(Volatile.Read(ref oldest) > heldVersion);
    }
}
