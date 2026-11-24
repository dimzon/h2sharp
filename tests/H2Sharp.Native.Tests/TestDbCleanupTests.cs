// Copyright 2026 H2Sharp contributors.
// Licensed under MPL 2.0 or EPL 1.0 (see LICENSE-H2.txt).
using System;
using System.Data.Common;
using System.IO;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Native.Tests;

public sealed class TestDbCleanupTests
{
    [Fact]
    public void DisposeRemovesOnlyTheDatabaseFilesTrackedByThisTest()
    {
        CleanupProbe probe = new() { Config = { Memory = false } };
        string name = "cleanupProbe_" + Guid.NewGuid().ToString("N");
        using (DbConnection connection = probe.GetConnection(name))
        {
            using DbCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE T(ID INT)";
            _ = command.ExecuteNonQuery();
        }

        string path = Path.Combine(probe.GetBaseDir(), name + ".mv.db");
        Assert.True(File.Exists(path));

        probe.Dispose();

        Assert.False(File.Exists(path));
    }

    private sealed class CleanupProbe : TestDb
    {
        public override void Test()
        {
        }
    }
}
