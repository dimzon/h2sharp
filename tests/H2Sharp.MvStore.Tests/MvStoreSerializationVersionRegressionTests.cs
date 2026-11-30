/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using H2Sharp.MvStore;
using H2Sharp.MvStore.Type;
using Xunit;

namespace H2Sharp.MvStore.Tests;

public sealed class MvStoreSerializationVersionRegressionTests : StoreTestBase
{
    [Fact]
    public void SerializationHoldsTheVersionUntilBufferSerializationCompletes()
    {
        string fileName = TempFile("serialization-version.mv");
        DeleteFile(fileName);
        BlockingIntType valueType = new();
        using MVStore store = new MVStore.Builder().FileName(fileName).Open();
        store.SetAutoCommitDelay(60_000);
        store.SetVersionsToKeep(0);
        long oldest = -1;
        store.SetOldestVersionTracker(version => Volatile.Write(ref oldest, version));

        var builder = new MVMap<int, int>.Builder<int, int>()
            .KeyType(IntegerDataType.Instance)
            .ValueType(valueType);
        MVMap<int, int> map = store.OpenMap("data", builder);
        map.Put(1, 1);
        _ = store.Commit();

        valueType.Arm();
        map.Put(1, 2);
        Task<long> firstCommit = Task.Run(() => store.TryCommit());
        Task<long>? secondCommit = null;
        try
        {
            // The waits pin the version-hold semantics, not scheduling latency: on a loaded
            // two-core runner the queued commits can wait for a thread pool thread well past
            // a five-second window, so these observation windows stay generous.
            Assert.True(valueType.Entered.Wait(TimeSpan.FromSeconds(30)), "value serialization did not start");
            long serializingVersion = Volatile.Read(ref oldest);

            map.Put(1, 3);
            secondCommit = Task.Run(() => store.TryCommit());
            Assert.True(secondCommit.Wait(TimeSpan.FromSeconds(30)), "the next commit did not queue");
            Assert.Equal(serializingVersion, Volatile.Read(ref oldest));
        }
        finally
        {
            valueType.Release.Set();
        }

        Assert.True(firstCommit.Wait(TimeSpan.FromSeconds(30)));
        Assert.True(secondCommit!.Wait(TimeSpan.FromSeconds(30)));
        store.Close();

        using MVStore reopened = MVStore.Open(fileName);
        Assert.Equal(3, reopened.OpenMap("data", builder).Get(1));
    }

    private sealed class BlockingIntType : BasicDataType<int>
    {
        private int armed;
        private int blockedOnce;

        internal ManualResetEventSlim Entered { get; } = new(false);
        internal ManualResetEventSlim Release { get; } = new(false);

        internal void Arm()
        {
            Entered.Reset();
            Release.Reset();
            Interlocked.Exchange(ref blockedOnce, 0);
            Volatile.Write(ref armed, 1);
        }

        public override int[] CreateStorage(int size) => new int[size];
        public override int GetMemory(int obj) => 4;
        public override int Compare(int a, int b) => a.CompareTo(b);

        public override void Write(WriteBuffer buff, int obj)
        {
            if (Volatile.Read(ref armed) != 0 && Interlocked.Exchange(ref blockedOnce, 1) == 0)
            {
                Entered.Set();
                if (!Release.Wait(TimeSpan.FromSeconds(30)))
                {
                    throw new TimeoutException("blocked value serialization was not released");
                }
            }

            IntegerDataType.Instance.Write(buff, obj);
        }

        public override int Read(Span<byte> buff, ref int position)
            => IntegerDataType.Instance.Read(buff, ref position);
    }
}
