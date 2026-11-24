/*
 * Copyright 2004-2026 H2 Group. Multiple-Licensed under the MPL 2.0,
 * and the EPL 1.0 (https://h2database.com/html/license.html).
 * Initial Developer: H2 Group
 * Ported from org.h2.value.ValueVarchar.
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Text;
using H2Sharp.Data;
using H2Sharp.Engine;
using H2Sharp.Util;

namespace H2Sharp.Values;

/// <summary>
/// Implementation of the CHARACTER VARYING data type.
/// </summary>
public sealed class ValueVarchar : ValueStringBase
{
    /// <summary>
    /// Empty string. Should not be used in places where empty string can be
    /// treated as <c>NULL</c> depending on database mode.
    /// </summary>
    public static readonly ValueVarchar Empty = new("");

    private readonly int hash;

    private ValueVarchar(string value)
        : base(value)
    {
        // ValueVarchar is immutable. Precompute the hash exactly for the objects that Value.Cache
        // is going to hash anyway; long strings and a disabled object cache keep the old on-demand
        // path so construction does not gain work it did not have before.
        if (HasEagerHash)
        {
            unchecked
            {
                int stringHash = 0;
                foreach (char c in value)
                {
                    stringHash = (31 * stringHash) + c;
                }

                hash = GetType().GetHashCode() ^ stringHash;
            }
        }
    }

    private bool HasEagerHash
        => SysProperties.ObjectCache && value.Length <= SysProperties.ObjectCacheMaxPerElementSize;

    /// <inheritdoc/>
    public override StringBuilder GetSql(StringBuilder builder, int sqlFlags)
        => Dialect.AppendVarchar(builder, this, sqlFlags);

    /// <inheritdoc/>
    public override int GetValueType() => Value.Varchar;

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        if (HasEagerHash)
        {
            return hash;
        }

        unchecked
        {
            int stringHash = 0;
            foreach (char c in value)
            {
                stringHash = (31 * stringHash) + c;
            }

            return GetType().GetHashCode() ^ stringHash;
        }
    }

    /// <inheritdoc/>
    public override bool Equals(object? other)
    {
        if (other is not ValueVarchar v)
        {
            return false;
        }

        if (ReferenceEquals(value, v.value))
        {
            return true;
        }

        // A hash mismatch proves inequality. Only use the shortcut when both immutable values
        // already carry the eagerly computed hash; otherwise keep the ordinary string compare.
        if (HasEagerHash && v.HasEagerHash && hash != v.hash)
        {
            return false;
        }

        return base.Equals(other);
    }

    /// <summary>
    /// Get or create a VARCHAR value for the given string.
    /// </summary>
    /// <param name="s">the string</param>
    /// <returns>the value</returns>
    public static Value Get(string s) => Get(s, null);

    /// <summary>
    /// Get or create a VARCHAR value for the given string.
    /// </summary>
    /// <remarks>
    /// The empty string becomes NULL when the provider's mode treats empty strings as
    /// null (Oracle), and stays empty otherwise.
    /// </remarks>
    /// <param name="s">the string</param>
    /// <param name="provider">the cast information provider, or <see langword="null"/></param>
    /// <returns>the value</returns>
    public static Value Get(string s, CastDataProvider? provider)
    {
        if (s.Length == 0)
        {
            if (provider is not null && provider.GetMode().TreatEmptyStringsAsNull)
            {
                return ValueNull.Instance;
            }

            return Empty;
        }

        ValueVarchar obj = new(StringUtils.Cache(s));
        if (s.Length > SysProperties.ObjectCacheMaxPerElementSize)
        {
            return obj;
        }

        return Cache(obj);
    }
}
