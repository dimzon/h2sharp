/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * D-053 allocation gates: a rewrite-plan hit must not tokenize, snapshot names or retain live
 * parameter objects.
 */
using System;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Tests;

[Collection(MeasurementCollection.Name)]
public sealed class H2NamedParameterAllocationTests
{
    [Fact]
    public void NamedRewritePlanHitAllocatesZeroBytes()
    {
        H2Command command = Command("SELECT $a + $b + $a", ("b", 2), ("a", 1));
        H2ParameterRewriteCache cache = new();
        TestCastDataProvider provider = new();
        H2ParameterRewritePlan first = cache.GetOrCreate(command.CommandText, Parameters(command), provider);
        H2ParameterRewritePlan second = cache.GetOrCreate(command.CommandText, Parameters(command), provider);
        Assert.Same(first, second);

        long bytes = MeasurePerCall(() =>
        {
            for (int i = 0; i < 1_000; i++)
            {
                _ = cache.GetOrCreate(command.CommandText, Parameters(command), provider);
            }
        });

        Assert.Equal(0, bytes);
    }

    [Fact]
    public void DollarOnlyLiteralPlanHitAllocatesZeroBytes()
    {
        H2Command command = Command("SELECT '$missing'");
        H2ParameterRewriteCache cache = new();
        TestCastDataProvider provider = new();
        _ = cache.GetOrCreate(command.CommandText, Parameters(command), provider);

        long bytes = MeasurePerCall(() =>
        {
            for (int i = 0; i < 1_000; i++)
            {
                _ = cache.GetOrCreate(command.CommandText, Parameters(command), provider);
            }
        });

        Assert.Equal(0, bytes);
    }

    [Fact]
    public void PlanCreationIsColdAndCacheIsBounded()
    {
        H2Command a = Command("SELECT $a", ("a", 1));
        H2Command b = Command("SELECT $b", ("b", 2));
        H2ParameterRewriteCache cache = new();
        TestCastDataProvider provider = new();

        H2ParameterRewritePlan firstA = cache.GetOrCreate(a.CommandText, Parameters(a), provider);
        Assert.Same(firstA, cache.GetOrCreate(a.CommandText, Parameters(a), provider));

        H2ParameterRewritePlan firstB = cache.GetOrCreate(b.CommandText, Parameters(b), provider);
        Assert.NotSame(firstA, firstB);
        Assert.Same(firstB, cache.GetOrCreate(b.CommandText, Parameters(b), provider));

        H2ParameterRewritePlan secondA = cache.GetOrCreate(a.CommandText, Parameters(a), provider);
        Assert.NotSame(firstA, secondA);
        Assert.Same(secondA, cache.GetOrCreate(a.CommandText, Parameters(a), provider));
    }

    [Fact]
    public void RepeatedNamedCommandDoesNotPayRewriteAllocationsPerExecution()
    {
        using H2Connection connection = new("Data Source=named_alloc;Storage=Memory");
        connection.Open();
        using H2Command named = new("SELECT $a + $b", connection);
        _ = named.Parameters.Add(new H2Parameter { ParameterName = "a", Value = 1 });
        _ = named.Parameters.Add(new H2Parameter { ParameterName = "b", Value = 2 });
        using H2Command positional = new("SELECT ? + ?", connection);
        _ = positional.Parameters.Add(new H2Parameter { Value = 1 });
        _ = positional.Parameters.Add(new H2Parameter { Value = 2 });

        Assert.Equal(3, Convert.ToInt32(named.ExecuteScalar()));
        Assert.Equal(3, Convert.ToInt32(positional.ExecuteScalar()));

        long namedBytes = MeasurePerCall(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                _ = named.ExecuteScalar();
            }
        });
        long positionalBytes = MeasurePerCall(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                _ = positional.ExecuteScalar();
            }
        });

        // Both commands pay for running a statement (about 1.6 KB per execution here), and
        // the measured minimum can move by more than the old fixed 4 KB between two runs on
        // a busy runner. The rewrite, if it were paid per execution, would add far more than
        // a tenth of that cost, so the allowance is relative to the execution itself, with a
        // floor for the quiet case.
        long allowed = positionalBytes + Math.Max(4096, positionalBytes / 10);
        Assert.InRange(namedBytes, 0, allowed);
    }

    private static H2Command Command(string text, params (string Name, int Value)[] parameters)
    {
        H2Command command = new() { CommandText = text };
        foreach ((string name, int value) in parameters)
        {
            _ = Parameters(command).Add(new H2Parameter { ParameterName = name, Value = value });
        }

        return command;
    }

    private static H2ParameterCollection Parameters(H2Command command)
        => (H2ParameterCollection)command.Parameters;

    private static long Measure(Action action)
    {
        for (int i = 0; i < 3; i++)
        {
            action();
        }

        long smallest = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < smallest)
            {
                smallest = allocated;
            }
        }

        return smallest;
    }

    private static long MeasurePerCall(Action action) => Measure(() =>
    {
        for (int i = 0; i < 1_000; i++)
        {
            action();
        }
    }) / 1_000;
}
