/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 * Ported from none (new file, no Java counterpart).
 *
 * Named parameters to indexed ones.
 *
 * The ADO.NET layer names a parameter "$name"; the engine understands only "?", "?N" and "$N".
 * The rewrite turns every "$name" into "$N" before the engine sees the text, so the parser and
 * the Prepared statement stay the reference's code and the name never reaches them.
 *
 * The scan is a token scan, not a text replacement. "$" is allowed inside an H2 identifier
 * ("a$b"), inside a string, a quoted name or a comment, and replacing it there would change the
 * statement. The tokenizer already knows where a parameter really begins, so this walks its
 * tokens and reads the name from the original text, preserving its case.
 *
 * Names are case-sensitive: "$id" and "$Id" are different parameters. A name that has no
 * parameter is an error rather than a silently unused placeholder.
 *
 * D-053: one command may memoize the immutable result of this pure ADO.NET rewrite. The plan
 * contains text and structural indexes only, never live parameters or values; the engine's
 * prepared-command cache remains the sole SQL command cache.
 */
using System;
using System.Collections.Generic;
using System.Text;
using H2Sharp.Command;
using H2Sharp.Engine;
using H2Sharp.Util;

namespace H2Sharp.Data;

/// <summary>
/// One immutable named-parameter rewrite and the collection indexes its engine parameters use.
/// </summary>
internal sealed class H2ParameterRewritePlan
{
    private readonly string[] parameterNames;

    private readonly int[] sourceIndexes;

    private readonly int[] elementIndexes;

    internal H2ParameterRewritePlan(
        string originalText, Mode mode, string[] parameterNames, string rewrittenText, int[] sourceIndexes,
        int[]? elementIndexes = null)
    {
        OriginalText = originalText;
        Mode = mode;
        this.parameterNames = parameterNames;
        RewrittenText = rewrittenText;
        this.sourceIndexes = sourceIndexes;
        this.elementIndexes = elementIndexes ?? CreateNoElementIndexes(sourceIndexes.Length);
    }

    internal string OriginalText { get; }

    internal Mode Mode { get; }

    internal string RewrittenText { get; }

    internal ReadOnlySpan<int> SourceIndexes => sourceIndexes;

    /// <summary>
    /// Zero-based index into a named parameter's array value, or -1 for an ordinary parameter.
    /// </summary>
    internal ReadOnlySpan<int> ElementIndexes => elementIndexes;

    private static int[] CreateNoElementIndexes(int count)
    {
        int[] indexes = new int[count];
        Array.Fill(indexes, -1);
        return indexes;
    }

    /// <summary>
    /// Compares the live command inputs with the snapshotted key without allocating. Values and
    /// types are deliberately absent: binding reads them from the current parameter objects.
    /// </summary>
    internal bool Matches(string text, H2ParameterCollection parameters, Mode mode)
    {
        if (!ReferenceEquals(Mode, mode)
            || !string.Equals(OriginalText, text, StringComparison.Ordinal)
            || parameterNames.Length != parameters.Count)
        {
            return false;
        }

        for (int i = 0; i < parameterNames.Length; i++)
        {
            H2Parameter parameter = (H2Parameter)parameters[i];
            if (!H2ParameterCollection.NameEquals(parameter.ParameterName.AsSpan(), parameterNames[i].AsSpan()))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// A bounded, command-local memo of D-025's rewrite. It is not a prepared-command cache and does
/// not participate in database metadata invalidation.
/// </summary>
internal sealed class H2ParameterRewriteCache
{
    private H2ParameterRewritePlan? plan;

    internal H2ParameterRewritePlan GetOrCreate(
        string text, H2ParameterCollection parameters, CastDataProvider provider)
    {
        Mode mode = provider.GetMode();
        if (plan is { } current && current.Matches(text, parameters, mode))
        {
            return current;
        }

        H2ParameterRewritePlan created = H2ParameterRewriter.Rewrite(text, parameters, provider, mode);
        plan = created;
        return created;
    }
}

/// <summary>
/// Rewrites named parameters to indexed ones.
/// </summary>
internal static class H2ParameterRewriter
{
    /// <summary>
    /// Rewrites the text and records which collection slot supplies each engine parameter.
    /// </summary>
    /// <param name="text">the command text</param>
    /// <param name="parameters">the command parameters, by name</param>
    /// <param name="provider">where the tokenizer settings come from</param>
    /// <param name="mode">the immutable tokenizer mode</param>
    /// <returns>the immutable rewrite plan</returns>
    internal static H2ParameterRewritePlan Rewrite(
        string text, H2ParameterCollection parameters, CastDataProvider provider, Mode mode)
    {
        string[] parameterNames = SnapshotNames(parameters);
        if (text.AsSpan().IndexOf('$') < 0)
        {
            int[] positional = new int[parameters.Count];
            for (int i = 0; i < positional.Length; i++)
            {
                positional[i] = i;
            }

            return new H2ParameterRewritePlan(text, mode, parameterNames, text, positional);
        }

        Tokenizer tokenizer = new(
            provider, identifiersToUpper: true, identifiersToLower: false, nonKeywords: null);
        List<Token> tokens = tokenizer.Tokenize(text, false, new BitSet());

        List<(int Start, int End, int Index)> replacements = [];
        Dictionary<string, int> indexes = new(StringComparer.Ordinal);
        List<int> sourceIndexes = [];
        List<int> elementIndexes = [];
        bool hasNamed = false;
        bool hasAnonymous = false;
        bool hasExplicitIndexed = false;
        bool hasParameter = false;

        foreach (Token token in tokens)
        {
            if (token.TokenType != Token.Parameter)
            {
                continue;
            }

            hasParameter = true;
            int start = token.Start;
            char marker = text[start];

            if (marker == '?')
            {
                if (start + 1 < text.Length && text[start + 1] is >= '0' and <= '9')
                {
                    hasExplicitIndexed = true;
                }
                else
                {
                    hasAnonymous = true;
                }

                continue;
            }

            if (marker != '$')
            {
                continue;
            }

            int nameStart = start + 1;
            if (nameStart < text.Length && text[nameStart] is >= '0' and <= '9')
            {
                hasExplicitIndexed = true;
                continue;
            }

            if (nameStart >= text.Length)
            {
                throw new InvalidOperationException(
                    "A '$' parameter must have a name or an index");
            }

            int codePoint = JavaCharacter.IsHighSurrogate(text[nameStart])
                ? JavaCharacter.CodePointAt(text, nameStart)
                : text[nameStart];
            if (!JavaCharacter.IsJavaIdentifierStart(codePoint))
            {
                throw new InvalidOperationException(
                    "A '$' parameter must have a name or an index");
            }

            int nameEnd = ReadNameEnd(text, nameStart, mode);
            string name = text[nameStart..nameEnd];
            int parameterIndex = parameters.IndexOf(name);
            if (parameterIndex < 0)
            {
                throw new InvalidOperationException(
                    "No value was given for parameter '$" + name + "'");
            }

            // EF compiled queries name an array of arguments and address one element as
            // $args[1]. H2 has no positional parameter element syntax, so the bracket is
            // consumed here and the element is bound as its own scalar parameter.
            int replacementEnd = nameEnd;
            int element = -1;
            if (replacementEnd < text.Length && text[replacementEnd] == '[')
            {
                int cursor = replacementEnd + 1;
                if (cursor >= text.Length || text[cursor] is < '0' or > '9')
                {
                    throw new InvalidOperationException(
                        "An array element of parameter '$" + name + "' needs a positive index");
                }

                int number = 0;
                while (cursor < text.Length && text[cursor] is >= '0' and <= '9')
                {
                    number = number * 10 + (text[cursor] - '0');
                    cursor++;
                }

                if (number < 1 || cursor >= text.Length || text[cursor] != ']')
                {
                    throw new InvalidOperationException(
                        "An array element of parameter '$" + name + "' needs a positive index");
                }

                element = number - 1;
                replacementEnd = cursor + 1;
            }

            string key = element < 0
                ? name
                : name + "\0" + element.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!indexes.TryGetValue(key, out int index))
            {
                index = indexes.Count + 1;
                indexes.Add(key, index);
                sourceIndexes.Add(parameterIndex);
                elementIndexes.Add(element);
            }

            replacements.Add((start, replacementEnd, index));
            hasNamed = true;
        }

        if (hasNamed && (hasAnonymous || hasExplicitIndexed))
        {
            throw new InvalidOperationException(
                "Named and positional parameters cannot be mixed in one command");
        }

        if (hasNamed)
        {
            return new H2ParameterRewritePlan(
                text, mode, parameterNames, Apply(text, replacements), sourceIndexes.ToArray(),
                elementIndexes.ToArray());
        }

        int[] ordered = new int[hasParameter ? parameters.Count : 0];
        for (int i = 0; i < ordered.Length; i++)
        {
            ordered[i] = i;
        }

        return new H2ParameterRewritePlan(text, mode, parameterNames, text, ordered);
    }

    private static string[] SnapshotNames(H2ParameterCollection parameters)
    {
        string[] names = new string[parameters.Count];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = ((H2Parameter)parameters[i]).ParameterName;
        }

        return names;
    }

    private static int ReadNameEnd(string text, int start, Mode mode)
    {
        bool pound = mode.SupportPoundSymbolForColumnNames;
        int i = start;
        while (i < text.Length)
        {
            char c = text[i];
            int codePoint = JavaCharacter.IsHighSurrogate(c)
                ? JavaCharacter.CodePointAt(text, i)
                : c;
            if (!JavaCharacter.IsJavaIdentifierPart(codePoint) && !(pound && codePoint == '#'))
            {
                break;
            }

            i += JavaCharacter.CharCount(codePoint);
        }

        return i;
    }

    private static string Apply(string text, List<(int Start, int End, int Index)> replacements)
    {
        StringBuilder builder = new(text.Length);
        int position = 0;
        foreach ((int start, int end, int index) in replacements)
        {
            _ = builder.Append(text, position, start - position);
            _ = builder.Append('$').Append(index);
            position = end;
        }

        _ = builder.Append(text, position, text.Length - position);
        return builder.ToString();
    }
}
