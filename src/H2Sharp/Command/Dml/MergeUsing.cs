/*
 * Copyright 2004-2026 H2 Group. Multiple-Licensed under the MPL 2.0,
 * and the EPL 1.0 (https://h2database.com/html/license.html).
 * Initial Developer: H2 Group
 * Ported from org.h2.command.dml.MergeUsing.
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * MERGE INTO target USING source ON condition WHEN ...
 *
 * The statement walks the source and, for every source row, asks whether the target has a row
 * the ON condition joins to. A matched row is updated or deleted, a missed one is inserted,
 * and the WHEN clauses are tried in the order they were written until one of them applies.
 *
 * The one thing in here that looks like bookkeeping and is not: the source row that found no
 * target is remembered, and when the walk reaches a different source row the remembered one is
 * merged against an empty target first. The reference does that because the walk is a chain of
 * filters — reading the next target row moves the source with it — so a missed source row would
 * otherwise be forgotten the moment the walk moved on.
 *
 * What is left out, and why: triggers (the port has none), rights (it has no users), row
 * locking (no row-level locks, so the condition is not rechecked under a lock), the LocalResult
 * pair batch of UPDATE (the port writes one row at a time, as its UPDATE already does), and
 * dependency collection (a table is not a DbObject here yet). Each one is named where it would
 * run.
 */
using System.Collections.Generic;
using System.Text;
using H2Sharp.Api;
using H2Sharp.Data;
using H2Sharp.Engine;
using H2Sharp.Expressions;
using H2Sharp.Message;
using H2Sharp.Result;
using H2Sharp.Tables;
using H2Sharp.Util;

namespace H2Sharp.Command.Dml;

/// <summary>
/// The statement <c>MERGE INTO table USING ... ON ... WHEN ...</c>.
/// </summary>
/// <remarks>
/// It does not replace <c>MERGE INTO ... KEY ... VALUES</c>, which is the other form and is
/// another class in the reference.
/// </remarks>
public sealed class MergeUsing : DataChangeStatement
{
    /// <summary>
    /// The target table filter.
    /// </summary>
    private TableFilter targetTableFilter;

    /// <summary>
    /// The source table filter.
    /// </summary>
    private TableFilter sourceTableFilter = null!;

    /// <summary>
    /// The ON condition expression.
    /// </summary>
    private Expression onCondition = null!;

    private readonly List<When> when = [];

    /// <summary>
    /// The row ids of the target rows already processed.
    /// </summary>
    /// <remarks>
    /// Row identities are remembered to prevent a second update of the same row: an ON
    /// condition that matches one target row twice would otherwise update it twice, and the
    /// reference refuses that instead.
    /// </remarks>
    private readonly HashSet<long> targetRowidsRemembered = [];

    /// <summary>
    /// Creates the statement.
    /// </summary>
    /// <param name="session">the session</param>
    /// <param name="targetTableFilter">the target table filter</param>
    public MergeUsing(SessionLocal session, TableFilter targetTableFilter)
        : base(session) => this.targetTableFilter = targetTableFilter;

    /// <inheritdoc/>
    public override long Run(
        ResultTarget? deltaChangeCollector,
        Tables.DataChangeDeltaTable.ResultOption? deltaChangeCollectionMode)
    {
        long countUpdatedRows = 0;
        targetRowidsRemembered.Clear();

        // The reference checks rights here (checkRights: every WHEN clause's own right plus
        // SELECT on both filters) and fires the statement-level triggers. The port has no
        // users and no triggers; the rights that refuse a read-only database are the ones
        // that survive D-004 and are checked below and in the DML entry points.
        SetCurrentRowNumber(0);
        sourceTableFilter.StartQuery(GetSession());
        sourceTableFilter.Reset();
        Table table = targetTableFilter.GetTable()!;
        foreach (When w in when)
        {
            w.CheckWritingAllowed();
        }

        table.Fire(GetSession(), EvaluateTriggerMasks(), beforeAction: true);
        _ = table.Lock(GetSession(), Table.WriteLock);
        SetCurrentRowNumber(0);
        long count = 0;
        Row? previousSource = null;
        Row? missedSource = null;
        bool hasRowId = table.GetRowIdColumn() is not null;
        while (sourceTableFilter.Next())
        {
            Row? source = sourceTableFilter.Get();
            if (missedSource is not null)
            {
                if (!ReferenceEquals(source, missedSource))
                {
                    Row? backupTarget = targetTableFilter.Get();
                    sourceTableFilter.Set(missedSource);
                    targetTableFilter.Set(table.GetNullRow());
                    countUpdatedRows += Merge(true, deltaChangeCollector, deltaChangeCollectionMode);
                    sourceTableFilter.Set(source);
                    targetTableFilter.Set(backupTarget);
                    count++;
                }

                missedSource = null;
            }

            SetCurrentRowNumber(count + 1);
            bool nullRow = targetTableFilter.IsNullRow();
            if (!nullRow)
            {
                Row? targetRow = LockAndRecheckCondition(targetTableFilter, onCondition);
                if (targetRow is not null)
                {
                    if (hasRowId)
                    {
                        long targetRowId = targetRow.GetKey();
                        if (!targetRowidsRemembered.Add(targetRowId))
                        {
                            throw DbException.Get(
                                ErrorCode.DuplicateKey1,
                                "Merge using ON column expression, duplicate _ROWID_ target record"
                                + " already processed:_ROWID_=" + targetRowId + ":in:"
                                + targetTableFilter.GetTable());
                        }
                    }
                }
                else
                {
                    if (!ReferenceEquals(previousSource, source))
                    {
                        missedSource = source;
                    }

                    continue;
                }
            }

            countUpdatedRows += Merge(nullRow, deltaChangeCollector, deltaChangeCollectionMode);
            count++;
            previousSource = source;
        }

        if (missedSource is not null)
        {
            sourceTableFilter.Set(missedSource);
            targetTableFilter.Set(table.GetNullRow());
            countUpdatedRows += Merge(true, deltaChangeCollector, deltaChangeCollectionMode);
        }

        targetRowidsRemembered.Clear();
        table.Fire(GetSession(), EvaluateTriggerMasks(), beforeAction: false);
        return countUpdatedRows;
    }

    /// <summary>
    /// The trigger mask of the whole statement: the union of the clauses' masks, as the
    /// reference's evaluateTriggerMasks.
    /// </summary>
    private int EvaluateTriggerMasks()
    {
        int masks = 0;
        foreach (When w in when)
        {
            masks |= w.EvaluateTriggerMasks();
        }

        return masks;
    }

    /// <summary>
    /// Runs the first WHEN clause that applies to the current pair of rows.
    /// </summary>
    /// <param name="nullRow">whether the target is the empty row</param>
    /// <param name="deltaChangeCollector">where the changed rows go, or null</param>
    /// <param name="deltaChangeCollectionMode">what to collect, or null for none</param>
    /// <returns>1 when a clause ran, 0 when none did</returns>
    private int Merge(
        bool nullRow,
        ResultTarget? deltaChangeCollector,
        Tables.DataChangeDeltaTable.ResultOption? deltaChangeCollectionMode)
    {
        foreach (When w in when)
        {
            if ((w is WhenNotMatched) == nullRow)
            {
                Expression? condition = w.AndCondition;
                if (condition is null || condition.GetBooleanValue(GetSession()))
                {
                    w.Merge(GetSession(), deltaChangeCollector, deltaChangeCollectionMode);
                    return 1;
                }
            }
        }

        return 0;
    }

    /// <summary>
    /// Sets the source table filter.
    /// </summary>
    /// <param name="sourceTableFilter">the filter</param>
    public void SetSourceTableFilter(TableFilter sourceTableFilter)
        => this.sourceTableFilter = sourceTableFilter;

    /// <summary>
    /// Gets the source table filter.
    /// </summary>
    /// <returns>the source table filter</returns>
    public TableFilter GetSourceTableFilter() => sourceTableFilter;

    /// <summary>
    /// Gets every filter of the source table reference, including the joined ones.
    /// </summary>
    /// <returns>the source filters, in join order</returns>
    internal List<TableFilter> GetSourceFilters()
    {
        List<TableFilter> filters = [];
        sourceTableFilter.Visit(filters.Add);
        return filters;
    }

    /// <summary>
    /// Sets the ON condition.
    /// </summary>
    /// <param name="condition">the condition</param>
    public void SetOnCondition(Expression condition) => onCondition = condition;

    /// <summary>
    /// Gets the ON condition.
    /// </summary>
    /// <returns>the condition</returns>
    public Expression GetOnCondition() => onCondition;

    /// <summary>
    /// Gets the WHEN clauses.
    /// </summary>
    /// <returns>the clauses, in the order they were written</returns>
    public List<When> GetWhen() => when;

    /// <summary>
    /// Adds a WHEN clause.
    /// </summary>
    /// <param name="w">the clause</param>
    public void AddWhen(When w) => when.Add(w);

    /// <summary>
    /// Sets the target table filter.
    /// </summary>
    /// <param name="targetTableFilter">the filter</param>
    public void SetTargetTableFilter(TableFilter targetTableFilter)
        => this.targetTableFilter = targetTableFilter;

    /// <summary>
    /// Gets the target table filter.
    /// </summary>
    /// <returns>the filter</returns>
    public TableFilter GetTargetTableFilter() => targetTableFilter;

    /// <inheritdoc/>
    public override Table? GetTable() => targetTableFilter.GetTable();

    /// <inheritdoc/>
    protected override void DoPrepare()
    {
        foreach (TableFilter source in GetSourceFilters())
        {
            onCondition.AddFilterConditions(source);
            onCondition.MapColumns(source, 0, Expression.MapInitial);
        }

        onCondition.AddFilterConditions(targetTableFilter);
        onCondition.MapColumns(targetTableFilter, 0, Expression.MapInitial);

        onCondition = onCondition.Optimize(GetSession());

        // Create conditions only for the target table
        onCondition.CreateIndexConditions(GetSession(), targetTableFilter);

        sourceTableFilter.AddJoin(targetTableFilter, true, onCondition);

        // The source of MERGE USING is a table reference and may be a join chain. The plan
        // walk indexes that chain by this array, so the array has to hold every filter of the
        // chain, not only the first source and the target. The reference passes a two-element
        // array here, which is why its own joined-source MERGE fails with an index error.
        List<TableFilter> filterList = [];
        sourceTableFilter.Visit(filterList.Add);
        TableFilter[] filters = [.. filterList];
        PlanItem item = sourceTableFilter.GetBestPlanItem(
            GetSession(), filters, 0, new H2Sharp.Command.Query.AllColumnsForPlan(filters), isSelectCommand: false);
        sourceTableFilter.SetPlanItem(item);
        sourceTableFilter.Prepare();

        bool hasFinalNotMatched = false, hasFinalMatched = false;
        for (int i = 0; i < when.Count; i++)
        {
            When w = when[i];
            if (!w.Prepare(GetSession()))
            {
                when.RemoveAt(i--);
            }
            else if (w is WhenNotMatched)
            {
                if (hasFinalNotMatched)
                {
                    when.RemoveAt(i--);
                }
                else if (w.AndCondition is null)
                {
                    hasFinalNotMatched = true;
                }
            }
            else
            {
                if (hasFinalMatched)
                {
                    when.RemoveAt(i--);
                }
                else if (w.AndCondition is null)
                {
                    hasFinalMatched = true;
                }
            }
        }
    }

    /// <inheritdoc/>
    public override int GetCommandType() => CommandInterface.Merge;

    /// <inheritdoc/>
    public override string GetStatementName() => "MERGE";

    /// <inheritdoc/>
    public override long GetRowCount() => 0;

    /// <inheritdoc/>
    /// <remarks>
    /// Not ported, for the reason UPDATE gives: the reference collects the table objects, and a
    /// table is not a <see cref="DbObject"/> in the port yet, so there is nothing to collect.
    /// </remarks>
    public override void CollectDependencies(HashSet<DbObject> dependencies)
        => throw new TODOException("MergeUsing.collectDependencies: a table is not a DbObject yet");

    /// <inheritdoc/>
    public override StringBuilder GetPlanSql(StringBuilder builder, int sqlFlags)
    {
        targetTableFilter.GetPlanSql(builder.Append("MERGE INTO "), isJoin: false, sqlFlags);
        sourceTableFilter.GetPlanSql(builder.Append('\n').Append("USING "), isJoin: false, sqlFlags);
        _ = onCondition.GetSql(builder.Append('\n').Append("ON "), sqlFlags);
        foreach (When w in when)
        {
            _ = w.GetSql(builder.Append('\n'), sqlFlags);
        }

        return builder;
    }

    /// <summary>
    /// Abstract WHEN clause of the MERGE statement.
    /// </summary>
    /// <remarks>
    /// The reference declares these as inner classes of the statement, so they read its target
    /// and source filters for free. C# nested classes do not capture the outer instance, so it
    /// arrives as a constructor argument — the same arrangement the port's other nested classes
    /// use.
    /// </remarks>
    public abstract class When
    {
        /// <summary>
        /// The statement this clause belongs to.
        /// </summary>
        protected readonly MergeUsing Owner;

        /// <summary>
        /// The AND condition of the clause, or null.
        /// </summary>
        internal Expression? AndCondition;

        /// <summary>
        /// Creates the clause.
        /// </summary>
        /// <param name="owner">the statement the clause belongs to</param>
        protected When(MergeUsing owner) => Owner = owner;

        /// <summary>
        /// Refuses a read-only database: every WHEN clause of a MERGE USING writes the target
        /// table, and the reference's checkRights asks each clause's own table right, whose
        /// non-SELECT path runs the write check before the admin bypass.
        /// </summary>
        internal void CheckWritingAllowed()
            => Owner.targetTableFilter.GetTable()!.CheckWritingAllowed();

        /// <summary>
        /// Sets the AND condition.
        /// </summary>
        /// <param name="andCondition">the condition</param>
        public void SetAndCondition(Expression? andCondition) => AndCondition = andCondition;

        /// <summary>
        /// Merges the rows.
        /// </summary>
        /// <param name="session">the session</param>
        /// <param name="deltaChangeCollector">where the changed rows go, or null</param>
        /// <param name="deltaChangeCollectionMode">what to collect, or null for none</param>
        internal abstract void Merge(
            SessionLocal session,
            ResultTarget? deltaChangeCollector,
            Tables.DataChangeDeltaTable.ResultOption? deltaChangeCollectionMode);

        /// <summary>
        /// The trigger mask this clause contributes, as the reference's evaluateTriggerMasks.
        /// </summary>
        internal abstract int EvaluateTriggerMasks();

        /// <summary>
        /// Prepares the clause.
        /// </summary>
        /// <param name="session">the session</param>
        /// <returns>false when the clause may be removed</returns>
        internal virtual bool Prepare(SessionLocal session)
        {
            if (AndCondition is not null)
            {
                AndCondition.MapColumns(Owner.targetTableFilter, 0, Expression.MapInitial);
                foreach (TableFilter source in Owner.GetSourceFilters())
                {
                    AndCondition.MapColumns(source, 0, Expression.MapInitial);
                }

                AndCondition = AndCondition.Optimize(session);
                if (AndCondition.IsConstant())
                {
                    if (AndCondition.GetBooleanValue(session))
                    {
                        AndCondition = null;
                    }
                    else
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Collects the objects this clause depends on.
        /// </summary>
        /// <param name="visitor">the visitor</param>
        internal virtual void CollectDependencies(ExpressionVisitor visitor)
        {
            if (AndCondition is not null)
            {
                _ = AndCondition.IsEverything(visitor);
            }
        }

        /// <summary>
        /// Appends the clause's SQL to the builder.
        /// </summary>
        /// <param name="builder">the builder</param>
        /// <param name="sqlFlags">the formatting flags</param>
        /// <returns>the builder</returns>
        internal virtual StringBuilder GetSql(StringBuilder builder, int sqlFlags)
        {
            _ = builder.Append("WHEN ");
            if (this is WhenNotMatched)
            {
                _ = builder.Append("NOT ");
            }

            _ = builder.Append("MATCHED");
            if (AndCondition is not null)
            {
                _ = AndCondition.GetUnenclosedSql(builder.Append(" AND "), sqlFlags);
            }

            return builder.Append(" THEN ");
        }

        /// <inheritdoc/>
        public override string ToString() => GetSql(new StringBuilder(), HasSql.DefaultSqlFlags).ToString();
    }

    /// <summary>
    /// WHEN MATCHED THEN DELETE.
    /// </summary>
    public sealed class WhenMatchedThenDelete : When
    {
        /// <summary>
        /// Creates the clause.
        /// </summary>
        /// <param name="owner">the statement the clause belongs to</param>
        public WhenMatchedThenDelete(MergeUsing owner)
            : base(owner)
        {
        }

        internal override int EvaluateTriggerMasks() => (int)H2TriggerEvent.Delete;

        internal override void Merge(
            SessionLocal session,
            ResultTarget? deltaChangeCollector,
            Tables.DataChangeDeltaTable.ResultOption? deltaChangeCollectionMode)
        {
            Table table = Owner.targetTableFilter.GetTable()!;
            Row row = Owner.targetTableFilter.Get()!;
            if (deltaChangeCollectionMode == Tables.DataChangeDeltaTable.ResultOption.OLD)
            {
                deltaChangeCollector?.AddRow(row.GetValueList());
            }

            // The reference fires the row triggers around the delete; the port has none.
            if (!table.FireRow() || !table.FireBeforeRow(session, row, null))
            {
                table.RemoveRow(session, row.GetKey());
                table.FireAfterRow(session, row, null, rollback: false);
            }
        }

        /// <summary>
        /// Appends the clause's SQL to the builder.
        /// </summary>
        /// <param name="builder">the builder</param>
        /// <param name="sqlFlags">the formatting flags</param>
        /// <returns>the builder</returns>
        internal override StringBuilder GetSql(StringBuilder builder, int sqlFlags)
            => base.GetSql(builder, sqlFlags).Append("DELETE");

        /// <inheritdoc/>
        public override string ToString() => GetSql(new StringBuilder(), HasSql.DefaultSqlFlags).ToString();
    }

    /// <summary>
    /// WHEN MATCHED THEN UPDATE.
    /// </summary>
    public sealed class WhenMatchedThenUpdate : When
    {
        private SetClauseList? setClauseList;

        /// <summary>
        /// Creates the clause.
        /// </summary>
        /// <param name="owner">the statement the clause belongs to</param>
        public WhenMatchedThenUpdate(MergeUsing owner)
            : base(owner)
        {
        }

        internal override int EvaluateTriggerMasks() => (int)H2TriggerEvent.Update;

        /// <summary>
        /// Sets the assignments.
        /// </summary>
        /// <param name="setClauseList">the assignments</param>
        public void SetSetClauseList(SetClauseList setClauseList) => this.setClauseList = setClauseList;

        internal override void Merge(
            SessionLocal session,
            ResultTarget? deltaChangeCollector,
            Tables.DataChangeDeltaTable.ResultOption? deltaChangeCollectionMode)
        {
            Table table = Owner.targetTableFilter.GetTable()!;
            Row oldRow = Owner.targetTableFilter.Get()!;

            // The reference builds a LocalResult of old/new pairs and lets UPDATE write them in
            // one batch. The port's UPDATE writes one row at a time, so the pair is built and
            // written here, one row at a time, with the same result.
            Row newRow = (setClauseList
                ?? throw DbException.GetInternalError("MERGE ... UPDATE without assignments"))
                .PrepareUpdate(session, oldRow);
            if (deltaChangeCollectionMode == Tables.DataChangeDeltaTable.ResultOption.OLD)
            {
                deltaChangeCollector?.AddRow(oldRow.GetValueList());
            }
            else if (deltaChangeCollectionMode == Tables.DataChangeDeltaTable.ResultOption.NEW)
            {
                deltaChangeCollector?.AddRow([.. newRow.GetValueList()]);
            }

            // One pair through the batch, as in the reference's Update.doUpdate: the pair the
            // fire refused is not written, and a new key moves the row.
            List<(Row OldRow, Row NewRow)> staged = [];
            if (!table.FireRow() || !table.FireBeforeRow(session, oldRow, newRow))
            {
                staged.Add((oldRow, newRow));
            }

            if (deltaChangeCollectionMode == Tables.DataChangeDeltaTable.ResultOption.FINAL)
            {
                deltaChangeCollector?.AddRow(newRow.GetValueList());
            }

            table.UpdateRows(session, staged);
            foreach ((Row writtenOld, Row writtenNew) in staged)
            {
                table.FireAfterRow(session, writtenOld, writtenNew, rollback: false);
            }
        }

        internal override bool Prepare(SessionLocal session)
        {
            bool result = base.Prepare(session);
            (setClauseList ?? throw DbException.GetInternalError("MERGE ... UPDATE without assignments"))
                .MapColumns(session, Owner.targetTableFilter, Owner.GetSourceFilters());
            return result;
        }

        internal override void CollectDependencies(ExpressionVisitor visitor)
        {
            base.CollectDependencies(visitor);
            _ = setClauseList!.IsEverything(visitor);
        }

        /// <summary>
        /// Appends the clause's SQL to the builder.
        /// </summary>
        /// <param name="builder">the builder</param>
        /// <param name="sqlFlags">the formatting flags</param>
        /// <returns>the builder</returns>
        internal override StringBuilder GetSql(StringBuilder builder, int sqlFlags)
            => setClauseList is null
                ? base.GetSql(builder, sqlFlags).Append("UPDATE")
                : setClauseList.GetSql(base.GetSql(builder, sqlFlags).Append("UPDATE"), sqlFlags);

        /// <inheritdoc/>
        public override string ToString() => GetSql(new StringBuilder(), HasSql.DefaultSqlFlags).ToString();
    }

    /// <summary>
    /// WHEN NOT MATCHED THEN INSERT.
    /// </summary>
    public sealed class WhenNotMatched : When
    {
        private Column[]? columns;

        private readonly bool? overridingSystem;

        private readonly Expression[] values;

        /// <summary>
        /// Creates the clause.
        /// </summary>
        /// <param name="owner">the statement the clause belongs to</param>
        /// <param name="columns">the columns, or null for all of them</param>
        /// <param name="overridingSystem">whether the values override what the system
        /// generates, or null when the statement said nothing</param>
        /// <param name="values">the values</param>
        public WhenNotMatched(
            MergeUsing owner, Column[]? columns, bool? overridingSystem, Expression[] values)
            : base(owner)
        {
            this.columns = columns;
            this.overridingSystem = overridingSystem;
            this.values = values;
        }

        internal override int EvaluateTriggerMasks() => (int)H2TriggerEvent.Insert;

        internal override void Merge(
            SessionLocal session,
            ResultTarget? deltaChangeCollector,
            Tables.DataChangeDeltaTable.ResultOption? deltaChangeCollectionMode)
        {
            Table table = Owner.targetTableFilter.GetTable()!;
            Row newRow = table.GetTemplateRow();
            Column[] targetColumns = columns!;
            for (int i = 0; i < targetColumns.Length; i++)
            {
                Column c = targetColumns[i];
                Expression e = values[i];
                if (!ReferenceEquals(e, ValueExpression.Default))
                {
                    try
                    {
                        newRow.SetValue(c.GetColumnId(), e.GetValue(session));
                    }
                    catch (H2SharpException ex)
                    {
                        throw DbException.AddSql(ex, "INSERT -- "
                            + Expression.WriteExpressions(
                                new StringBuilder(), values, HasSql.DefaultSqlFlags).ToString());
                    }
                }
            }

            table.ConvertInsertRow(session, newRow, overridingSystem);
            if (deltaChangeCollectionMode == Tables.DataChangeDeltaTable.ResultOption.NEW)
            {
                deltaChangeCollector?.AddRow([.. newRow.GetValueList()]);
            }

            if (!table.FireBeforeRow(session, null, newRow))
            {
                _ = table.AddRow(session, newRow);
                table.FireAfterRow(session, null, newRow, rollback: false);
            }

            Tables.DataChangeDeltaTable.CollectForInsert(
                session, table, deltaChangeCollector, deltaChangeCollectionMode, newRow);
        }

        internal override bool Prepare(SessionLocal session)
        {
            bool result = base.Prepare(session);
            Table targetTable = Owner.targetTableFilter.GetTable()!;

            // As in the reference's MergeUsing.Insert.prepare: an INSERT without a column list
            // takes the table's visible columns, so invisible ones are not counted against it.
            columns ??= targetTable.GetVisibleColumns();
            if (values.Length != columns.Length)
            {
                throw DbException.Get(ErrorCode.ColumnCountDoesNotMatch);
            }

            for (int i = 0; i < values.Length; i++)
            {
                Expression e = values[i];
                e.MapColumns(Owner.targetTableFilter, 0, Expression.MapInitial);
                foreach (TableFilter source in Owner.GetSourceFilters())
                {
                    e.MapColumns(source, 0, Expression.MapInitial);
                }

                e = e.Optimize(session);
                if (e is Parameter parameter)
                {
                    parameter.SetColumn(columns[i]);
                }

                values[i] = e;
            }

            return result;
        }

        internal override void CollectDependencies(ExpressionVisitor visitor)
        {
            base.CollectDependencies(visitor);
            foreach (Expression e in values)
            {
                _ = e.IsEverything(visitor);
            }
        }

        /// <summary>
        /// Appends the clause's SQL to the builder.
        /// </summary>
        /// <param name="builder">the builder</param>
        /// <param name="sqlFlags">the formatting flags</param>
        /// <returns>the builder</returns>
        internal override StringBuilder GetSql(StringBuilder builder, int sqlFlags)
        {
            _ = base.GetSql(builder, sqlFlags).Append("INSERT (");
            _ = Column.WriteColumns(builder, columns!, sqlFlags).Append(")\nVALUES (");
            return Expression.WriteExpressions(builder, values, sqlFlags).Append(')');
        }

        /// <inheritdoc/>
        public override string ToString() => GetSql(new StringBuilder(), HasSql.DefaultSqlFlags).ToString();
    }
}
