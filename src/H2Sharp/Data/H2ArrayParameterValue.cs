/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 * Ported from none (new file, no Java counterpart).
 *
 * An approved .NET adaptation, like H2JsonParameterValue: ADO.NET has no target type on a
 * parameter, so an array value needs an explicit CLR element type instead of a DbType guess.
 * The engine's TypeInfo stays inside the engine; only a CLR Type crosses this boundary.
 */
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace H2Sharp.Data;

/// <summary>
///     A parameter value that is an SQL ARRAY with a known element type.
/// </summary>
public abstract class H2ArrayParameterValue
{
    /// <summary>The CLR type of every array element.</summary>
    public abstract Type ElementClrType { get; }

    /// <summary>The elements, in order.</summary>
    public abstract IEnumerable<object?> Values { get; }

    /// <summary>Creates an array value for a CLR element type.</summary>
    public static H2ArrayParameterValue Create(Type elementType, IEnumerable values)
        => new Typed(elementType, values);

    /// <summary>Creates an array value with a compile-time element type.</summary>
    public static H2ArrayParameterValue Create<T>(IEnumerable<T> values)
        => new Typed<T>(values);

    private sealed class Typed(Type elementType, IEnumerable values) : H2ArrayParameterValue
    {
        public override Type ElementClrType
            => elementType;

        public override IEnumerable<object?> Values
            => values.Cast<object?>();
    }

    private sealed class Typed<T>(IEnumerable<T> values) : H2ArrayParameterValue
    {
        public override Type ElementClrType
            => typeof(T);

        public override IEnumerable<object?> Values
            => values.Cast<object?>();
    }
}
