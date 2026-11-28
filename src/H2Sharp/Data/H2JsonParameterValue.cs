/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 * Ported from none (new file, no Java counterpart).
 *
 * An approved .NET adaptation: JDBC binds a JSON value with setObject(value,
 * H2Type.JSON), which says "this string is a document, not a JSON string scalar".
 * ADO.NET has no target type on a parameter, so the caller supplies an object whose
 * only job is to hand the engine the document as UTF-8 bytes.
 */
using System;

namespace H2Sharp.Data;

/// <summary>
///     A parameter value that is a JSON document rather than a JSON string scalar.
/// </summary>
/// <remarks>
///     A plain <see cref="string" /> bound to a JSON column is a JSON string: the engine escapes
///     its quotes. Wrapping it in this type says that the text is the document itself. The engine
///     takes the bytes and calls <c>ValueJson.FromJson(byte[])</c>; the implementation decides how
///     to produce them, so no representation is forced on the caller.
/// </remarks>
public abstract class H2JsonParameterValue
{
    /// <summary>
    ///     Returns the UTF-8 encoding of the JSON document.
    /// </summary>
    /// <remarks>
    ///     Called once per parameter binding. Implementations may cache the bytes; the engine
    ///     does not retain the wrapper or mutate the returned array.
    /// </remarks>
    /// <returns>UTF-8 bytes holding one JSON document.</returns>
    public abstract byte[] GetUtf8Bytes();
}
