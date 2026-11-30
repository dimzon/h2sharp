/*
 * Copyright 2004-2026 H2 Group. Multiple-Licensed under the MPL 2.0,
 * and the EPL 1.0 (https://h2database.com/html/license.html).
 * Initial Developer: H2 Group
 * Ported from org.h2.expression.ExpressionColumn.
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * A reference to a column of a row that is being read.
 *
 * This is the expression that makes the query engine work, and the design is worth stating in
 * one sentence: a parsed query does not know where its columns are, and mapColumns is the pass
 * that tells it. Until that pass runs, an ExpressionColumn holds a table alias and a column name
 * as *text* and can only be mapped by name; afterwards it holds the resolved Column and reads
 * through the resolver. That two-stage life is why the reference insists on mapColumns being
 * called before the plan is built, and why getValue on an unmapped column is a failure rather
 * than a silent null — a column that quietly resolved to NULL would turn "wrong column name" into
 * "empty result", which is the worst way for that mistake to appear.
 *
 * The query level is the other subtlety. A column of an outer query is readable while an inner
 * one is being evaluated, but not the other way round; the counter is incremented as the
 * optimiser descends, and a column that ends up at level 1 while the resolver is at level 0 is a
 * correlated subquery, which is legal, while the reverse is not.
 */
using System;
using System.Text;
using H2Sharp.Engine;
using H2Sharp.Message;
using H2Sharp.Tables;
using H2Sharp.Util;
using H2Sharp.Values;

namespace H2Sharp.Expressions;

/// <summary>
/// A column of a row that is being read.
/// </summary>
public sealed class ExpressionColumn : Expression
{
    private string? columnAlias;

    private string? schemaName;

    private string? tableAlias;

    private Column? column;

    /// <summary>
    /// Whether the name was quoted, which is what keeps a quoted <c>"TODAY"</c> a column:
    /// the reference's unquoted-only compatibility fallback reads this flag.
    /// </summary>
    private readonly bool quotedName;

    private int queryLevel;

    /// <summary>
    /// What this was mapped through, for the callers that must know which table a shared name
    /// came from.
    /// </summary>
    private ColumnResolver? columnResolver;

    /// <summary>Creates a metadata column expression (Java ExpressionColumn(Database, Column)).</summary>
    public ExpressionColumn(Database database, Column column)
    {
        _ = database;
        this.column = column;
        columnAlias = column.GetName();
    }

    /// <summary>
    /// Creates a new expression column.
    /// </summary>
    /// <param name="column">the column</param>
    /// <param name="resolver">the resolver</param>
    /// <param name="queryLevel">the query level</param>
    public ExpressionColumn(Column column, ColumnResolver resolver, int queryLevel)
    {
        this.column = column;
        columnAlias = resolver.GetColumnName(column);
        schemaName = resolver.GetSchemaName();
        tableAlias = resolver.GetTableAlias();
        this.queryLevel = queryLevel;
        columnResolver = resolver;
    }

    /// <summary>
    /// Creates a new expression column by table alias and column name.
    /// </summary>
    /// <param name="columnName">the column name</param>
    /// <param name="tableAlias">the table alias</param>
    /// <param name="queryLevel">the query level</param>
    public ExpressionColumn(string columnName, string? tableAlias, int queryLevel)
        : this(columnName, null, tableAlias, queryLevel)
    {
    }

    /// <summary>
    /// Creates a new expression column by schema, table alias and column name.
    /// </summary>
    /// <param name="columnName">the column name</param>
    /// <param name="schemaName">the schema name, or null</param>
    /// <param name="tableAlias">the table alias</param>
    /// <param name="queryLevel">the query level</param>
    /// <param name="quotedName">whether the column name was quoted</param>
    public ExpressionColumn(string columnName, string? schemaName, string? tableAlias, int queryLevel,
        bool quotedName = false)
    {
        columnAlias = columnName;
        this.schemaName = schemaName;
        this.tableAlias = tableAlias;
        this.queryLevel = queryLevel;
        this.quotedName = quotedName;
    }

    /// <summary>
    /// Creates a reference to the <c>_ROWID_</c> pseudo-column of a table.
    /// </summary>
    /// <param name="tableAlias">the table alias, or null</param>
    /// <returns>the column reference</returns>
    public static ExpressionColumn RowId(string? tableAlias) => RowId(null, tableAlias);

    /// <summary>
    /// Creates a reference to the <c>_ROWID_</c> pseudo-column with the schema and table
    /// qualification of the reference's ExpressionColumn(Database, String, String).
    /// </summary>
    /// <param name="schemaName">the schema name, or null</param>
    /// <param name="tableAlias">the table alias, or null</param>
    /// <returns>the column reference</returns>
    public static ExpressionColumn RowId(string? schemaName, string? tableAlias)
    {
        ExpressionColumn expression = new(Column.RowId, schemaName, tableAlias, 0);
        expression.rowId = true;
        return expression;
    }

    private bool rowId;

    /// <summary>
    /// Gets the column this expression reads.
    /// </summary>
    /// <remarks>
    /// Null until the expression has been mapped, and null after it has been mapped to an alias
    /// and a name rather than to a column — see <see cref="GetTableFilter"/> for why that
    /// difference is in the design and not an omission.
    /// </remarks>
    /// <returns>the column, or null</returns>
    public Column? GetColumn()
    {
        return column;
    }

    /// <summary>The query level of this reference, for correlated-result caching.</summary>
    internal int GetQueryLevel() => queryLevel;

    /// <summary>The value this reference reads from its enclosing row.</summary>
    internal Value? GetOuterValue() => columnResolver?.GetValue(column!);

    /// <summary>The select of the enclosing row, or null.</summary>
    internal Command.Query.Select? GetOuterSelect() => columnResolver?.GetSelect();

    /// <summary>
    /// The exception the reference's <c>getColumnException</c> builds: the column's own name,
    /// qualified with the table and the schema it was written with. The EXCEPT list of a
    /// wildcard needs it — there the name is a request about a column, not the column itself.
    /// </summary>
    /// <param name="code">the error code</param>
    /// <returns>the exception</returns>
    public H2SharpException GetColumnException(int code)
    {
        string name = columnAlias!;
        if (tableAlias is not null)
        {
            name = schemaName is not null
                ? schemaName + '.' + tableAlias + '.' + name
                : tableAlias + '.' + name;
        }

        return DbException.Get(code, name);
    }

    /// <summary>
    /// Gets the table filter this expression reads from.
    /// </summary>
    /// <remarks>
    /// The reference keeps the filter on the expression, because a query can name the same table
    /// twice and a column reference has to say which of them it means. Here that is the
    /// resolver it was mapped through, which answers for itself.
    /// </remarks>
    /// <returns>the table filter, or null</returns>
    public TableFilter? GetTableFilter() => columnResolver?.GetTableFilter();

    /// <inheritdoc/>
    public override Value GetValue(SessionLocal session)
    {
        // Bound columns read through their resolver, as the reference reads through its own:
        // the group-data detour above it waits for grouping. Only unmapped columns go through
        // the session, which does not resolve yet.
        if (columnResolver is not null && column is not null)
        {
            Command.Query.Select? select = columnResolver.GetSelect();
            Command.Query.SelectGroups? groupData = select?.GetGroupDataIfCurrent(false);
            if (groupData is not null)
            {
                if (groupData.GetCurrentGroupExprData(this) is Value value) return value;
                if (select!.IsGroupWindowStage2()) throw DbException.Get(Api.ErrorCode.MustGroupByColumn1, GetTraceSql());
            }

            // The reference answers the null the resolver gave with the group-by refusal
            // (or NULL_NOT_ALLOWED without a select), never with a null of its own.
            return columnResolver.GetValue(column) is Value resolved
                ? resolved
                : throw DbException.Get(
                    select is null ? Api.ErrorCode.NullNotAllowed : Api.ErrorCode.MustGroupByColumn1,
                    GetTraceSql());
        }

        if (tableAlias is null)
        {
            throw new TODOException("ExpressionColumn.GetValue: no resolver is set on this expression");
        }

        ColumnResolver? resolver = session.GetResolver(tableAlias);
        if (resolver is null || column is null)
        {
            throw new TODOException("ExpressionColumn.GetValue: the column was not mapped");
        }

        // Null passes through as it does in the reference: no row to read from fails where
        // the value is used, not here.
        return resolver.GetValue(column)!;
    }

    /// <inheritdoc/>
    public override TypeInfo GetTypeInfo()
    {
        if (column is null)
        {
            return TypeInfo.TypeUnknown;
        }

        return column.GetTypeInfo();
    }

    /// <inheritdoc/>
    public override void CreateIndexConditions(SessionLocal session, TableFilter filter)
    {
        if (ReferenceEquals(filter, GetTableFilter())
            && column is not null && column.GetTypeInfo().GetValueType() == Value.Boolean)
        {
            filter.AddIndexCondition(H2Sharp.Indexes.IndexCondition.Get(
                H2Sharp.Expressions.Conditions.Comparison.Equal, this,
                ValueExpression.Get(ValueBoolean.True)));
        }
    }

    /// <inheritdoc/>
    public override Expression? GetNotIfPossible(SessionLocal session)
    {
        Expression o = Optimize(session);
        if (!ReferenceEquals(o, this))
        {
            return o.GetNotIfPossible(session);
        }

        Value v;
        switch (column!.GetTypeInfo().GetValueType())
        {
            case Value.Boolean:
                v = ValueBoolean.False;
                break;
            case Value.Tinyint:
                v = ValueTinyint.Get(0);
                break;
            case Value.Smallint:
                v = ValueSmallint.Get(0);
                break;
            case Value.Integer:
                v = ValueInteger.Get(0);
                break;
            case Value.Bigint:
                v = ValueBigint.Get(0L);
                break;
            case Value.Numeric:
                v = ValueNumeric.Zero;
                break;
            case Value.Real:
                v = ValueReal.Zero;
                break;
            case Value.Double:
                v = ValueDouble.Zero;
                break;
            case Value.Decfloat:
                v = ValueDecfloat.Zero;
                break;
            default:
                // The reference: can be replaced with CAST(column AS BOOLEAN) = FALSE, but that
                // replacement can't be optimized further, so it's better to leave NOT (column).
                return null;
        }

        return new Conditions.Comparison(Conditions.Comparison.Equal, this, ValueExpression.Get(v), false);
    }

    /// <inheritdoc/>
    public override void MapColumns(ColumnResolver resolver, int level, int state)
    {
        if (tableAlias != null && !tableAlias.Equals(resolver.GetTableAlias(), StringComparison.Ordinal))
        {
            // The reference leaves a column alone when it names another table: in a join
            // every table is a resolver of its own, and the column belongs to one of them.
            return;
        }

        if (schemaName != null && !schemaName.Equals(resolver.GetSchemaName(), StringComparison.Ordinal))
        {
            return;
        }

        // The reference's mapColumns tries the _ROWID_ pseudo-column first and returns: a real
        // column of that name is reachable only through its quoted spelling, which never sets
        // the rowId flag.
        if (rowId)
        {
            Column? rowIdColumn = resolver.GetRowIdColumn();
            if (rowIdColumn is not null)
            {
                MapColumn(resolver, rowIdColumn, level);
            }

            return;
        }

        Column? found = resolver.FindColumn(columnAlias!);
        if (found is not null)
        {
            MapColumn(resolver, found, level);
        }
    }

    /// <summary>
    /// Whether this column has already been bound to a resolver. A LATERAL table-function
    /// argument may still be unbound while the function builds its column template (D-057).
    /// </summary>
    public bool IsMapped => columnResolver is not null;

    // Reference: ExpressionColumn.mapColumn(resolver, col, level). The first binding wins;
    // another binding is ambiguous only at the same level, not in an enclosing query.
    private void MapColumn(ColumnResolver resolver, Column found, int level)
    {
        if (columnResolver is null)
        {
            queryLevel = level;
            column = found;
            columnResolver = resolver;
        }
        else if (queryLevel == level && !ReferenceEquals(columnResolver, resolver))
        {
            if (resolver is Command.Query.SelectListColumnResolver)
            {
                // Already mapped to the table; the select-list alias is a second name for it.
                return;
            }

            throw DbException.Get(Api.ErrorCode.AmbiguousColumnName1, columnAlias);
        }
    }

    /// <inheritdoc/>
    public override Expression Optimize(SessionLocal session)
    {
        if (columnResolver is null)
        {
            Schemas.Schema? schema = session.GetDatabase().FindSchema(
                tableAlias ?? session.GetCurrentSchemaName());
            Schemas.Constant? constant = columnAlias is null ? null : schema?.FindConstant(columnAlias);
            if (constant is not null)
            {
                return constant.GetValue();
            }

            // The reference's optimizeOther: an unquoted, unqualified name may still name one
            // of the compatibility date-time functions of the mode.
            if (tableAlias is null && !quotedName && columnAlias is not null)
            {
                Expression? compatibility = Modes.ModeFunction.GetCompatibilityDateTimeValueFunction(
                    session.GetMode(), StringUtils.ToUpperEnglish(columnAlias), -1);
                if (compatibility is not null)
                {
                    return compatibility;
                }
            }

            throw DbException.Get(Api.ErrorCode.ColumnNotFound1, tableAlias is null ? columnAlias : tableAlias + '.' + columnAlias);
        }

        return columnResolver.Optimize(this, column!);
    }

    /// <inheritdoc/>
    public override void SetEvaluatable(TableFilter tableFilter, bool value)
    {
    }

    /// <inheritdoc/>
    public override StringBuilder GetUnenclosedSql(StringBuilder builder, int sqlFlags)
    {
        if (schemaName is not null)
        {
            ParserUtil.QuoteIdentifier(builder, schemaName, sqlFlags).Append('.');
        }

        if (tableAlias is not null)
        {
            ParserUtil.QuoteIdentifier(builder, tableAlias, sqlFlags).Append('.');
        }

        if (rowId)
        {
            return builder.Append(columnAlias);
        }

        return ParserUtil.QuoteIdentifier(builder, columnAlias ?? string.Empty, sqlFlags);
    }

    /// <inheritdoc/>
    public override void UpdateAggregate(SessionLocal session, int stage)
    {
        Command.Query.Select? select = columnResolver?.GetSelect();
        if (select is null) throw DbException.Get(Api.ErrorCode.MustGroupByColumn1, GetTraceSql());
        if (stage == Analysis.DataAnalysisOperation.StageReset) return;
        Command.Query.SelectGroups? groupData = select.GetGroupDataIfCurrent(false);
        if (groupData is null) return;
        if (groupData.GetCurrentGroupExprData(this) is not Value value)
            groupData.SetCurrentGroupExprData(this, columnResolver!.GetValue(column!)!);
        else if (!select.IsGroupWindowStage2() && !session.AreEqual(columnResolver!.GetValue(column!)!, value))
            throw DbException.Get(Api.ErrorCode.MustGroupByColumn1, GetTraceSql());
    }

    /// <inheritdoc/>
    public override bool IsEverything(ExpressionVisitor visitor)
    {
        switch (visitor.GetVisitorType())
        {
            case ExpressionVisitor.OptimizableAggregate:
                return false;
            case ExpressionVisitor.NotFromResolver:
                return columnResolver != visitor.GetResolver();
            case ExpressionVisitor.Independent:
                return queryLevel < visitor.GetQueryLevel();
            case ExpressionVisitor.Evaluatable:
                // If this column belongs to a 'higher level' query, it is just a parameter
                // there, and it can be answered without a row.
                if (visitor.GetQueryLevel() < queryLevel)
                {
                    return true;
                }

                if (GetTableFilter() is null)
                {
                    return false;
                }

                return GetTableFilter()!.IsEvaluatable();

            case ExpressionVisitor.GetColumns1:
                if (column is null)
                {
                    throw DbException.Get(Api.ErrorCode.ColumnNotFound1, GetTraceSql());
                }

                visitor.AddColumn1(column);
                return true;
            case ExpressionVisitor.GetDependencies:
                if (column is not null) visitor.AddDependency(column.GetTable());
                return true;
            case ExpressionVisitor.SetMaxDataModificationId:
                if (column is not null) visitor.AddDataModificationId(column.GetTable()!.GetMaxDataModificationId());
                return true;
            case ExpressionVisitor.GetColumns2:
                if (column is null)
                {
                    throw DbException.Get(Api.ErrorCode.ColumnNotFound1, GetTraceSql());
                }

                visitor.AddColumn2(column);
                return true;
            case ExpressionVisitor.DecrementQueryLevel:
                if (column is null) throw DbException.Get(Api.ErrorCode.ColumnNotFound1, GetTraceSql());
                if (visitor.GetColumnResolvers().Contains(columnResolver!))
                {
                    if (visitor.GetQueryLevel() > 0)
                    {
                        if (queryLevel <= 0) throw DbException.GetInternalError("queryLevel=0");
                        queryLevel--; return true;
                    }
                    return queryLevel > 0;
                }
                return true;
            default:
                return true;
        }
    }

    /// <inheritdoc/>
    public override int GetCost()
    {
        return 1;
    }

    /// <inheritdoc/>
    public override string? GetTableAlias()
    {
        return tableAlias;
    }

    /// <summary>
    /// Gets the table alias this was written with, before any mapping.
    /// </summary>
    /// <remarks>
    /// The name as written, not as resolved: init matches ORDER BY names against the
    /// select list by text, and a resolved column would match everything.
    /// </remarks>
    /// <returns>the table alias, or null</returns>
    public string? GetOriginalTableAliasName()
    {
        return tableAlias;
    }

    /// <summary>
    /// Gets the column name this was written with, before any mapping.
    /// </summary>
    /// <returns>the column name</returns>
    public string? GetOriginalColumnName()
    {
        return columnAlias;
    }

    /// <inheritdoc/>
    public override string? GetSchemaName()
    {
        return column?.GetTable()?.GetSchemaName();
    }

    /// <inheritdoc/>
    public override string? GetTableName()
    {
        return column?.GetTable()?.GetTableName();
    }

    /// <inheritdoc/>
    public override int GetNullable()
    {
        return column is null ? Column.NullableUnknown : column.IsNullable();
    }

    /// <inheritdoc/>
    public override string GetAlias(SessionLocal session, int columnIndex)
    {
        if (column is not null)
        {
            return columnResolver is not null ? columnResolver.GetColumnName(column) : column.GetName();
        }

        if (tableAlias is not null)
        {
            return tableAlias + '.' + columnAlias;
        }

        return columnAlias ?? GetSql(HasSql.QuoteOnlyWhenRequired | HasSql.NoCasts, WithoutParentheses);
    }

    /// <inheritdoc/>
    public override string GetColumnName(SessionLocal session, int columnIndex)
    {
        return columnAlias ?? GetSql(HasSql.QuoteOnlyWhenRequired | HasSql.NoCasts, WithoutParentheses);
    }

    /// <inheritdoc/>
    public override string GetColumnNameForView(SessionLocal session, int columnIndex, bool cte)
        => GetAlias(session, columnIndex);
}
