/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * C# generic invariance requires a fresh public interface-list adapter, but internal binding
 * must reuse the prepared list as the reference does.
 */
using System;
using System.Collections.Generic;
using System.Text;
using H2Sharp.Command;
using H2Sharp.Data;
using H2Sharp.Expressions;
using H2Sharp.Values;
using Xunit;

namespace H2Sharp.Tests;

[Collection(MeasurementCollection.Name)]
public sealed class ParameterBindingAllocationTests
{
    [Fact]
    public void InternalBindingReusesTheLiveListWhilePublicAdaptersStayFresh()
    {
        using H2Connection connection = new("Data Source=parameter_projection;Storage=Memory");
        connection.Open();
        CommandContainer container = Assert.IsType<CommandContainer>(
            connection.Session!.PrepareCommand("SELECT ?"));

        List<Parameter>? first = container.GetParameterList();
        List<Parameter>? second = container.GetParameterList();
        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Same(first[0], Assert.Single(container.GetParameters()));
        Assert.NotSame(container.GetParameters(), container.GetParameters());
    }

    [Fact]
    public void CommandListReuseStillResetsParametersThroughTheAdapterFallback()
    {
        using H2Connection connection = new("Data Source=parameter_list_reuse;Storage=Memory");
        connection.Open();
        CommandInterface command = connection.Session!.PrepareCommand("SELECT ?; SELECT ?");
        CommandList list = Assert.IsType<CommandList>(command);
        List<ParameterInterface> parameters = list.GetParameters();
        Assert.Equal(2, parameters.Count);
        parameters[0].SetValue(ValueInteger.Get(1), false);
        parameters[1].SetValue(ValueInteger.Get(2), false);

        list.Close();
        list.Reuse();

        Assert.Same(ValueNull.Instance, ((Parameter)parameters[0]).GetValue(connection.Session));
        Assert.Same(ValueNull.Instance, ((Parameter)parameters[1]).GetValue(connection.Session));
    }

    [Fact]
    public void ReusingACommandWith100ParametersDoesNotAllocateAdapterLists()
    {
        using H2Connection connection = new("Data Source=parameter_binding_alloc;Storage=Memory");
        connection.Open();
        StringBuilder sql = new("SELECT ");
        for (int i = 0; i < 100; i++)
        {
            if (i > 0)
            {
                _ = sql.Append(" + ");
            }

            _ = sql.Append('?');
        }

        using H2Command command = new(sql.ToString(), connection);
        for (int i = 0; i < 100; i++)
        {
            _ = command.Parameters.Add(new H2Parameter { Value = 1 });
        }

        _ = command.ExecuteScalar();
        long bytes = Measure(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                _ = command.ExecuteScalar();
            }
        }) / 100;

        // Before direct binding this was 3.98 KB/op: one adapter list in Reuse and one in
        // PrepareEngines. The remaining execution/binding allocations are below 3 KB.
        Assert.InRange(bytes, 0, 3072);
    }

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
}
