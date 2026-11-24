/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Separates repeated hashing of one immutable value from factory/cache construction. Eager
 * constructor hashing must help the former without making the latter or long strings slower.
 */
using BenchmarkDotNet.Attributes;
using H2Sharp.Values;

namespace H2Sharp.Benchmarks;

public class StringHashBench
{
    private string text = null!;

    private ValueVarchar varchar = null!;

    private ValueVarchar equalVarchar = null!;

    private ValueVarchar differentVarchar = null!;

    private ValueVarcharIgnoreCase ignoreCase = null!;

    private ValueVarcharIgnoreCase equalIgnoreCase = null!;

    private ValueVarcharIgnoreCase differentIgnoreCase = null!;

    [Params(16, 1_024, 5_000)]
    public int Length { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        char[] chars = new char[Length];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = (char)('a' + (i % 26));
        }

        text = new(chars);
        Value.ClearCache();
        varchar = (ValueVarchar)ValueVarchar.Get(text);
        Value.ClearCache();
        equalVarchar = (ValueVarchar)ValueVarchar.Get(text);
        chars[^1] = chars[^1] == 'z' ? 'y' : 'z';
        Value.ClearCache();
        differentVarchar = (ValueVarchar)ValueVarchar.Get(new(chars));

        chars[^1] = text[^1];
        Value.ClearCache();
        ignoreCase = ValueVarcharIgnoreCase.Get(text);
        Value.ClearCache();
        equalIgnoreCase = ValueVarcharIgnoreCase.Get(text);
        chars[^1] = chars[^1] == 'z' ? 'y' : 'z';
        Value.ClearCache();
        differentIgnoreCase = ValueVarcharIgnoreCase.Get(new(chars));

        // Equality in hash-based collections sees values whose hashes have already been read.
        _ = varchar.GetHashCode();
        _ = equalVarchar.GetHashCode();
        _ = differentVarchar.GetHashCode();
        _ = ignoreCase.GetHashCode();
        _ = equalIgnoreCase.GetHashCode();
        _ = differentIgnoreCase.GetHashCode();
    }

    [Benchmark]
    public int HashVarchar()
    {
        int sum = 0;
        for (int i = 0; i < 1_000; i++)
        {
            sum ^= varchar.GetHashCode();
        }

        return sum;
    }

    [Benchmark]
    public int HashVarcharIgnoreCase()
    {
        int sum = 0;
        for (int i = 0; i < 1_000; i++)
        {
            sum ^= ignoreCase.GetHashCode();
        }

        return sum;
    }

    [Benchmark]
    public int EqualsVarchar()
    {
        int sum = 0;
        for (int i = 0; i < 1_000; i++)
        {
            if (varchar.Equals(equalVarchar))
            {
                sum++;
            }
        }

        return sum;
    }

    [Benchmark]
    public int EqualsDifferentVarchar()
    {
        int sum = 0;
        for (int i = 0; i < 1_000; i++)
        {
            if (varchar.Equals(differentVarchar))
            {
                sum++;
            }
        }

        return sum;
    }

    [Benchmark]
    public int EqualsVarcharIgnoreCase()
    {
        int sum = 0;
        for (int i = 0; i < 1_000; i++)
        {
            if (ignoreCase.Equals(equalIgnoreCase))
            {
                sum++;
            }
        }

        return sum;
    }

    [Benchmark]
    public int EqualsDifferentVarcharIgnoreCase()
    {
        int sum = 0;
        for (int i = 0; i < 1_000; i++)
        {
            if (ignoreCase.Equals(differentIgnoreCase))
            {
                sum++;
            }
        }

        return sum;
    }

    [Benchmark]
    public int GetVarchar()
    {
        int sum = 0;
        for (int i = 0; i < 1_000; i++)
        {
            _ = ValueVarchar.Get(text);
            sum++;
        }

        return sum;
    }

    [Benchmark]
    public int GetVarcharIgnoreCase()
    {
        int sum = 0;
        for (int i = 0; i < 1_000; i++)
        {
            _ = ValueVarcharIgnoreCase.Get(text);
            sum++;
        }

        return sum;
    }
}
