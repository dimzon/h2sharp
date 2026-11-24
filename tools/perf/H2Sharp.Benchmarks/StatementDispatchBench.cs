/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Cache-miss statement dispatch. Sixteen distinct DELETE texts defeat the eight-entry
 * prepared-command cache and exercise the late first-character branch without growing undo.
 */
using BenchmarkDotNet.Attributes;
using H2Sharp.Data;

namespace H2Sharp.Benchmarks;

public class StatementDispatchBench
{
    private string[] statements = null!;

    private H2Connection connection = null!;

    private int index;

    [GlobalSetup]
    public void Setup()
    {
        connection = PerfDb.Open("perf_statement_dispatch");
        PerfDb.ExecuteNonQuery(connection, "CREATE TABLE T(ID INT PRIMARY KEY, A INT)");
        PerfDb.ExecuteNonQuery(connection, "INSERT INTO T VALUES(1, 0)");
        statements = new string[16];
        for (int i = 0; i < statements.Length; i++)
        {
            statements[i] = "DELETE FROM T WHERE ID = " + i;
        }
    }

    [GlobalCleanup]
    public void Cleanup() => connection.Dispose();

    [Benchmark]
    public int ReuseRotatingDeletes()
    {
        string statement = statements[index];
        index = (index + 1) & 15;
        using H2Command command = new(statement, connection);
        return command.ExecuteNonQuery();
    }
}
