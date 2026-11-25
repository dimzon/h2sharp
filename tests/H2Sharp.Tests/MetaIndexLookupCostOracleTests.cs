/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Upstream 2f377531: a meta index whose row generator walks all objects must not be priced as
 * a cheap lookup. Only an index that uses the value to find objects keeps the range-index cost.
 */
using System.Reflection;
using H2Sharp.Engine;
using H2Sharp.Indexes;
using H2Sharp.Modes;
using H2Sharp.Schemas;
using H2Sharp.Tables;
using H2Sharp.Values;
using Xunit;

namespace H2Sharp.Tests;

public sealed class MetaIndexLookupCostOracleTests
{
    [Fact]
    public void NonLookupMetaIndexCostsAlmostAsMuchAsScan()
    {
        Database database = new(ConnectionInfo.Memory("meta_index_lookup_cost"));
        SessionLocal session = new(database, "sa")
        {
            CastDataProvider = new TestCastDataProvider(),
            CompareMode = CompareMode.GetInstance(null, 0),
        };
        Schema schema = database.GetMainSchema()!;
        PgCatalogTable table = new(schema, 1, 0);
        IndexColumn[] columns = IndexColumn.Wrap([table.GetColumns()[0]]);
        int[] masks = [IndexCondition.Equality];

        MetaIndex scan = new(table, columns, true);
        MetaIndex walkingLookup = new(table, columns, false);
        ConstructorInfo constructor = typeof(MetaIndex).GetConstructor(
            [typeof(MetaTable), typeof(IndexColumn[]), typeof(bool), typeof(bool)])!;
        MetaIndex valueLookup = (MetaIndex)constructor.Invoke([table, columns, false, true]);

        double scanCost = scan.GetCost(session, masks, null, 0, null, null, true);
        double walkingCost = walkingLookup.GetCost(session, masks, null, 0, null, null, true);
        double lookupCost = valueLookup.GetCost(session, masks, null, 0, null, null, true);

        Assert.Equal(scanCost, walkingCost + 1);
        Assert.True(lookupCost < walkingCost);
    }
}
