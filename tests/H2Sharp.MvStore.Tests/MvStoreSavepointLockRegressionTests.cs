/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using H2Sharp.Engine;
using H2Sharp.MvStore;
using H2Sharp.MvStore.Tx;
using Xunit;

namespace H2Sharp.MvStore.Tests;

public sealed class MvStoreSavepointLockRegressionTests : StoreTestBase
{
    [Fact]
    public void LockTimeoutAfterRollbackToSavepoint()
    {
        using MVStore store = new MVStore.Builder().Open();
        using TransactionStore transactions = new(store);
        transactions.Init();
        Transaction blocker = Begin(transactions, 1, 10_000);
        TransactionMap<string, string> blockerMap = blocker.OpenMap<string, string>("test");
        long savepoint = blocker.SetSavepoint();
        blockerMap.Put("b", "x");
        blocker.RollbackToSavepoint(savepoint);
        blockerMap.Put("a", "1");

        Transaction waiter = Begin(transactions, 2, 500);
        Stopwatch stopwatch = Stopwatch.StartNew();
        Task task = Task.Run(() => waiter.OpenMap<string, string>("test").Put("a", "2"));
        bool finished;
        try
        {
            Assert.True(AwaitBlocked(waiter, TimeSpan.FromSeconds(5)), "waiter did not block");
            finished = AwaitFinished(task, TimeSpan.FromSeconds(2));
        }
        finally
        {
            blocker.Rollback();
            waiter.Rollback();
            _ = task.ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        Assert.True(finished, "waiter did not time out on a lock held after rollback to savepoint");
        Exception? error = task.Exception?.InnerException;
        Assert.Equal(DataUtils.ErrorTransactionLocked, Assert.IsType<MvStoreException>(error).GetErrorCode());
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(400),
            "waiter did not wait: " + stopwatch.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public void PublicWaitForTimesOutOnALockHeldAfterAnEarlierRollback()
    {
        using MVStore store = new MVStore.Builder().Open();
        using TransactionStore transactions = new(store);
        transactions.Init();
        Transaction blocker = Begin(transactions, 1, 10_000);
        TransactionMap<string, string> blockerMap = blocker.OpenMap<string, string>("test");
        long savepoint = blocker.SetSavepoint();
        blockerMap.Put("b", "x");
        blocker.RollbackToSavepoint(savepoint);
        blockerMap.Put("a", "1");
        Transaction waiter = Begin(transactions, 2, 50);
        try
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            Assert.False(waiter.WaitFor(blocker, "test", "a", 50));
            Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(40));
        }
        finally
        {
            blocker.Rollback();
            waiter.Rollback();
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void RollbackToSavepointDuringWait(bool earlierRollback, bool releasesEntry)
    {
        using MVStore store = new MVStore.Builder().Open();
        using TransactionStore transactions = new(store);
        transactions.Init();
        Transaction blocker = Begin(transactions, 1, 10_000);
        TransactionMap<string, string> blockerMap = blocker.OpenMap<string, string>("test");
        if (earlierRollback)
        {
            long earlierSavepoint = blocker.SetSavepoint();
            blockerMap.Put("b", "x");
            blocker.RollbackToSavepoint(earlierSavepoint);
        }

        if (!releasesEntry)
        {
            blockerMap.Put("a", "1");
        }

        long savepoint = blocker.SetSavepoint();
        blockerMap.Put(releasesEntry ? "a" : "c", "1");
        Transaction waiter = Begin(transactions, 2, releasesEntry ? 60_000 : 1_000);
        Stopwatch stopwatch = Stopwatch.StartNew();
        Task task = Task.Run(() => waiter.OpenMap<string, string>("test").Put("a", "2"));
        bool finished;
        try
        {
            Assert.True(AwaitBlocked(waiter, TimeSpan.FromSeconds(5)), "waiter did not block");
            blocker.RollbackToSavepoint(savepoint);
            finished = AwaitFinished(task, TimeSpan.FromSeconds(3));
        }
        finally
        {
            blocker.Rollback();
            waiter.Rollback();
            _ = task.ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        Assert.True(finished, "waiter did not finish within 3 s");
        Exception? error = task.Exception?.InnerException;
        if (releasesEntry)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.Equal(DataUtils.ErrorTransactionLocked, Assert.IsType<MvStoreException>(error).GetErrorCode());
            Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(900),
                "waiter did not wait: " + stopwatch.ElapsedMilliseconds + " ms");
        }
    }

    private static Transaction Begin(TransactionStore transactions, int ownerId, int timeoutMillis)
        => transactions.Begin(timeoutMillis, ownerId, IsolationLevel.ReadCommitted);

    private static bool AwaitBlocked(Transaction transaction, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (transaction.GetBlockerId() == 0)
        {
            if (stopwatch.Elapsed >= timeout)
            {
                return false;
            }

            Thread.Yield();
        }

        return true;
    }

    private static bool AwaitFinished(Task task, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            if (stopwatch.Elapsed >= timeout)
            {
                return false;
            }

            Thread.Sleep(10);
        }

        return true;
    }
}
