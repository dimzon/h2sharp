/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using H2Sharp.Data;
using H2Sharp.MvStore;
using H2Sharp.Store.FileSystem;
using Xunit;

namespace H2Sharp.MvStore.Tests;

public sealed class MvStoreP0FileRegressionTests : StoreTestBase
{
    [Fact]
    public void StoreHeaderIsRewrittenAfterTwentyVersions()
    {
        string fileName = TempFile("store-header-version-gap.mv");
        DeleteFile(fileName);
        using (MVStore store = new MVStore.Builder().FileName(fileName).AutoCommitDisabled().Open())
        {
            MVMap<int, int> map = store.OpenMap<int, int>("data");
            for (int i = 0; i < 25; i++)
            {
                map.Put(i, i);
                _ = store.Commit();
            }

            Assert.Equal(25, store.GetCurrentVersion());
        }

        using MVStore reopened = MVStore.Open(fileName);
        Assert.Equal(24, reopened.OpenMap<int, int>("data").Get(24));
    }

    [Fact]
    public void StoreHeaderTracksTheChunkJustCommittedAfterUncleanReopen()
    {
        string fileName = TempFile("store-header-unclean.mv");
        DeleteFile(fileName);
        MVStore.Builder builder = new MVStore.Builder().FileName(fileName).AutoCommitDisabled();

        using (MVStore store = builder.Open())
        {
            MVMap<int, sbyte[]> map = store.OpenMap<int, sbyte[]>("data");
            for (int i = 0; i < 20; i++)
            {
                map.Put(i % 10, new sbyte[1000 + i]);
                _ = store.Commit();
            }

            store.CloseImmediately();
        }

        long lastVersion;
        using (MVStore store = builder.Open())
        {
            store.SetRetentionTime(0);
            MVMap<int, sbyte[]> map = store.OpenMap<int, sbyte[]>("data");
            long headerVersion = HeaderVersion(store);
            for (int i = 0; i < 60; i++)
            {
                map.Put(i % 10, new sbyte[1000 + i]);
                long committed = store.Commit();
                long version = HeaderVersion(store);
                if (version != headerVersion)
                {
                    Assert.True(committed == version,
                        $"commit {i}: header version {version}, committed {committed}, previous header {headerVersion}");
                    headerVersion = version;
                }
            }

            map.Put(999, new sbyte[10]);
            lastVersion = store.Commit();
            store.Sync();
            store.CloseImmediately();
        }

        using MVStore reopened = builder.Open();
        Assert.Equal(lastVersion, reopened.GetCurrentVersion());
        Assert.True(reopened.OpenMap<int, sbyte[]>("data").ContainsKey(999));
    }

    // Ported from upstream b9eebed9 (fix #4518): incomplete chunk metadata is
    // recorded in the layout map before the chunk write starts.
    [Fact]
    public void SerializationRecordsIncompleteChunkMetadataBeforeChunkWrite()
    {
        ObserveFileSystem fileSystem = new();
        FilePath.Register(fileSystem);
        try
        {
            string fileName = TempFile("incomplete-chunk-metadata.mv");
            DeleteFile(fileName);
            using MVStore store = new MVStore.Builder()
                .FileName(fileSystem.GetScheme() + ":" + fileName)
                .Open();
            store.SetAutoCommitDelay(60_000);
            MVMap<int, string> map = store.OpenMap<int, string>("data");
            map.Put(1, "seed");
            _ = store.Commit();
            map.Put(2, "seed-2");
            _ = store.Commit();

            int nextChunkId = GetLastChunkId(store) + 1;
            WriteObserver observer = fileSystem.Observer;
            observer.Arm();
            map.Put(1, "changed");
            Task<long> commit = Task.Run(() => store.TryCommit());
            Assert.True(observer.Entered.Wait(TimeSpan.FromSeconds(5)), "chunk write did not start");

            try
            {
                IDictionary<string, string> layout = store.GetLayoutMap()!;
                Assert.True(layout.ContainsKey("chunk." + nextChunkId.ToString("x")));
                Dictionary<string, string> chunk = DataUtils.ParseMap(layout["chunk." + nextChunkId.ToString("x")]);
                Assert.Equal("0", chunk["block"]);
                Assert.Equal("0", chunk["len"]);
                Assert.Equal("0", chunk["map"]);
                Assert.Equal("0", chunk["root"]);
            }
            finally
            {
                observer.Release.Set();
            }

            Assert.True(commit.Wait(TimeSpan.FromSeconds(10)));
            store.Close();

            using MVStore reopened = MVStore.Open(fileName);
            Assert.Equal("changed", reopened.OpenMap<int, string>("data").Get(1));
        }
        finally
        {
            fileSystem.Observer.Release.Set();
            FilePath.Unregister(fileSystem);
        }
    }

    [Fact]
    public void CopyTakenDuringCompactionChunkWriteStillOpens()
    {
        // A snapshot taken while a compaction chunk write is in flight (the file
        // still byte-locked by the writing store, so it is read back through the
        // store's own channel) must reopen cleanly at every write boundary.
        for (int blockAt = 1; blockAt <= 6; blockAt++)
        {
            ObserveFileSystem fileSystem = new();
            FilePath.Register(fileSystem);
            try
            {
                string fileName = TempFile("mid-compaction-copy-" + blockAt + ".mv");
                DeleteFile(fileName);
                using MVStore store = new MVStore.Builder()
                    .FileName(fileSystem.GetScheme() + ":" + fileName)
                    .AutoCommitDisabled()
                    .Open();
                MVMap<int, string> map = store.OpenMap<int, string>("data");
                // Churn the same keys across many commits so most chunks become
                // largely dead and compaction has chunks to evacuate.
                for (int round = 0; round < 30; round++)
                {
                    for (int i = 0; i < 100; i++)
                    {
                        map.Put(i, new string('x', 200) + round);
                    }

                    _ = store.Commit();
                }

                WriteObserver observer = fileSystem.Observer;
                observer.BlockAtWrite = blockAt;
                observer.Arm();
                Task compact = Task.Run(() => store.CompactFile(60_000));
                if (!observer.Entered.Wait(TimeSpan.FromSeconds(10)))
                {
                    // No compaction write reached this boundary; nothing to snapshot.
                    observer.Release.Set();
                    Assert.True(compact.Wait(TimeSpan.FromSeconds(30)));
                    continue;
                }

                string copy = fileName + ".mid-compaction";
                try
                {
                    File.WriteAllBytes(copy, SnapshotThroughChannel(observer));
                }
                finally
                {
                    observer.Release.Set();
                }

                Assert.True(compact.Wait(TimeSpan.FromSeconds(30)));
                Assert.False(store.IsClosed(), "original store must still be open after CompactFile");

                using MVStore reopened = new MVStore.Builder().FileName(copy).AutoCommitDisabled().Open();
                Assert.False(reopened.IsClosed(), "recovered store must be open");
                MVMap<int, string> recovered = reopened.OpenMap<int, string>("data");
                Assert.Equal(100, recovered.SizeAsLong());
                Assert.Equal(new string('x', 200) + "29", recovered.Get(0));
            }
            finally
            {
                fileSystem.Observer.Release.Set();
                FilePath.Unregister(fileSystem);
            }
        }
    }

    [Fact]
    public void SqlCopyTakenDuringCompactionChunkWriteStillOpens()
    {
        // Same boundary sweep as the MVStore-level test, but over a database with
        // a secondary index, reopened through the SQL layer: torn compaction must
        // not leave index metadata that the Db layer cannot reopen.
        var snapshots = 0;
        for (int blockAt = 1; blockAt <= 8; blockAt++)
        {
            string fileName = TempFile("mid-compaction-sql-" + blockAt + ".mv.db");
            DeleteFile(fileName);
            using (var source = new H2DataSourceBuilder($"Data Source={fileName[..^6]};Storage=File").Build())
            using (var conn = source.CreateConnection())
            {
                conn.Open();
                Execute(conn, "CREATE TABLE t(id INT PRIMARY KEY, v VARCHAR(500))");
                Execute(conn, "CREATE INDEX idx_t_v ON t(v)");
                for (int round = 0; round < 30; round++)
                {
                    Execute(conn, "BEGIN");
                    for (int i = 0; i < 100; i++)
                    {
                        Execute(conn, $"MERGE INTO t KEY(id) VALUES ({i}, '{new string('x', 200)}{round}')");
                    }

                    Execute(conn, "COMMIT");
                }
            }

            ObserveFileSystem fileSystem = new();
            FilePath.Register(fileSystem);
            try
            {
                using MVStore store = new MVStore.Builder()
                    .FileName(fileSystem.GetScheme() + ":" + fileName)
                    .AutoCommitDisabled()
                    .Open();
                WriteObserver observer = fileSystem.Observer;
                observer.BlockAtWrite = blockAt;
                observer.Arm();
                Task compact = Task.Run(() => store.CompactFile(60_000));
                if (!observer.Entered.Wait(TimeSpan.FromSeconds(10)))
                {
                    observer.Release.Set();
                    Assert.True(compact.Wait(TimeSpan.FromSeconds(30)));
                    continue;
                }

                string copy = fileName[..^6] + ".mid-compaction.mv.db";
                snapshots++;
                try
                {
                    File.WriteAllBytes(copy, SnapshotThroughChannel(observer));
                }
                finally
                {
                    observer.Release.Set();
                }

                Assert.True(compact.Wait(TimeSpan.FromSeconds(30)));

                using (var source = new H2DataSourceBuilder($"Data Source={copy[..^6]};Storage=File").Build())
                using (var conn = source.CreateConnection())
                {
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT COUNT(*) FROM t WHERE v LIKE '%29'";
                    Assert.Equal(100L, Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture));
                }
            }
            finally
            {
                fileSystem.Observer.Release.Set();
                FilePath.Unregister(fileSystem);
            }
        }

        Assert.True(snapshots > 0, "expected at least one mid-compaction snapshot to be taken");
    }

    private static void Execute(System.Data.Common.DbConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static byte[] SnapshotThroughChannel(WriteObserver observer)
    {
        ObservedChannel channel = observer.ActiveChannel
            ?? throw new InvalidOperationException("no active channel to snapshot through");
        var bytes = new byte[channel.Length];
        var offset = 0;
        while (offset < bytes.Length)
        {
            int read = channel.ReadAt(offset, bytes.AsSpan(offset));
            if (read <= 0) break;
            offset += read;
        }

        return bytes;
    }

    [Fact]
    public void UnusedChunkRetentionStartsWhenItBecomesUnused()
    {
        string fileName = TempFile("unused-retention.mv");
        DeleteFile(fileName);
        using MVStore store = new MVStore.Builder().FileName(fileName).AutoCommitDisabled().Open();
        store.SetVersionsToKeep(0);
        MVMap<int, string> map = store.OpenMap<int, string>("data");
        for (int i = 0; i < 100; i++)
        {
            map.Put(i, "old" + i);
        }

        _ = store.Commit();
        for (int i = 0; i < 100; i++)
        {
            map.Put(i, "new" + i);
        }

        store.OpenMap<string, string>("other").Put("1", "x");
        _ = store.Commit();

        Chunk chunk = GetChunk(store, 1);
        store.SetRetentionTime(1);
        chunk.Time = -1;
        chunk.Unused = long.MaxValue - 1;
        map.Put(0, "newer");
        _ = store.Commit();
        Assert.True(store.GetLayoutMap()!.ContainsKey("chunk.1"));

        chunk.Unused = 0;
        store.SetRetentionTime(0);
        map.Put(0, "newest");
        _ = store.Commit();
        Assert.False(store.GetLayoutMap()!.ContainsKey("chunk.1"));
    }

    private static int GetLastChunkId(MVStore store)
    {
        var fileStore = (SingleFileStore)store.GetFileStore()!;
        FieldInfo field = typeof(FileStore<Chunk>).GetField("lastChunkId", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (int)field.GetValue(fileStore)!;
    }

    private static Chunk GetChunk(MVStore store, int id)
    {
        var fileStore = (SingleFileStore)store.GetFileStore()!;
        FieldInfo field = typeof(FileStore<Chunk>).GetField("chunks", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var chunks = (ConcurrentDictionary<int, Chunk>)field.GetValue(fileStore)!;
        return chunks[id];
    }

    [Fact]
    public void CloseSyncsRetainedChunksBeforeReusingTheirSpace()
    {
        ObserveFileSystem fileSystem = new();
        FilePath.Register(fileSystem);
        try
        {
            string fileName = TempFile("close-retained-chunk.mv");
            DeleteFile(fileName);
            using MVStore store = new MVStore.Builder()
                .FileName(fileSystem.GetScheme() + ":" + fileName)
                .AutoCommitDisabled()
                .Open();
            store.SetVersionsToKeep(0);
            MVMap<int, string> map = store.OpenMap<int, string>("data");
            for (int i = 0; i < 100; i++)
            {
                map.Put(i, "old" + i);
            }

            _ = store.Commit();
            for (int i = 0; i < 100; i++)
            {
                map.Put(i, "new" + i);
            }

            store.OpenMap<string, string>("other").Put("1", "x");
            _ = store.Commit();

            IDictionary<string, string> layout = store.GetLayoutMap()!;
            Assert.True(layout.ContainsKey("chunk.1"));
            Dictionary<string, string> chunk = DataUtils.ParseMap(layout["chunk.1"]);
            long start = Convert.ToInt64(chunk["block"], 16) * 4096;
            long end = start + Convert.ToInt64(chunk["len"], 16) * 4096;
            Assert.True(start > 0 && end > start);

            fileSystem.Observer.Clear();
            map.Put(0, "newer");
            store.Close();

            foreach ((long position, long length) in fileSystem.Observer.Writes)
            {
                if (length < 0)
                {
                    break;
                }

                Assert.False(position < end && position + length > start,
                    $"chunk 1 space [{start},{end}) was reused at {position}+{length} before sync");
            }

            using MVStore reopened = MVStore.Open(fileName);
            Assert.Equal("newer", reopened.OpenMap<int, string>("data").Get(0));
            Assert.False(reopened.GetLayoutMap()!.ContainsKey("chunk.1"));
        }
        finally
        {
            FilePath.Unregister(fileSystem);
        }
    }

    [Fact]
    public void SyncWaitsForPendingChunkWrites()
    {
        ObserveFileSystem fileSystem = new();
        FilePath.Register(fileSystem);
        try
        {
            string fileName = TempFile("sync-pending-write.mv");
            DeleteFile(fileName);
            using MVStore store = new MVStore.Builder()
                .FileName(fileSystem.GetScheme() + ":" + fileName)
                .Open();
            try
            {
                store.SetAutoCommitDelay(60_000);
                MVMap<int, string> map = store.OpenMap<int, string>("data");
                map.Put(1, "seed");
                _ = store.Commit();

                WriteObserver observer = fileSystem.Observer;
                observer.Arm();
                map.Put(1, "changed");
                Task<long> commit = Task.Run(() => store.TryCommit());
                Assert.True(observer.Entered.Wait(TimeSpan.FromSeconds(5)), "chunk write did not start");

                Task sync = Task.Run(() => store.Sync());
                Assert.False(sync.Wait(TimeSpan.FromMilliseconds(250)),
                    "Sync completed while the queued chunk write was still blocked");

                observer.Release.Set();
                Assert.True(Task.WaitAll([commit, sync], TimeSpan.FromSeconds(10)),
                    "commit or Sync did not finish after the chunk write was released");
                store.Close();

                using MVStore reopened = MVStore.Open(fileName);
                Assert.Equal("changed", reopened.OpenMap<int, string>("data").Get(1));
            }
            finally
            {
                fileSystem.Observer.Release.Set();
            }
        }
        finally
        {
            fileSystem.Observer.Release.Set();
            FilePath.Unregister(fileSystem);
        }
    }

    private static long HeaderVersion(MVStore store)
    {
        if (!store.GetStoreHeader().TryGetValue("version", out object? value))
        {
            return 0;
        }

        return value switch
        {
            long number => number,
            int number => number,
            string text => Convert.ToInt64(text, 16),
            _ => 0,
        };
    }

    private sealed class ObserveFileSystem() : FilePathWrapper(string.Empty, null)
    {
        internal WriteObserver Observer { get; } = new();

        public override string GetScheme() => "mvstorep0";

        public override long Size() => throw new NotSupportedException();

        public override void Delete() => throw new NotSupportedException();

        public override bool SetReadOnly() => throw new NotSupportedException();

        protected override FilePathWrapper Create(string path, FilePath? basePath)
            => new ObservedFilePath(path, basePath, Observer);
    }

    private sealed class ObservedFilePath(string name, FilePath? wrapped, WriteObserver observer)
        : FilePathWrapper(name, wrapped)
    {
        public override string GetScheme() => "mvstorep0";

        public override long Size() => GetBase()!.Size();

        public override void Delete() => GetBase()!.Delete();

        public override bool SetReadOnly() => GetBase()!.SetReadOnly();

        public override FileChannel Open(string mode)
        {
            var channel = new ObservedChannel(GetBase()!.Open(mode), observer);
            observer.ActiveChannel = channel;
            return channel;
        }

        protected override FilePathWrapper Create(string path, FilePath? basePath)
            => new ObservedFilePath(path, basePath, observer);
    }

    private sealed class WriteObserver
    {
        private readonly object sync = new();
        private int armed;
        private int qualifyingWrites;

        internal ManualResetEventSlim Entered { get; } = new(false);
        internal ManualResetEventSlim Release { get; } = new(false);
        internal List<(long Position, long Length)> Writes { get; } = [];

        /// <summary>1-based number of the qualifying write to pause at (default: the first).</summary>
        internal int BlockAtWrite { get; set; } = 1;

        internal ObservedChannel? ActiveChannel { get; set; }

        internal void Arm()
        {
            Entered.Reset();
            Release.Reset();
            qualifyingWrites = 0;
            Volatile.Write(ref armed, 1);
        }

        internal void Clear()
        {
            lock (sync)
            {
                Writes.Clear();
            }
        }

        internal void Record(long position, long length)
        {
            lock (sync)
            {
                Writes.Add((position, length));
            }
        }

        internal void BeforeWrite(long position, int length)
        {
            Record(position, length);

            if (position <= 0 || length < 4096)
                return;
            if (Interlocked.Increment(ref qualifyingWrites) != BlockAtWrite)
                return;
            if (Interlocked.Exchange(ref armed, 0) != 1)
                return;

            Entered.Set();
            if (!Release.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("blocked chunk write was not released");
            }
        }
    }

    private sealed class ObservedChannel(FileChannel inner, WriteObserver observer) : FileChannel
    {
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override Stream Stream => inner.Stream;
        public override void SetLength(long value) => inner.SetLength(value);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
        public override int ReadAt(long fileOffset, Span<byte> buffer) => inner.ReadAt(fileOffset, buffer);

        public override void WriteAt(long fileOffset, ReadOnlySpan<byte> buffer)
        {
            observer.BeforeWrite(fileOffset, buffer.Length);
            inner.WriteAt(fileOffset, buffer);
        }

        public override bool TryLock() => inner.TryLock();
        public override void ReleaseLock() => inner.ReleaseLock();

        public override void Flush(bool flushToDisk)
        {
            observer.Record(0, -1);
            inner.Flush(flushToDisk);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
