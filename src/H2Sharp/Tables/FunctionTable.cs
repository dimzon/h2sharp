/* Copyright 2004-2026 H2 Group. MPL 2.0 or EPL 1.0.
 * Ported from org.h2.table.FunctionTable. */
using System.Text;
using H2Sharp.Engine;
using H2Sharp.Expressions;
using H2Sharp.Expressions.Functions.Table;
using H2Sharp.Indexes;
using H2Sharp.Values;
using H2Sharp.Result;
using H2Sharp.Schemas;
using H2Sharp.Message;

namespace H2Sharp.Tables;

/// <summary>A virtual table backed by a table-valued function.</summary>
public class FunctionTable : VirtualConstructedTable
{
    private readonly TableFunction function;

    private bool lateralOptimized;
    // Existing Table hierarchy has no schema / columns state; these retain VirtualTable's
    // inherited fields locally, as in the other VirtualConstructedTable ports.
    private readonly Schema schema;
    private readonly Column[] columns;
    /// <summary>Creates a table from the function's template.</summary>
    public FunctionTable(Schema schema, SessionLocal session, TableFunction function)
    {
        this.schema = schema;
        this.function = function;
        // A LATERAL argument may name an enclosing column that is not bound yet when the table
        // is built (D-057); TableFilter.MapColumns optimizes it once the enclosing query has
        // mapped the argument.
        if (!function.IsLateral)
        {
            function.Optimize(session);
        }
        ResultInterface result = function.GetValueTemplate(session);
        int count = result.GetVisibleColumnCount();
        columns = new Column[count];
        for (int i = 0; i < count; i++)
        {
            columns[i] = new Column(result.GetColumnName(i), result.GetColumnType(i));
            columns[i].SetTable(this, i);
        }
    }
    /// <summary>
    /// The function that produces the rows, so a LATERAL filter can map its arguments
    /// when the enclosing query binds outer resolvers (D-057).
    /// </summary>
    public TableFunction GetFunction() => function;

    /// <summary>
    /// Refreshes the column types after a LATERAL argument was mapped (D-057).
    /// </summary>
    /// <param name="session">the session</param>
    internal void UpdateColumnTypes(SessionLocal session)
    {
        if (function is not ArrayTableFunction arrayFunction)
        {
            return;
        }

        TypeInfo[] types = arrayFunction.UpdateColumnTypes(session);
        int count = System.Math.Min(columns.Length, types.Length);
        for (int i = 0; i < count; i++)
        {
            columns[i].SetType(types[i]);
        }
    }

    /// <inheritdoc/>
    public override bool CanGetRowCount(SessionLocal session) => false;
    /// <inheritdoc/>
    public override long GetRowCount(SessionLocal session) => long.MaxValue;
    /// <inheritdoc/>
    public override long GetRowCountApproximation(SessionLocal session) => long.MaxValue;
    /// <inheritdoc/>
    public override ResultInterface GetResult(SessionLocal session)
    {
        if (function.IsLateral && !lateralOptimized)
        {
            // The arguments are bound and optimized once the enclosing query is planned;
            // by execution time that has happened, unlike when the table was built (D-057).
            function.Optimize(session);
            UpdateColumnTypes(session);
            lateralOptimized = true;
        }

        return function.GetValue(session);
    }
    /// <inheritdoc/>
    public override string GetSql(int sqlFlags) => GetSql(new StringBuilder(), sqlFlags).ToString();
    /// <inheritdoc/>
    public override StringBuilder GetSql(StringBuilder builder, int sqlFlags) => function.GetSql(builder, sqlFlags);
    /// <summary>Whether this table's function is deterministic.</summary>
    public override bool IsDeterministic() => function.IsDeterministic();
    /// <inheritdoc/>
    public override Column[] GetColumns() => columns;
    /// <inheritdoc/>
    public override Column GetColumn(int index) => columns[index];
    /// <inheritdoc/>
    public override int GetColumnCount() => columns.Length;
    /// <inheritdoc/>
    public override string GetTableName() => function.GetName();
    /// <inheritdoc/>
    public override int GetId() => 0; // VirtualTable constructor receives id=0 in Java.
    /// <inheritdoc/>
    public override Schema GetSchema() => schema;
    /// <inheritdoc/>
    public override int GetTableType() => TABLE;
    /// <inheritdoc/>
    public override string? GetCreateSql() => null;
    /// <inheritdoc/>
    public override Index? GetIndexFor(SessionLocal session, SearchRow row) => GetScanIndex(session);
    /// <inheritdoc/>
    public override Index[] GetIndexes() => [];
    /// <inheritdoc/>
    public override long Truncate(SessionLocal session)
        => throw DbException.GetUnsupportedException("Virtual table");
    /// <inheritdoc/>
    public override void Close() { }
    /// <inheritdoc/>
    public override bool IsClosed() => false;
}
