/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Reuses one parameterized UPDATE command, as an OLTP caller does. The primary key keeps
 * row lookup constant-time so the measurement isolates preparation and command binding.
 */
using BenchmarkDotNet.Attributes;
using H2Sharp.Data;

namespace H2Sharp.Benchmarks;

public class PreparedDmlBench
{
    private H2Connection connection = null!;

    private H2Command command = null!;

    private H2Parameter id = null!;

    [GlobalSetup]
    public void Setup()
    {
        connection = PerfDb.Open("perf_prepared_dml");
        PerfDb.ExecuteNonQuery(connection, "CREATE TABLE TEST(A INT PRIMARY KEY, B INT, C VARCHAR(50))");
        PerfDb.FillTestTable(connection, 1_000);

        command = new("UPDATE TEST SET B = B + 1 WHERE A = $id", connection);
        id = new H2Parameter();
        id.ParameterName = "$id";
        id.Value = 1;
        _ = command.Parameters.Add(id);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        command.Dispose();
        connection.Dispose();
    }

    [Benchmark]
    public int ReuseParameterizedUpdate()
    {
        id.Value = 1;
        return command.ExecuteNonQuery();
    }
}
