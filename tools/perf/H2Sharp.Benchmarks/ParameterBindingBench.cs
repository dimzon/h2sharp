/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Reuses one positional command after the engine cache is warm. This isolates the ADO/engine
 * parameter-list projection that C# generic invariance adds to every execution.
 */
using System.Text;
using BenchmarkDotNet.Attributes;
using H2Sharp.Data;

namespace H2Sharp.Benchmarks;

public class ParameterBindingBench
{
    private H2Connection connection = null!;

    private H2Command command = null!;

    [Params(2, 20, 100)]
    public int ParameterCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        connection = PerfDb.Open("perf_parameter_binding");
        StringBuilder sql = new("SELECT ");
        for (int i = 0; i < ParameterCount; i++)
        {
            if (i > 0)
            {
                _ = sql.Append(" + ");
            }

            _ = sql.Append('?');
        }

        command = new(sql.ToString(), connection);
        for (int i = 0; i < ParameterCount; i++)
        {
            _ = command.Parameters.Add(new H2Parameter { Value = 1 });
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        command.Dispose();
        connection.Dispose();
    }

    [Benchmark]
    public int ReusePositionalCommand()
    {
        _ = command.ExecuteScalar();
        return ParameterCount;
    }
}
