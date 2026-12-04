/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 * Ported from none (new file, no Java counterpart).
 *
 * A command over the provider.
 *
 * The reference reaches a caller through JdbcCommand, which wraps the same work: a command text,
 * a parameter list, and the three ways to run it. This type is that shape without the wrapper,
 * because on this side there is no driver manager and no wire protocol between the caller and
 * the session — a command holds the connection's session and hands the text to it.
 *
 * Running hands the text to the session's parser, binds the parameter values by the positions
 * the rewriter gave them, and keeps one container per statement of the text: the first answers,
 * and the rest run for effect — drained if they are queries, counted if they are updates.
 *
 * Named parameters are written "$name" and rewritten to "$N" before the text reaches the engine.
 * "@" and ":" are not parameter prefixes: the first is an H2 session variable and the second is
 * ordinary syntax (see JSON_OBJECT), so they pass through untouched.
 */
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using H2Sharp.Engine;
using H2DbException = H2Sharp.Message.DbException;

namespace H2Sharp.Data;

/// <summary>
/// A command to run against a database.
/// </summary>
public sealed class H2Command : DbCommand
{
    private string commandText = string.Empty;

    private H2Connection? connection;

    private H2Transaction? transaction;

    private readonly List<H2Parameter> parameters = [];

    /// <summary>
    /// The parameter collection, created once: the list behind it never changes identity, only
    /// contents, so one wrapper serves every access instead of garbage per statement.
    /// </summary>
    private readonly H2ParameterCollection parameterCollection;

    /// <summary>
    /// D-053: memoizes only the pure ADO.NET named-parameter rewrite for this command. Engine
    /// prepared statements and their metadata invalidation remain in SessionLocal.
    /// </summary>
    private readonly H2ParameterRewriteCache parameterRewriteCache = new();

    private int openReaders;

    /// <summary>
    /// Creates a command.
    /// </summary>
    public H2Command()
    {
        parameterCollection = new H2ParameterCollection(this, parameters);
    }

    /// <summary>
    /// Creates a command with the given text on the given connection.
    /// </summary>
    /// <param name="commandText">the command text</param>
    /// <param name="connection">the connection</param>
    public H2Command(string commandText, H2Connection connection)
        : this()
    {
        CommandText = commandText;
        DbConnection = connection;
    }

    /// <summary>
    /// Gets or sets the command text.
    /// </summary>
    /// <remarks>
    /// The base declares the setter as [AllowNull] — null means "no statement", which is the
    /// same as empty here — and an override that drops the attribute is a nullability error
    /// rather than a warning.
    /// </remarks>
    [AllowNull]
    public override string CommandText
    {
        get => commandText;
        set
        {
            // Assigning new text while a reader is open is legal: the conflict with an open
            // reader surfaces at execution, where the second-reader guard lives — the same
            // split SqlClient makes. The reference's JDBC statement goes further and closes
            // its previous result on the next execute implicitly.
            commandText = value ?? string.Empty;
        }
    }

    /// <summary>
    /// Gets or sets the connection this command runs on.
    /// </summary>
    /// <remarks>
    /// A connection of another provider is refused rather than stored: ADO.NET's public
    /// Connection property forwards here, so accepting it would hand the command to a session
    /// that has nothing to do with the statement.
    /// </remarks>
    protected override DbConnection? DbConnection
    {
        get => connection;
        set
        {
            if (openReaders > 0)
            {
                throw new InvalidOperationException("The command has an open reader");
            }

            if (value is null)
            {
                connection = null;
                return;
            }

            connection = value as H2Connection
                ?? throw new ArgumentException("The connection is not an H2Connection", nameof(value));
        }
    }

    /// <summary>
    /// Gets the connection this command runs on.
    /// </summary>
    internal H2Connection? H2Connection => connection;

    /// <summary>
    /// Gets or sets how the command is run. Only text is meaningful here, and it is the default:
    /// a stored procedure call is not a thing this provider has.
    /// </summary>
    public override CommandType CommandType { get; set; } = CommandType.Text;

    /// <summary>
    /// Gets or sets the transaction this command runs in.
    /// </summary>
    /// <remarks>
    /// Stored, not checked: a transaction of another connection refuses when the command
    /// runs, where the mistake surfaces next to the statement it would have run in.
    /// </remarks>
    protected override DbTransaction? DbTransaction
    {
        get => transaction;
        set => transaction = (H2Transaction?)value;
    }

    /// <summary>
    /// Gets or sets how long the command may take, in seconds. Zero means no limit, which is
    /// what the provider reports and what the reference does for a statement with no timeout.
    /// </summary>
    public override int CommandTimeout { get; set; }

    /// <summary>
    /// Gets or sets how a parameter without a value is treated.
    /// </summary>
    public override bool DesignTimeVisible { get; set; }

    /// <summary>
    /// Gets or sets whether the command's text is shown together with its parameters.
    /// </summary>
    public override UpdateRowSource UpdatedRowSource { get; set; }

    /// <summary>
    /// Gets the parameters of this command.
    /// </summary>
    protected override DbParameterCollection DbParameterCollection => parameterCollection;

    /// <summary>
    /// Runs the command and returns the rows it affected.
    /// </summary>
    /// <remarks>
    /// A query run this way still runs: ADO.NET answers -1 for it, and the rows it
    /// would have produced are read and dropped rather than left open underneath
    /// the caller. Of several statements, the first answers and the rest run for effect.
    /// The commands close on the way out, so the next execution finds them reusable
    /// instead of parsing again.
    /// </remarks>
    public override int ExecuteNonQuery()
    {
        List<Command.CommandContainer> containers = PrepareEngines(out Command.CommandList? lazyRemaining);
        try
        {
            long first;
            if (containers[0].IsQuery())
            {
                using Result.ResultInterface result = containers[0].ExecuteQuery(-1, 0, false);
                while (result.Next())
                {
                }

                first = -1;
            }
            else
            {
                first = containers[0].ExecuteUpdate(false).GetUpdateCount();
            }

            RunRemaining(containers);
            lazyRemaining?.ExecuteRemaining();
            return first < 0 ? -1 : Convert.ToInt32(first);
        }
        finally
        {
            CloseContainers(containers);
            lazyRemaining?.Close();
        }
    }

    /// <summary>
    /// Runs the command and returns the first column of the first row.
    /// </summary>
    public override object? ExecuteScalar()
    {
        List<Command.CommandContainer> containers = PrepareEngines(out Command.CommandList? lazyRemaining);
        H2DataFormatOptions formats = connection!.DataFormat;
        try
        {
            if (!containers[0].IsQuery())
            {
                _ = containers[0].ExecuteUpdate(false);
                RunRemaining(containers);
                lazyRemaining?.ExecuteRemaining();
                return null;
            }

            object? scalar;
            using (Result.ResultInterface result = containers[0].ExecuteQuery(1, 0, false))
            {
                if (!result.Next())
                {
                    scalar = null;
                }
                else
                {
                    Values.Value?[] row = result.CurrentRow();
                    // The result is closed before the caller sees the value, so streams and
                    // readers must be detached copies; the scalar is one value, not a cursor.
                    scalar = row.Length == 0
                        ? null
                        : H2ValueMapper.ToObject(row[0], formats, detached: true);
                }
            }

            RunRemaining(containers);
            lazyRemaining?.ExecuteRemaining();
            return scalar;
        }
        finally
        {
            CloseContainers(containers);
            lazyRemaining?.Close();
        }
    }

    /// <summary>
    /// Runs the command and returns a reader over its results.
    /// </summary>
    /// <param name="behavior">how the reader behaves</param>
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        if (openReaders > 0)
        {
            throw new InvalidOperationException("The command already has an open reader");
        }

        List<Command.CommandContainer> containers = PrepareEngines(out Command.CommandList? lazyRemaining);
        H2DataFormatOptions formats = connection!.DataFormat;
        H2DataReader reader;
        int firstQuery = 0;
        long count = -1;
        if (!containers[0].IsQuery())
        {
            // A batch starts with an update. JDBC skips its update count and every other
            // update count until the first result set, and so must the reader here: EF Core's
            // affected-count batch relies on the reader being positioned at that result set.
            count = containers[0].ExecuteUpdate(false).GetUpdateCount();
            firstQuery = 1;
            while (firstQuery < containers.Count && !containers[firstQuery].IsQuery())
            {
                count += containers[firstQuery].ExecuteUpdate(false).GetUpdateCount();
                firstQuery++;
            }
        }

        long maxrows = (behavior & CommandBehavior.SingleRow) != 0 ? 1
            : (behavior & CommandBehavior.SchemaOnly) != 0 ? 0 : -1;
        bool hasQuery = firstQuery < containers.Count && containers[firstQuery].IsQuery();
        bool moreSets = ((behavior & (CommandBehavior.SingleRow
            | CommandBehavior.SingleResult | CommandBehavior.SchemaOnly)) == 0)
            && hasQuery;

        Result.ResultInterface? result = hasQuery
            ? containers[firstQuery].ExecuteQuery(maxrows, 0, false)
            : null;
        if (result is null)
        {
            // No result set to hand over: the tail still runs for effect, with each query
            // read out rather than sent to Prepared.Update.
            RunRemaining(containers, firstQuery + 1);
            lazyRemaining?.ExecuteRemaining();
            lazyRemaining?.Close();
            reader = new H2DataReader(count, formats);
            // An update result has no rows and no result set to close; it must not keep
            // the command marked as having an open reader (H2 Statement does not either).
            return reader;
        }

        // The result sets after the first are run by H2DataReader.NextResult, not here:
        // queuing them up front would execute side effects the caller never reads.
        lazyRemaining?.ExecuteRemaining();
        List<Command.CommandContainer> remaining = moreSets
            ? containers.GetRange(firstQuery + 1, containers.Count - firstQuery - 1)
            : [];
        Action onClose = () =>
        {
            CloseContainers(containers);
            lazyRemaining?.Close();
            openReaders--;
            if ((behavior & CommandBehavior.CloseConnection) != 0)
            {
                connection?.Close();
            }
        };
        reader = new H2DataReader(result, onClose, remaining, maxrows, formats, count);

        openReaders++;
        return reader;
    }

    /// <summary>
    /// Runs the command and returns a reader over its results, asynchronously.
    /// </summary>
    /// <remarks>
    /// Synchronous underneath — the work has no I/O to await — so cancellation only
    /// refuses before it starts. File-backed runs will await for real; see OpenAsync.
    /// </remarks>
    protected override Task<DbDataReader> ExecuteDbDataReaderAsync(
        CommandBehavior behavior, CancellationToken cancellationToken)
        => SyncTask.Run(
            (command: this, behavior),
            static state => state.command.ExecuteDbDataReader(state.behavior),
            cancellationToken);

    /// <summary>
    /// Runs the command and returns the rows it affected, asynchronously.
    /// </summary>
    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
        => SyncTask.Run(this, static command => command.ExecuteNonQuery(), cancellationToken);

    /// <summary>
    /// Runs the command and returns the first column of the first row, asynchronously.
    /// </summary>
    public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
        => SyncTask.Run(this, static command => command.ExecuteScalar(), cancellationToken);

    /// <summary>
    /// Prepares the command.
    /// </summary>
    /// <remarks>
    /// There is no server round trip to prepare for — the statement is parsed when it runs —
    /// but the states that cannot run are refused here rather than at the run: no connection,
    /// a closed one, and no text are mistakes in the call, and running would fail on them
    /// further from where they were made.
    /// </remarks>
    public override void Prepare()
    {
        _ = CheckRunnableState();
    }

    /// <summary>
    /// Cancels the command.
    /// </summary>
    /// <remarks>
    /// Forwards to the session, as the reference's statement cancel reaches the
    /// session's deadline: the running statement aborts at its next checkpoint.
    /// </remarks>
    public override void Cancel()
    {
        connection?.Session?.Cancel();
    }

    /// <summary>
    /// Runs this command once per parameter set, as one engine batch.
    /// </summary>
    /// <param name="parameterSets">the parameter sets, one run each</param>
    /// <returns>the batch result</returns>
    internal H2Sharp.Result.BatchResult ExecuteBatch(IReadOnlyList<object?[]> parameterSets)
    {
        SessionLocal current = CheckRunnableState();
        List<Command.CommandContainer> containers = PrepareEngines(out Command.CommandList? lazyRemaining);
        try
        {
            List<Values.Value?[]> engineSets = new(parameterSets.Count);
            foreach (object?[] set in parameterSets)
            {
                Values.Value?[] values = new Values.Value?[set.Length];
                for (int i = 0; i < set.Length; i++)
                {
                    values[i] = H2ValueMapper.ToValue(set[i], null, current.CastDataProvider, current.GetDataHandler());
                }

                engineSets.Add(values);
            }

            H2Sharp.Result.BatchResult result = containers[0].ExecuteBatchUpdate(engineSets, null!);
            RunRemaining(containers);
            lazyRemaining?.ExecuteRemaining();
            return result;
        }
        finally
        {
            CloseContainers(containers);
            lazyRemaining?.Close();
        }
    }

    /// <summary>
    /// Creates a new parameter for this command.
    /// </summary>
    protected override DbParameter CreateDbParameter()
    {
        return new H2Parameter();
    }

    /// <summary>
    /// Runs every container after the first for effect: a query drains, an update counts.
    /// </summary>
    /// <param name="containers">the containers of one execution</param>
    /// <summary>
    /// Executes every container from <paramref name="start"/> on for effect: updates run as
    /// updates, queries run and are read out so no tail reaches Prepared.Update.
    /// </summary>
    private static void RunRemaining(List<Command.CommandContainer> containers, int start = 1)
    {
        for (int i = start; i < containers.Count; i++)
        {
            Command.CommandContainer container = containers[i];
            if (container.IsQuery())
            {
                using Result.ResultInterface rest = container.ExecuteQuery(-1, 0, false);
                while (rest.Next())
                {
                }
            }
            else
            {
                _ = container.ExecuteUpdate(false);
            }
        }
    }

    /// <summary>
    /// Refuses the states in which the command cannot run and returns the session it runs on.
    /// </summary>
    /// <returns>the open session</returns>
    private SessionLocal CheckRunnableState()
    {
        SessionLocal? current = connection?.Session;
        if (current is null)
        {
            throw new InvalidOperationException("The connection is not open");
        }

        if (commandText.Length == 0)
        {
            throw new InvalidOperationException("The command text is empty");
        }

        return current;
    }

    /// <summary>
    /// Closes every container of one execution, returning them to the cache.
    /// </summary>
    /// <param name="containers">the containers that ran</param>
    private static void CloseContainers(List<Command.CommandContainer> containers)
    {
        foreach (Command.CommandContainer container in containers)
        {
            container.Close();
        }
    }

    /// <summary>
    /// Prepares the text, binds the values, and hands back the running commands: one per
    /// statement the text holds.
    /// </summary>
    /// <remarks>
    /// The engine knows "?", "?N" and "$N"; "$name" is rewritten to "$N" before the text
    /// reaches it, and the values are bound by the positions they took. A placeholder with no
    /// value is refused here rather than read as NULL there: NULL is a value the caller could
    /// have meant, a missing one is a mistake in the call. Parameters are numbered across the
    /// whole text, and every container of one parse shares the same list, so one pass binds
    /// every statement of it.
    /// </remarks>
    /// <returns>the prepared containers, in order</returns>
    private List<Command.CommandContainer> PrepareEngines(out Command.CommandList? lazyRemaining)
    {
        SessionLocal current = CheckRunnableState();
        H2Connection owner = connection!;

        string text = commandText;
        H2ParameterRewritePlan? rewritePlan = null;
        if (parameters.Count > 0 || commandText.AsSpan().IndexOf('$') >= 0)
        {
            rewritePlan = parameterRewriteCache.GetOrCreate(commandText, parameterCollection, current);
            text = rewritePlan.RewrittenText;
        }

        if (owner.IsSessionContextConnection)
        {
            if (transaction is not null)
            {
                throw new InvalidOperationException(
                    "The session context connection is bound to the current transaction;"
                    + " the transaction cannot be changed");
            }
        }
        else
        {
            if (owner.CurrentTransaction is not null && transaction is null)
            {
                throw new InvalidOperationException("The connection has an open transaction");
            }

            if (transaction is not null && !ReferenceEquals(transaction.OwningConnection, owner))
            {
                throw new InvalidOperationException("The transaction belongs to another connection");
            }
        }

        // The reference executes an empty statement as a no-op (false, update count 0)
        // rather than refusing it: whitespace and bare semicolons hold no statement.
        if (text.Trim().Trim(';').Length == 0)
        {
            lazyRemaining = null;
            return [new Command.CommandContainer(current, text, new Command.Dml.NoOperation(current))];
        }

        H2Sharp.Command.CommandInterface command;
        try
        {
            try
            {
                command = current.PrepareCommand(text);
            }
            catch (H2SharpException e)
                when (e.H2ErrorCode == H2Sharp.Api.ErrorCode.UnknownDataType1 && rewritePlan is not null)
            {
                // ADO.NET knows the parameter values before the command runs, and a derived
                // table may project one. The reference's JDBC binds after prepare and refuses
                // such a column as unknown; the ADO layer can do better and retry the parse
                // with the bound values. Parameters without a value stay unset, so a command
                // that never supplied one still fails with UnknownDataType1 as the reference.
                command = new Command.Parser(current).PrepareCommand(
                    text, CreateSuppliedParameters(current, rewritePlan, parameters));
            }
        }
        catch (H2SharpException e)
        {
            // The embedder's trace listener is the replacement for the reference's trace
            // file: a statement that fails to prepare is the case the file would have
            // recorded. The session and database exist here, so the trace is reachable.
            current.GetDatabase().GetTrace(H2Sharp.Message.Trace.Command.ToString())
                .Error(e, "statement failed");
            throw;
        }

        List<Command.CommandContainer> containers;
        if (command is Command.CommandList list)
        {
            containers = [.. list.GetCommands()];
            lazyRemaining = list;
        }
        else if (command is Command.CommandContainer container)
        {
            containers = [container];
            lazyRemaining = null;
        }
        else
        {
            throw new InvalidOperationException("The statement is not a runnable command");
        }

        if (owner.IsSessionContextConnection)
        {
            CheckSessionContextCommands(containers);
        }

        List<Expressions.Parameter>? engineParameters = containers[0].GetParameterList();
        if (engineParameters is not null)
        {
            foreach (Expressions.Parameter parameter in engineParameters)
            {
                int index = parameter.GetIndex();
                int sourceIndex = rewritePlan is not null && index >= 0 && index < rewritePlan.SourceIndexes.Length
                    ? rewritePlan.SourceIndexes[index]
                    : -1;
                int elementIndex = rewritePlan is not null && index >= 0 && index < rewritePlan.ElementIndexes.Length
                    ? rewritePlan.ElementIndexes[index]
                    : -1;
                if (sourceIndex < 0)
                {
                    // No value was supplied for this parameter at all: leave it unset, as
                    // the reference does. Reading it fails with ParameterNotSet1, unless
                    // the statement never reads it (a plain EXPLAIN, a stored view query).
                    continue;
                }

                H2Parameter source = (H2Parameter)parameters[sourceIndex];
                object? value = source.Value;
                if (value is null)
                {
                    throw new InvalidOperationException(
                        "Parameter '" + source.ParameterName + "' has no value;"
                        + " use DBNull.Value for NULL");
                }

                if (elementIndex >= 0)
                {
                    // $args[n] is one scalar, not an H2 array lookup: bind the element itself.
                    value = ReadArrayElement(value, elementIndex, source.ParameterName);
                }

                // The declared type of the parameter goes with the value: a TimeSpan declared as
                // a time of day is TIME, and the same value without that declaration is an
                // INTERVAL DAY TO SECOND.
                parameter.SetValue(
                    H2ValueMapper.ToValue(value, source.DbType, current, current.GetDataHandler()), false);
            }
        }

        return containers;
    }

    /// <summary>
    /// Builds the engine parameters with the values the caller supplied, for a parse that has
    /// to know a parameter's type before the statement is prepared.
    /// </summary>
    /// <remarks>
    /// The positions are the rewritten text's, not the caller's names: the plan maps each
    /// placeholder to its source parameter, and an element of an array parameter is bound as
    /// the element, exactly as the post-parse binding does. A placeholder with no source stays
    /// unset on purpose.
    /// </remarks>
    /// <param name="current">the session</param>
    /// <param name="plan">the rewrite plan</param>
    /// <param name="parameters">the caller's parameters</param>
    /// <returns>one engine parameter per placeholder</returns>
    private static List<Expressions.Parameter> CreateSuppliedParameters(
        SessionLocal current,
        H2ParameterRewritePlan plan,
        List<H2Parameter> parameters)
    {
        ReadOnlySpan<int> sourceIndexes = plan.SourceIndexes;
        ReadOnlySpan<int> elementIndexes = plan.ElementIndexes;
        List<Expressions.Parameter> supplied = new(sourceIndexes.Length);

        for (int index = 0; index < sourceIndexes.Length; index++)
        {
            Expressions.Parameter parameter = new(index);
            int sourceIndex = sourceIndexes[index];
            if (sourceIndex >= 0 && sourceIndex < parameters.Count)
            {
                H2Parameter source = parameters[sourceIndex];
                object? value = source.Value;
                if (value is not null)
                {
                    int elementIndex = elementIndexes[index];
                    if (elementIndex >= 0)
                    {
                        value = ReadArrayElement(value, elementIndex, source.ParameterName);
                    }

                    H2Sharp.Values.Value mapped = H2ValueMapper.ToValue(
                        value, source.DbType, current, current.GetDataHandler());

                    // H2 has no typed array parameter in SQL: `?1[1]` cannot be prepared
                    // from a value any more than the reference can, and EF's named form is
                    // rewritten to a scalar before it gets here. Leave an array unset so
                    // the parse still refuses it.
                    if (mapped.GetValueType() != H2Sharp.Values.Value.Array)
                    {
                        parameter.SetValue(mapped, false);
                    }
                }
            }

            supplied.Add(parameter);
        }

        return supplied;
    }

    private static object ReadArrayElement(object value, int index, string parameterName)
    {
        object? element;
        switch (value)
        {
            case Array array:
                if (index >= array.Length)
                {
                    throw new InvalidOperationException(
                        "Array element " + (index + 1) + " of parameter '" + parameterName
                        + "' is outside its bounds");
                }

                element = array.GetValue(index);
                break;
            case IList list:
                if (index >= list.Count)
                {
                    throw new InvalidOperationException(
                        "Array element " + (index + 1) + " of parameter '" + parameterName
                        + "' is outside its bounds");
                }

                element = list[index];
                break;
            case IEnumerable sequence:
                element = null;
                int cursor = 0;
                foreach (object? item in sequence)
                {
                    if (cursor++ == index)
                    {
                        element = item;
                        break;
                    }
                }

                if (cursor <= index)
                {
                    throw new InvalidOperationException(
                        "Array element " + (index + 1) + " of parameter '" + parameterName
                        + "' is outside its bounds");
                }

                break;
            default:
                throw new InvalidOperationException(
                    "Parameter '" + parameterName + "' is not an array, so element "
                    + (index + 1) + " cannot be bound");
        }

        return element ?? DBNull.Value;
    }

    /// <summary>
    /// Refuses the statements a session context connection may not run: the ones that would
    /// change the calling transaction, and the ones that cannot join it.
    /// </summary>
    /// <param name="containers">the prepared statements of the command</param>
    private static void CheckSessionContextCommands(List<Command.CommandContainer> containers)
    {
        foreach (Command.CommandContainer container in containers)
        {
            int type = container.GetCommandType();
            if (type is Command.CommandInterface.Begin or Command.CommandInterface.Commit
                or Command.CommandInterface.Rollback or Command.CommandInterface.Savepoint
                or Command.CommandInterface.RollbackToSavepoint
                or Command.CommandInterface.PrepareCommit
                or Command.CommandInterface.SetAutocommitTrue
                or Command.CommandInterface.SetAutocommitFalse)
            {
                throw new InvalidOperationException(
                    "The session context connection runs in the current transaction"
                    + " and cannot change it");
            }

            if (!container.IsTransactional())
            {
                throw new InvalidOperationException(
                    "The session context connection can only run transactional statements");
            }
        }
    }
}
