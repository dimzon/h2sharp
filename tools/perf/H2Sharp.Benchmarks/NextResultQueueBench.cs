/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Advances through many result sets. List.RemoveAt(0) makes this quadratic; a head index
 * should keep the same lazy execution and ordering in linear time.
 */
using System.Text;
using BenchmarkDotNet.Attributes;
using H2Sharp.Data;

namespace H2Sharp.Benchmarks;

public class NextResultQueueBench
{
    private H2Connection connection = null!;

    private string sql = null!;

    [Params(10, 100, 1_000)]
    public int ResultSetCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        connection = PerfDb.Open("perf_next_result");
        StringBuilder text = new();
        for (int i = 0; i < ResultSetCount; i++)
        {
            if (i > 0)
            {
                _ = text.Append(';');
            }

            _ = text.Append("SELECT ").Append(i);
        }

        sql = text.ToString();
    }

    [GlobalCleanup]
    public void Cleanup() => connection.Dispose();

    [Benchmark]
    public int AdvanceAllResultSets()
    {
        using H2Command command = new(sql, connection);
        using System.Data.Common.DbDataReader reader = command.ExecuteReader();
        int count = 0;
        while (reader.Read())
        {
            count++;
        }

        while (reader.NextResult())
        {
            while (reader.Read())
            {
                count++;
            }
        }

        return count;
    }
}
