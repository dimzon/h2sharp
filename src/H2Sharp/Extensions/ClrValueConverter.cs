/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Value conversion for host-provided scalar functions.
 */
using System;
using System.Text.Json;
using H2Sharp.Data;
using H2Sharp.Message;
using H2Sharp.Values;

namespace H2Sharp.Extensions;

/// <summary>
/// Converts between the engine's <see cref="Value"/> and the CLR types of a registered UDF.
/// </summary>
internal static class ClrValueConverter
{
    internal static TypeInfo GetTypeInfo(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(bool)) return TypeInfo.TypeBoolean;
        if (type == typeof(byte)) return TypeInfo.TypeSmallint;
        if (type == typeof(sbyte)) return TypeInfo.TypeTinyint;
        if (type == typeof(short)) return TypeInfo.TypeSmallint;
        if (type == typeof(ushort)) return TypeInfo.TypeInteger;
        if (type == typeof(int)) return TypeInfo.TypeInteger;
        if (type == typeof(uint)) return TypeInfo.TypeBigint;
        if (type == typeof(long)) return TypeInfo.TypeBigint;
        if (type == typeof(ulong)) return TypeInfo.TypeNumericBigint;
        if (type == typeof(float)) return TypeInfo.TypeReal;
        if (type == typeof(double)) return TypeInfo.TypeDouble;
        if (type == typeof(decimal)) return TypeInfo.TypeNumericFloatingPoint;
        if (type == typeof(char)) return TypeInfo.TypeChar;
        if (type == typeof(string)) return TypeInfo.TypeVarchar;
        if (type == typeof(byte[])) return TypeInfo.TypeVarbinary;
        if (type == typeof(Guid)) return TypeInfo.TypeUuid;
        if (type == typeof(DateTime)) return TypeInfo.TypeTimestamp;
        if (type == typeof(DateTimeOffset)) return TypeInfo.TypeTimestampTz;
        if (type == typeof(DateOnly)) return TypeInfo.TypeDate;
        if (type == typeof(TimeOnly)) return TypeInfo.TypeTime;
        if (type == typeof(TimeSpan)) return TypeInfo.TypeIntervalDayToSecond;
        if (type == typeof(JsonElement)) return TypeInfo.TypeJson;
        // A one-dimensional CLR array is an SQL ARRAY of its element type. A byte[] stays
        // VARBINARY above, because that is what it means everywhere else in the reader.
        if (type.IsArray && type.GetArrayRank() == 1)
        {
            return new TypeInfo(Value.Array, -1L, -1, GetTypeInfo(type.GetElementType()!));
        }

        throw new TODOException(
            "IH2Extensions.RegisterUdf: the CLR type " + type.Name + " has no SQL value mapping yet");
    }

    internal static bool IsNullable(Type type)
        => !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;

    internal static object? FromValue(Value value, Type target)
    {
        Type underlying = Nullable.GetUnderlyingType(target) ?? target;
        if (value is ValueNull && Nullable.GetUnderlyingType(target) is not null)
        {
            return null;
        }

        if (underlying == typeof(bool)) return value.GetBoolean();
        if (underlying == typeof(byte)) return checked((byte)value.GetInt());
        if (underlying == typeof(sbyte)) return checked((sbyte)value.GetInt());
        if (underlying == typeof(short)) return checked((short)value.GetInt());
        if (underlying == typeof(ushort)) return checked((ushort)value.GetInt());
        if (underlying == typeof(int)) return value.GetInt();
        if (underlying == typeof(uint)) return checked((uint)value.GetLong());
        if (underlying == typeof(long)) return value.GetLong();
        if (underlying == typeof(ulong)) return checked((ulong)value.GetBigInteger());
        if (underlying == typeof(float)) return value.GetFloat();
        if (underlying == typeof(double)) return value.GetDouble();
        if (underlying == typeof(decimal)) return H2ValueMapper.ToDecimal(value);
        if (underlying == typeof(char))
        {
            string? s = value.GetString();
            if (s is null || s.Length != 1)
            {
                throw DbException.GetInvalidValueException("CHAR argument", value);
            }

            return s[0];
        }

        if (underlying == typeof(string)) return value.GetString();
        if (underlying == typeof(byte[])) return value.GetBytes();
        if (underlying == typeof(JsonElement))
        {
            if (value is ValueNull)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(value.GetString()!);
            return document.RootElement.Clone();
        }

        if (underlying == typeof(Guid))
        {
            ValueUuid uuid = (ValueUuid)value.ConvertToType(TypeInfo.TypeUuid);
            return uuid.GetUuid();
        }

        if (underlying == typeof(DateTime))
        {
            return H2ValueMapper.ToObject(value.ConvertToType(TypeInfo.TypeTimestamp));
        }

        if (underlying == typeof(DateTimeOffset))
        {
            return H2ValueMapper.ToObject(value.ConvertToType(TypeInfo.TypeTimestampTz));
        }

        if (underlying == typeof(DateOnly))
        {
            return DateOnly.FromDateTime(
                (DateTime)H2ValueMapper.ToObject(value.ConvertToType(TypeInfo.TypeDate))!);
        }

        if (underlying == typeof(TimeOnly))
        {
            // The connection may project TIME as TimeSpan (the default) or DateTime.
            object time = H2ValueMapper.ToObject(value.ConvertToType(TypeInfo.TypeTime))!;
            return time is TimeSpan span
                ? TimeOnly.FromTimeSpan(span)
                : TimeOnly.FromDateTime((DateTime)time);
        }

        if (underlying == typeof(TimeSpan))
        {
            return H2ValueMapper.ToObject(value.ConvertToType(TypeInfo.TypeIntervalDayToSecond));
        }

        if (underlying.IsArray && underlying.GetArrayRank() == 1 && value is ValueArray array)
        {
            return H2ValueMapper.ToArrayObject(array, underlying);
        }

        throw new TODOException(
            "IH2Extensions.RegisterUdf: the CLR type " + target.Name + " has no SQL value mapping yet");
    }

    internal static Value ToValue(object? value) => H2ValueMapper.ToValue(value, dbType: null);
}
