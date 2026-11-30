/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 */
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using H2Sharp.Tests.Oracle;
using Xunit;

namespace H2Sharp.Tests;

/// <summary>
/// A differential fact against the hybrid oracle built by
/// <c>tools/oracle/build-selective-oracle.sh</c>. It runs only when
/// <c>H2SHARP_REFERENCE_ROOT</c> names the checkout whose HEAD is recorded in
/// <c>reference/H2_SELECTIVE_ORACLE_COMMIT.txt</c>.
/// </summary>
public class SelectiveJavaOracleFactAttribute : JavaOracleFactAttribute
{
    public SelectiveJavaOracleFactAttribute()
    {
        if (Skip is null && ReferenceMismatch is { } mismatch)
        {
            Skip = mismatch;
        }
    }

    internal static string? ReferenceMismatch => Mismatch.Value;

    private static readonly Lazy<string?> Mismatch = new(CheckReference);

    private static string? CheckReference()
    {
        if (JavaOracle.ReferenceRoot is not { } referenceRoot
            || JavaOracle.RepositoryRoot is not { } repositoryRoot)
        {
            return "selective oracle roots are not available";
        }

        string pinPath = Path.Combine(repositoryRoot, "reference", "H2_SELECTIVE_ORACLE_COMMIT.txt");
        if (!File.Exists(pinPath))
        {
            return "reference/H2_SELECTIVE_ORACLE_COMMIT.txt is missing";
        }

        string expected = File.ReadAllText(pinPath).Trim();
        string checkout = Directory.Exists(Path.Combine(referenceRoot, "reference", "h2", "h2", "src", "main"))
            ? Path.Combine(referenceRoot, "reference", "h2")
            : referenceRoot;

        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = checkout,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(checkout);
        start.ArgumentList.Add("rev-parse");
        // The pin is the tree of the final state: cherry-picks carry the current committer
        // date, so the commit hash differs between rebuilds and the tree is what survives.
        start.ArgumentList.Add("HEAD^{tree}");

        try
        {
            using Process? process = Process.Start(start);
            if (process is null)
            {
                return "could not start git to verify the selective oracle revision";
            }

            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(entireProcessTree: true);
                return "git timed out while verifying the selective oracle revision";
            }

            _ = stdout.GetAwaiter().GetResult();
            _ = stderr.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                return "git could not verify the selective oracle revision";
            }

            string actual = stdout.GetAwaiter().GetResult().Trim();
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                ? null
                : $"selective oracle tree is {actual}, expected {expected}";
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return "could not verify the selective oracle revision: " + e.Message;
        }
    }
}

/// <summary>Theory counterpart of <see cref="SelectiveJavaOracleFactAttribute"/>.</summary>
public sealed class SelectiveJavaOracleTheoryAttribute : TheoryAttribute
{
    public SelectiveJavaOracleTheoryAttribute()
    {
        if (JavaOracle.RequiredFailureReason is { } failure)
        {
            throw new InvalidOperationException(failure);
        }

        if (!JavaOracle.IsAvailable)
        {
            Skip = JavaOracle.SkipReason;
        }
        else if (SelectiveJavaOracleFactAttribute.ReferenceMismatch is { } mismatch)
        {
            Skip = mismatch;
        }
    }
}
