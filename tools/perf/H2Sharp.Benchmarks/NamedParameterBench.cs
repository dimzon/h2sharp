/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Reuses one named-parameter command. The engine prepared-command cache is warm, so the
 * measurement isolates the ADO.NET rewrite and binding path that runs before that cache.
 */
using System.Text;
using BenchmarkDotNet.Attributes;
using H2Sharp.Data;

namespace H2Sharp.Benchmarks;

public class NamedParameterBench
{
    private H2Connection connection = null!;

    private H2Command command = null!;

    [Params(2, 20, 100)]
    public int ParameterCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        connection = PerfDb.Open("perf_named_parameters");
        StringBuilder sql = new("SELECT ");
        for (int i = 0; i < ParameterCount; i++)
        {
            if (i > 0)
            {
                _ = sql.Append(" + ");
            }

            _ = sql.Append("$p").Append(i);
        }

        command = new(sql.ToString(), connection);
        for (int i = 0; i < ParameterCount; i++)
        {
            H2Parameter parameter = new()
            {
                ParameterName = "$p" + i,
                Value = 1,
            };
            _ = command.Parameters.Add(parameter);
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        command.Dispose();
        connection.Dispose();
    }

    [Benchmark]
    public int ReuseNamedParameterCommand()
    {
        _ = command.ExecuteScalar();
        return ParameterCount;
    }
}
