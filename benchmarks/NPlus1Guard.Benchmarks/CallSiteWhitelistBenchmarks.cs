// Copyright (c) 2026 Vladyslav Zaiets
// Licensed under the MIT License. See LICENSE in the repository root.

#nullable enable

using BenchmarkDotNet.Attributes;
using EfCoreNPlusOneGuard;

namespace EfCoreNPlusOneGuard.Benchmarks;

/// <summary>
/// Measures <see cref="CallSiteWhitelist.IsWhitelisted"/> lookups against whitelists of 10, 100
/// and 1,000 entries, for exact type/method entries and for wildcard pattern entries.
/// The matching entry is always the last one added, so every lookup scans the whole list
/// (worst case for the linear scan). The stack trace has a single frame so the numbers
/// reflect whitelist lookup cost rather than stack-trace parsing of deep traces.
/// </summary>
[MemoryDiagnoser]
public class CallSiteWhitelistBenchmarks
{
    /// <summary>Number of entries in the whitelist under test.</summary>
    [Params(10, 100, 1000)]
    public int EntryCount { get; set; }

    private CallSiteWhitelist _exactWhitelist = null!;
    private CallSiteWhitelist _patternWhitelist = null!;
    private string _exactStackTrace = null!;
    private string _patternStackTrace = null!;

    /// <summary>Builds both whitelists and verifies that each benchmark's stack trace really matches.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _exactWhitelist = new CallSiteWhitelist();
        _patternWhitelist = new CallSiteWhitelist();

        for (var i = 0; i < EntryCount; i++)
        {
            _exactWhitelist.Add($"Bench.Exact{i}", "Load");
            _patternWhitelist.AddPattern($"Bench.Pattern{i}.*");
        }

        var last = EntryCount - 1;
        _exactStackTrace = $"   at Bench.Exact{last}.Load (at Repo.cs:1)";
        _patternStackTrace = $"   at Bench.Pattern{last}.Repo.Load (at Repo.cs:1)";

        if (!_exactWhitelist.IsWhitelisted(_exactStackTrace) || !_patternWhitelist.IsWhitelisted(_patternStackTrace))
            throw new InvalidOperationException("Benchmark setup error: the stack trace does not match the whitelist.");
    }

    /// <summary>Exact type/method entry; the match is the last of <see cref="EntryCount"/> entries.</summary>
    [Benchmark]
    public bool IsWhitelisted_ExactMatch() => _exactWhitelist.IsWhitelisted(_exactStackTrace);

    /// <summary>Wildcard pattern entry; the match is the last of <see cref="EntryCount"/> entries.</summary>
    [Benchmark]
    public bool IsWhitelisted_PatternMatch() => _patternWhitelist.IsWhitelisted(_patternStackTrace);
}
