/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * Eager/memoized string hashes are only an equality shortcut: collisions must still fall through
 * to the ordinal comparison.
 */
using System.Threading.Tasks;
using H2Sharp.Values;
using Xunit;

namespace H2Sharp.Tests;

public sealed class ValueStringHashTests
{
    [Fact]
    public void EqualVarcharsShareAHashButKeepDistinctInstances()
    {
        const string Text = "equal string value";
        Value.ClearCache();
        ValueVarchar first = (ValueVarchar)ValueVarchar.Get(Text);
        Value.ClearCache();
        ValueVarchar second = (ValueVarchar)ValueVarchar.Get(Text);

        Assert.NotSame(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.True(first.Equals(second));
        Assert.True(second.Equals(first));
    }

    [Fact]
    public void VarcharHashCollisionsStillCompareTheText()
    {
        // Java's 31-based hash gives "Aa" and "BB" the same value.
        Value.ClearCache();
        ValueVarchar first = (ValueVarchar)ValueVarchar.Get("Aa");
        Value.ClearCache();
        ValueVarchar second = (ValueVarchar)ValueVarchar.Get("BB");

        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.False(first.Equals(second));
        Assert.False(second.Equals(first));
    }

    [Fact]
    public void IgnoreCaseHashCollisionsStillCompareTheText()
    {
        Value.ClearCache();
        ValueVarcharIgnoreCase first = ValueVarcharIgnoreCase.Get("0O");
        Value.ClearCache();
        ValueVarcharIgnoreCase second = ValueVarcharIgnoreCase.Get("10");

        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.False(first.Equals(second));
        Assert.False(second.Equals(first));
    }

    [Fact]
    public void IgnoreCaseEqualityAndHashRemainCaseInsensitive()
    {
        Value.ClearCache();
        ValueVarcharIgnoreCase first = ValueVarcharIgnoreCase.Get("AbC");
        Value.ClearCache();
        ValueVarcharIgnoreCase second = ValueVarcharIgnoreCase.Get("aBc");

        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.True(first.Equals(second));
        Assert.True(second.Equals(first));
    }

    [Fact]
    public void ConcurrentLazyIgnoreCaseHashingPublishesOneCompleteValue()
    {
        ValueVarcharIgnoreCase value = ValueVarcharIgnoreCase.Get(new string('x', 5_000) + "B");
        int[] hashes = new int[64];

        Parallel.For(0, hashes.Length, i => hashes[i] = value.GetHashCode());

        Assert.All(hashes, hash => Assert.Equal(hashes[0], hash));
    }

    [Fact]
    public void LongVarcharKeepsOnDemandHashingCorrect()
    {
        string text = new('x', 5_000);
        ValueVarchar first = (ValueVarchar)ValueVarchar.Get(text);
        ValueVarchar second = (ValueVarchar)ValueVarchar.Get(text);

        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.True(first.Equals(second));
    }
}
