/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Parse+plan of SELECT statements with adjacent comments. Rotating texts defeat the
 * prepared-command cache, so the measurement reaches whitespace/comment skipping.
 */
using System;
using System.Text;
using BenchmarkDotNet.Attributes;
using H2Sharp.Data;

namespace H2Sharp.Benchmarks;

public class CommentSkipBench
{
    private string[] statements = null!;

    private H2Connection connection = null!;

    private int index;

    [Params(10, 100, 1_000)]
    public int CommentCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        connection = PerfDb.Open("perf_comment_skip");
        statements = new string[16];
        for (int i = 0; i < statements.Length; i++)
        {
            StringBuilder sql = new("SELECT");
            for (int comment = 0; comment < CommentCount; comment++)
            {
                _ = sql.Append("/* c").Append(comment).Append(" */");
            }

            statements[i] = sql.Append(i).ToString();
        }
    }

    [GlobalCleanup]
    public void Cleanup() => connection.Dispose();

    [Benchmark]
    public int ExecuteSelectAfterComments()
    {
        string statement = statements[index];
        index = (index + 1) & 15;
        using H2Command command = new(statement, connection);
        return Convert.ToInt32(command.ExecuteScalar());
    }
}
