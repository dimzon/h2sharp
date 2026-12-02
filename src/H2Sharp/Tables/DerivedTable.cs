/*
 * Copyright 2004-2026 H2 Group. Multiple-Licensed under the MPL 2.0,
 * and the EPL 1.0 (https://h2database.com/html/license.html).
 * Initial Developer: H2 Group
 * Ported from org.h2.table.DerivedTable.
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * A derived table: a table whose rows are the rows of a query.
 */
using System.Collections.Generic;
using System.Text;
using H2Sharp.Command;
using H2Sharp.Command.Query;
using H2Sharp.Engine;
using H2Sharp.Expressions;
using H2Sharp.Indexes;
using H2Sharp.Message;
using H2Sharp.Schemas;
using H2Sharp.Util;

namespace H2Sharp.Tables;

/// <summary>
/// A derived table: the table a query in the FROM clause stands for.
/// </summary>
/// <remarks>
/// The rows are the rows of the query, and the index over the table runs that query. The
/// query is the one the statement was parsed into, so the parameters of the derived table are
/// the parameters of the statement: the reference prepares the query again from its text and
/// copies the values into the new parameters, and the port has no need to, because the
/// parameters it keeps are the same objects the caller sets.
/// </remarks>
public sealed class DerivedTable : QueryExpressionTable
{
    private readonly Query? topQuery;

    private readonly bool lateral;

    private readonly string querySql;

    private readonly List<Parameter>? originalParameters;

    private readonly Index index;

    /// <summary>
    /// Creates a derived table out of a query.
    /// </summary>
    /// <param name="session">the session</param>
    /// <param name="name">the name of the table</param>
    /// <param name="columnTemplates">the names the statement gave the columns, or null</param>
    /// <param name="query">the query the rows come from</param>
    /// <param name="topQuery">the query the table is a part of, or null</param>
    /// <param name="lateral">whether the table reads an outer filter (D-057)</param>
    public DerivedTable(
        SessionLocal session,
        string name,
        Column[]? columnTemplates,
        Query query,
        Query? topQuery,
        bool lateral = false)
        : base(session.GetDatabase().GetMainSchema(), name)
    {
        SetTemporary(true);
        this.topQuery = topQuery;
        this.lateral = lateral;
        query.PrepareExpressions();
        querySql = query.GetPlanSql(HasSql.DefaultSqlFlags);
        originalParameters = query.GetParameters();
        tables = [.. query.GetTables()];
        columns = InitColumns(session, columnTemplates, query, true, false);
        viewQuery = query;
        index = new RegularQueryExpressionIndex(this, query);
    }

    /// <inheritdoc/>
    public override Query? GetTopQuery() => topQuery;

    /// <summary>
    /// Resolves the types of columns that were not known when the table was created, now
    /// that the lateral query has been mapped against its enclosing query.
    /// </summary>
    internal void UpdateColumnTypes()
    {
        if (viewQuery is TableValueConstructor { OuterMappingComplete: true } valuesQuery)
        {
            // A LATERAL VALUES constructor keeps placeholder columns while its rows are
            // unbound (D-057). Now that the enclosing query has mapped them, build the real
            // table before reading the column types.
            valuesQuery.PrepareExpressions();
        }

        Column[] columnList = GetColumns();
        Expression[] expressions = viewQuery!.GetExpressions();
        int count = System.Math.Min(columnList.Length, expressions.Length);
        for (int i = 0; i < count; i++)
        {
            if (columnList[i].GetTypeInfo().GetValueType()
                is H2Sharp.Values.Value.Unknown or H2Sharp.Values.Value.Null)
            {
                // A LATERAL source may have declared the column with the NULL type of an
                // unmapped UNNEST template; once the outer reference is bound the expression
                // carries the real element type and the NULL placeholder must give way.
                columnList[i].SetType(expressions[i].GetTypeInfo());
            }
        }
    }

    /// <summary>
    /// Whether the derived table reads an enclosing row (D-057).
    /// </summary>
    public bool IsLateral => lateral;

    /// <inheritdoc/>
    public override bool IsQueryComparable()
        => base.IsQueryComparable()
            && (topQuery is null || topQuery.IsEverything(Expressions.ExpressionVisitor.QueryComparableVisitor));

    /// <inheritdoc/>
    public override Index GetScanIndex(SessionLocal session) => index;

    /// <inheritdoc/>
    public override PlanItem GetBestPlanItem(
        SessionLocal session,
        int[]? masks,
        TableFilter[]? filters,
        int filter,
        Result.SortOrder? sortOrder,
        Command.Query.AllColumnsForPlan? allColumnsSet,
        bool isSelectCommand)
    {
        // Re-parsing querySql or asking an unprepared LATERAL query for its cost would
        // lose the binding to the outer filter (D-057).
        if (lateral)
        {
            PlanItem lateralItem = new();
            lateralItem.SetIndex(GetScanIndex(session));
            lateralItem.Cost = 1;
            return lateralItem;
        }

        bool hasMask = false;
        if (masks is not null)
        {
            foreach (int mask in masks)
            {
                if (mask != 0)
                {
                    hasMask = true;
                    break;
                }
            }
        }

        if (!hasMask)
        {
            return base.GetBestPlanItem(session, masks, filters, filter, sortOrder, allColumnsSet, isSelectCommand);
        }

        RegularQueryExpressionIndex pushed = new(
            this, querySql, originalParameters, session, masks);
        PlanItem item = new();
        item.SetIndex(pushed);
        item.Cost = pushed.GetCost(session, masks, filters, filter, sortOrder, allColumnsSet, isSelectCommand);
        return item;
    }

    /// <inheritdoc/>
    public override Index? GetIndexFor(SessionLocal session, Result.SearchRow row) => GetScanIndex(session);

    /// <inheritdoc/>
    public override string GetSql(int sqlFlags) => GetSql(new StringBuilder(), sqlFlags).ToString();

    /// <inheritdoc/>
    public override StringBuilder GetSql(StringBuilder builder, int sqlFlags)
        => StringUtils.Indent(builder.Append("(\n"), querySql, 4, true).Append(')');
}
