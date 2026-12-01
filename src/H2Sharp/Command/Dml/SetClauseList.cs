/*
 * Copyright 2004-2026 H2 Group. Multiple-Licensed under the MPL 2.0,
 * and the EPL 1.0 (https://h2database.com/html/license.html).
 * Initial Developer: H2 Group
 * Ported from org.h2.command.dml.SetClauseList.
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * The SET of an UPDATE: what each column becomes.
 *
 * The actions live in one array indexed by column id, as in the reference, so preparing a row
 * is a walk over the columns and not a search through the assignments: an UPDATE over a wide
 * table would otherwise be quadratic per row.
 *
 * One column and one value is the common case, but the reference also accepts an index into an
 * array column — SET TAGS[2] = 'x' — and that is why the list holds an array of indexes per
 * assignment rather than a column and an expression.
 *
 * Not ported: the reference's ON UPDATE expressions, generated columns, delta collectors and
 * triggers, which need their own layers. The array element write itself refuses: it would write
 * half a row.
 */
using System;
using System.Collections.Generic;
using System.Text;
using H2Sharp.Engine;
using H2Sharp.Expressions;
using H2Sharp.Result;
using H2Sharp.Tables;
using H2Sharp.Values;

namespace H2Sharp.Command.Dml;

/// <summary>
/// What an UPDATE sets each of its columns to.
/// </summary>
public sealed class SetClauseList
{
    private readonly Table table;

    private readonly UpdateAction?[] actions;

    private bool onUpdate;

    /// <summary>
    /// Creates the list for a table.
    /// </summary>
    /// <param name="table">the table being updated</param>
    public SetClauseList(Table table)
    {
        this.table = table;
        actions = new UpdateAction?[table.GetColumns().Length];
    }

    /// <summary>
    /// Gets the table being updated.
    /// </summary>
    /// <returns>the table</returns>
    public Table GetTable() => table;

    /// <summary>
    /// Adds an assignment to one column, possibly into an element of an array column.
    /// </summary>
    /// <param name="column">the column</param>
    /// <param name="arrayIndexes">the indexes of the array elements, or null</param>
    /// <param name="expression">what to set it to</param>
    public void AddSingle(Column column, Expression[]? arrayIndexes, Expression expression)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(expression);
        int id = column.GetColumnId();
        if (actions[id] is not null)
        {
            throw Message.DbException.Get(Api.ErrorCode.DuplicateColumnName1, column.GetName());
        }

        if (ReferenceEquals(expression, ValueExpression.Default))
        {
            actions[id] = UpdateAction.SetDefault;
            return;
        }

        actions[id] = new SetSimple(arrayIndexes, expression);
        if (expression is Parameter parameter)
        {
            parameter.SetColumn(column);
        }
    }

    /// <summary>
    /// Adds one assignment that sets several columns at once.
    /// </summary>
    /// <param name="columns">the columns</param>
    /// <param name="allIndexes">the indexes of each assignment's array element</param>
    /// <param name="expression">what to set them to</param>
    public void AddMultiple(List<Column> columns, List<Expression[]?> allIndexes, Expression expression)
    {
        int columnCount = columns.Count;
        if (expression is ExpressionList expressions)
        {
            if (!expressions.IsArray())
            {
                if (columnCount != expressions.GetSubexpressionCount())
                {
                    throw Message.DbException.Get(Api.ErrorCode.ColumnCountDoesNotMatch);
                }

                for (int i = 0; i < columnCount; i++)
                {
                    AddSingle(columns[i], allIndexes[i], expressions.GetSubexpression(i));
                }

                return;
            }
        }

        if (columnCount == 1)
        {
            // Row value special case
            AddSingle(columns[0], allIndexes[0], expression);
            return;
        }

        int[] cols = new int[columnCount];
        RowExpression row = new(expression, cols);
        int minId = table.GetColumns().Length - 1, maxId = 0;
        for (int i = 0; i < columnCount; i++)
        {
            int id = columns[i].GetColumnId();
            if (id < minId)
            {
                minId = id;
            }

            if (id > maxId)
            {
                maxId = id;
            }
        }

        for (int i = 0; i < columnCount; i++)
        {
            Column column = columns[i];
            int id = column.GetColumnId();
            cols[i] = id;
            if (actions[id] is not null)
            {
                throw Message.DbException.Get(Api.ErrorCode.DuplicateColumnName1, column.GetName());
            }

            actions[id] = new SetMultiple(allIndexes[i], row, i, id == minId, id == maxId);
        }
    }

    /// <summary>
    /// Appends the SQL of this list, as it appears in the UPDATE.
    /// </summary>
    /// <param name="builder">the builder</param>
    /// <param name="sqlFlags">the SQL flags</param>
    /// <returns>the builder</returns>
    public StringBuilder GetSql(StringBuilder builder, int sqlFlags)
    {
        Column[] columns = table.GetColumns();
        _ = builder.Append("\nSET\n    ");
        bool firstAssignment = false;
        for (int i = 0; i < actions.Length; i++)
        {
            UpdateAction? action = actions[i];
            if (action is null || ReferenceEquals(action, UpdateAction.OnUpdate)) continue;
            if (action is SetMultiple multiple)
            {
                if (!multiple.first) continue;
                if (firstAssignment) _ = builder.Append(",\n    ");
                firstAssignment = true;
                _ = builder.Append('(');
                int[] cols = multiple.row.columns;
                for (int j = 0; j < cols.Length; j++)
                {
                    if (j > 0) _ = builder.Append(", ");
                    _ = columns[cols[j]].GetSql(builder, sqlFlags);
                }

                _ = multiple.row.expression.GetUnenclosedSql(builder.Append(") = "), sqlFlags);
            }
            else
            {
                if (firstAssignment) _ = builder.Append(",\n    ");
                firstAssignment = true;
                Column column = columns[i];
                if (ReferenceEquals(action, UpdateAction.SetDefault))
                {
                    _ = column.GetSql(builder, sqlFlags).Append(" = DEFAULT");
                }
                else
                {
                    action.GetSql(builder, sqlFlags, column);
                }
            }
        }

        return builder;
    }

    /// <summary>
    /// Maps the assigned expressions against the updated table.
    /// </summary>
    /// <remarks>
    /// The reference's <c>mapAndOptimize</c> takes two resolvers: an UPDATE has one table, and
    /// MERGE ... USING has two, so an assignment may read a column of the source as well.
    /// </remarks>
    /// <param name="session">the session</param>
    /// <param name="filter">the filter of the table being updated</param>
    /// <param name="filter2">the filter of the source, or null when there is none</param>
    public void MapColumns(SessionLocal session, TableFilter filter, TableFilter? filter2 = null)
        => MapColumns(session, filter, filter2 is null ? [] : [filter2]);

    /// <summary>
    /// Maps the assigned expressions against the target and every source filter.
    /// </summary>
    /// <param name="session">the session</param>
    /// <param name="filter">the filter of the table being updated</param>
    /// <param name="sourceFilters">the source filters, in join order</param>
    public void MapColumns(
        SessionLocal session, TableFilter filter, IReadOnlyList<TableFilter> sourceFilters)
    {
        onUpdate = false;
        Column[] columns = table.GetColumns();
        for (int i = 0; i < actions.Length; i++)
        {
            UpdateAction? action = actions[i];
            if (action is not null)
            {
                action.MapAndOptimize(session, filter, sourceFilters);
            }
            else if (columns[i].GetEffectiveOnUpdateExpression() is not null)
            {
                actions[i] = UpdateAction.OnUpdate;
                onUpdate = true;
            }
        }
    }

    /// <summary>
    /// Checks whether every assigned expression satisfies the visitor.
    /// </summary>
    /// <param name="visitor">the visitor</param>
    /// <returns>whether all assigned expressions satisfy it</returns>
    public bool IsEverything(ExpressionVisitor visitor)
    {
        foreach (UpdateAction? action in actions)
        {
            if (action is not null && !action.IsEverything(visitor))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Builds the new row for the old one: assigned columns are evaluated, the rest is kept,
    /// everything is converted to its column type and validated.
    /// </summary>
    /// <remarks>
    /// The reference's prepareUpdate with the unreachable taken out: ON UPDATE expressions,
    /// generated columns, delta collectors and triggers wait for their layers. The key of the
    /// new row is the new value of the main index column, as in the reference: updating the
    /// primary key moves the row, and a row that kept its old key would be a row the new key
    /// cannot name. The write itself goes through UpdateRows, which removes the old rows
    /// before it adds the new ones, so two rows swapping keys do not collide halfway.
    /// </remarks>
    /// <param name="session">the session</param>
    /// <param name="oldRow">the row as it is</param>
    /// <returns>the row as it becomes</returns>
    public Row PrepareUpdate(SessionLocal session, Row oldRow)
    {
        Column[] columns = table.GetColumns();
        Row newRow = table.GetTemplateRow();
        for (int i = 0; i < columns.Length; i++)
        {
            Column column = columns[i];
            UpdateAction? action = actions[i];
            Value? newValue;
            if (action is null || ReferenceEquals(action, UpdateAction.OnUpdate))
            {
                newValue = column.IsGenerated() ? null : oldRow.GetValue(i);
            }
            else if (ReferenceEquals(action, UpdateAction.SetDefault))
            {
                newValue = !column.IsIdentity() ? null : oldRow.GetValue(i);
            }
            else
            {
                newValue = action.Update(session, oldRow.GetValue(i)!);
                if (newValue is ValueNull && column.IsDefaultOnNull())
                {
                    newValue = !column.IsIdentity() ? null : oldRow.GetValue(i);
                }
                else if (column.IsGeneratedAlways())
                {
                    throw Message.DbException.Get(
                        Api.ErrorCode.GeneratedColumnCannotBeAssigned1,
                        column.GetSqlWithTable(new StringBuilder(), Util.HasSql.TraceSqlFlags).ToString());
                }
            }

            newRow.SetValue(i, newValue!);
        }

        table.ConvertUpdateRow(session, newRow, false);
        if (onUpdate)
        {
            if (!oldRow.HasSameValues(newRow))
            {
                for (int i = 0; i < columns.Length; i++)
                {
                    if (ReferenceEquals(actions[i], UpdateAction.OnUpdate))
                    {
                        newRow.SetValue(i, columns[i].GetEffectiveOnUpdateExpression()!.GetValue(session));
                    }
                    else if (columns[i].IsGenerated())
                    {
                        newRow.SetValue(i, null!);
                    }
                }
                table.ConvertUpdateRow(session, newRow, false);
            }
        }
        int mainIndexColumn = table.GetMainIndexColumn();
        long key = mainIndexColumn == SearchRow.RowidIndex
            ? oldRow.GetKey()
            : newRow.GetValue(mainIndexColumn)!.GetLong();
        newRow.SetKey(key);
        return newRow;
    }

    private class UpdateAction
    {
        internal static readonly UpdateAction OnUpdate = new();

        internal static readonly UpdateAction SetDefault = new();

        internal virtual Value Update(SessionLocal session, Value oldValue)
            => throw Message.DbException.GetInternalError();

        internal virtual bool IsEverything(ExpressionVisitor visitor) => true;

        internal virtual void MapAndOptimize(
            SessionLocal session, ColumnResolver resolver1, IReadOnlyList<TableFilter> sourceFilters)
        {
        }

        internal virtual void GetSql(StringBuilder builder, int sqlFlags, Column column)
            => throw Message.DbException.GetInternalError();
    }

    private abstract class SetAction : UpdateAction
    {
        private readonly Expression[]? arrayIndexes;

        protected SetAction(Expression[]? arrayIndexes)
        {
            this.arrayIndexes = arrayIndexes;
        }

        internal override bool IsEverything(ExpressionVisitor visitor)
        {
            if (arrayIndexes is not null)
            {
                foreach (Expression e in arrayIndexes)
                {
                    if (!e.IsEverything(visitor))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        internal override void MapAndOptimize(
            SessionLocal session, ColumnResolver resolver1, IReadOnlyList<TableFilter> sourceFilters)
        {
            if (arrayIndexes is null)
            {
                return;
            }

            for (int i = 0; i < arrayIndexes.Length; i++)
            {
                Expression e = arrayIndexes[i];
                e.MapColumns(resolver1, 0, Expression.MapInitial);
                foreach (TableFilter source in sourceFilters)
                {
                    e.MapColumns(source, 0, Expression.MapInitial);
                }

                arrayIndexes[i] = e.Optimize(session);
            }
        }

        internal override Value Update(SessionLocal session, Value oldValue)
        {
            Value newValue = Update(session);
            if (arrayIndexes is not null)
            {
                newValue = UpdateArray(session, oldValue, newValue, 0);
            }

            return newValue;
        }

        private Value UpdateArray(SessionLocal session, Value? oldValue, Value newValue, int indexNumber)
        {
            int index = arrayIndexes![indexNumber++].GetValue(session).GetInt();
            int cardinality = Engine.Constants.MaxArrayCardinality;
            // Keep reference's index < 0 check (index 0 fails at the later array access).
            if (index < 0 || index > cardinality)
                throw Message.DbException.Get(Api.ErrorCode.ArrayElementError2,
                    index.ToString(System.Globalization.CultureInfo.InvariantCulture), "1.." + cardinality);
            Value[] values;
            if (oldValue is null)
            {
                values = new Value[index];
                for (int i = 0; i < index - 1; i++) values[i] = ValueNull.Instance;
            }
            else if (oldValue is ValueNull) throw Message.DbException.Get(Api.ErrorCode.NullValueInArrayTarget);
            else if (oldValue is not ValueArray oldArray)
                throw Message.DbException.Get(Api.ErrorCode.ArrayElementError2,
                    oldValue.GetTypeInfo().GetSql(new StringBuilder(), Util.HasSql.TraceSqlFlags).ToString(), "ARRAY");
            else
            {
                Value[] old = oldArray.GetList();
                values = new Value[Math.Max(index, old.Length)];
                Array.Copy(old, values, old.Length);
                for (int i = old.Length; i < index - 1; i++) values[i] = ValueNull.Instance;
            }
            values[index - 1] = indexNumber == arrayIndexes.Length ? newValue
                : UpdateArray(session, values[index - 1], newValue, indexNumber);
            return ValueArray.Get(values, session);
        }

        protected abstract Value Update(SessionLocal session);
    }

    private sealed class SetSimple : SetAction
    {
        private Expression expression;

        public SetSimple(Expression[]? arrayIndexes, Expression expression)
            : base(arrayIndexes)
        {
            this.expression = expression;
        }

        protected override Value Update(SessionLocal session) => expression.GetValue(session);

        internal override bool IsEverything(ExpressionVisitor visitor)
            => base.IsEverything(visitor) && expression.IsEverything(visitor);

        internal override void MapAndOptimize(
            SessionLocal session, ColumnResolver resolver1, IReadOnlyList<TableFilter> sourceFilters)
        {
            base.MapAndOptimize(session, resolver1, sourceFilters);
            expression.MapColumns(resolver1, 0, Expression.MapInitial);
            foreach (TableFilter source in sourceFilters)
            {
                expression.MapColumns(source, 0, Expression.MapInitial);
            }

            expression = expression.Optimize(session);
        }

        internal override void GetSql(StringBuilder builder, int sqlFlags, Column column)
            => _ = expression.GetUnenclosedSql(column.GetSql(builder, sqlFlags).Append(" = "), sqlFlags);
    }

    private sealed class RowExpression
    {
        internal Expression expression;

        internal readonly int[] columns;

        internal Value[]? values;

        internal RowExpression(Expression expression, int[] columns)
        {
            this.expression = expression;
            this.columns = columns;
        }

        internal bool IsEverything(ExpressionVisitor visitor) => expression.IsEverything(visitor);

        internal void MapAndOptimize(
            SessionLocal session, ColumnResolver resolver1, IReadOnlyList<TableFilter> sourceFilters)
        {
            expression.MapColumns(resolver1, 0, Expression.MapInitial);
            foreach (TableFilter source in sourceFilters)
            {
                expression.MapColumns(source, 0, Expression.MapInitial);
            }

            expression = expression.Optimize(session);
        }
    }

    private sealed class SetMultiple : SetAction
    {
        internal readonly RowExpression row;

        private readonly int position;

        internal readonly bool first;

        private readonly bool last;

        internal SetMultiple(Expression[]? arrayIndexes, RowExpression row, int position,
            bool first, bool last)
            : base(arrayIndexes)
        {
            this.row = row;
            this.position = position;
            this.first = first;
            this.last = last;
        }

        protected override Value Update(SessionLocal session)
        {
            Value[] v;
            if (first)
            {
                Value value = row.expression.GetValue(session);
                if (value == ValueNull.Instance)
                {
                    throw Message.DbException.Get(
                        Api.ErrorCode.DataConversionError1, "NULL to assigned row value");
                }

                row.values = v = value.ConvertToAnyRow().GetList();
                if (v.Length != row.columns.Length)
                {
                    throw Message.DbException.Get(Api.ErrorCode.ColumnCountDoesNotMatch);
                }
            }
            else
            {
                v = row.values!;
                if (last)
                {
                    row.values = null;
                }
            }

            return v[position];
        }

        internal override bool IsEverything(ExpressionVisitor visitor)
            => base.IsEverything(visitor) && (!first || row.IsEverything(visitor));

        internal override void MapAndOptimize(
            SessionLocal session, ColumnResolver resolver1, IReadOnlyList<TableFilter> sourceFilters)
        {
            base.MapAndOptimize(session, resolver1, sourceFilters);
            if (first)
            {
                row.MapAndOptimize(session, resolver1, sourceFilters);
            }
        }
    }
}
