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
            Assert.True(AwaitBlocked(waiter, task, TimeSpan.FromSeconds(10)),
                "waiter did not block: blocker=" + waiter.GetBlockerId()
                + ", task=" + task.Status + ", error=" + TaskError(task)?.Message);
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
            Assert.True(AwaitBlocked(waiter, task, TimeSpan.FromSeconds(10)),
                "waiter did not block: blocker=" + waiter.GetBlockerId()
                + ", task=" + task.Status + ", error=" + TaskError(task)?.Message);
            blocker.RollbackToSavepoint(savepoint);
            finished = AwaitFinished(task, TimeSpan.FromSeconds(3));
        }
        finally
        {
            blocker.Rollback();
            waiter.Rollback();
            _ = task.ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        Assert.True(finished,
            "waiter did not finish within 3 s: task=" + task.Status + ", error=" + TaskError(task)?.Message);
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

    /// <summary>
    /// Waits until the waiter has registered a blocker or its put has already finished: a
    /// short waiter timeout (500 ms) can expire before this observation loop gets scheduled
    /// on a loaded machine, and the expired wait clears the blocker id. The blocking itself
    /// is asserted separately, by the wait duration and the timeout error.
    /// </summary>
    /// <param name="transaction">the waiting transaction</param>
    /// <param name="task">the task running the put</param>
    /// <param name="timeout">the observation window</param>
    /// <returns>true when the put blocked or finished within the window</returns>
    private static bool AwaitBlocked(Transaction transaction, Task task, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (transaction.GetBlockerId() == 0 && !task.IsCompleted)
        {
            if (stopwatch.Elapsed >= timeout)
            {
                return false;
            }

            Thread.Sleep(1);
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

    /// <summary>The put task's first exception, or null while it is still running.</summary>
    /// <param name="task">the task running the put</param>
    /// <returns>the exception, or null</returns>
    private static Exception? TaskError(Task task)
        => task.IsFaulted ? task.Exception?.InnerException : null;
}
