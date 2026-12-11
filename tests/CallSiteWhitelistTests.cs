using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EfCoreNPlusOneGuard;
using Microsoft.Extensions.Logging;
using Xunit;

namespace EfCoreNPlusOneGuard.Tests;

public class CallSiteWhitelistTests
{
    [Fact] public void Constructor_CreatesEmptyWhitelist() =>
        Assert.Equal(0, new CallSiteWhitelist().Count);

    [Fact] public void Add_WithValidTypeName_AddsExactEntry()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Namespace.TypeName");
        Assert.Equal(1, wl.Count);
    }

    [Fact] public void Add_WithValidTypeNameAndMethodName_AddsExactEntry()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Namespace.TypeName", "MethodName");
        Assert.Equal(1, wl.Count);
    }

    [Fact] public void Add_WithNullTypeName_Throws()
    {
        var wl = new CallSiteWhitelist();
        var ex = Assert.Throws<ArgumentNullException>(() => wl.Add(null!, null));
        Assert.Equal("typeName", ex.ParamName);
    }

    [Fact] public void Add_WithEmptyTypeName_Throws()
    {
        var wl = new CallSiteWhitelist();
        var ex = Assert.Throws<ArgumentException>(() => wl.Add(string.Empty, null));
        Assert.Equal("typeName", ex.ParamName);
    }

    [Fact] public void Add_WithWhitespaceTypeName_Throws()
    {
        var wl = new CallSiteWhitelist();
        var ex = Assert.Throws<ArgumentException>(() => wl.Add("   ", null));
        Assert.Equal("typeName", ex.ParamName);
    }

    [Fact] public void AddPattern_WithValidPattern_AddsPatternEntry()
    {
        var wl = new CallSiteWhitelist();
        wl.AddPattern("Namespace.*");
        Assert.Equal(1, wl.Count);
    }

    [Fact] public void AddPattern_WithNullPattern_Throws()
    {
        var wl = new CallSiteWhitelist();
        var ex = Assert.Throws<ArgumentNullException>(() => wl.AddPattern(null!));
        Assert.Equal("wildcardPattern", ex.ParamName);
    }

    [Fact] public void AddPattern_WithEmptyPattern_Throws()
    {
        var wl = new CallSiteWhitelist();
        var ex = Assert.Throws<ArgumentException>(() => wl.AddPattern(string.Empty));
        Assert.Equal("wildcardPattern", ex.ParamName);
    }

    [Fact] public void AddPattern_WithWhitespacePattern_Throws()
    {
        var wl = new CallSiteWhitelist();
        var ex = Assert.Throws<ArgumentException>(() => wl.AddPattern("   "));
        Assert.Equal("wildcardPattern", ex.ParamName);
    }

    [Fact] public void IsWhitelisted_WithNull_ReturnsFalse() =>
        Assert.False(new CallSiteWhitelist().IsWhitelisted(null!));

    [Fact] public void IsWhitelisted_WithEmpty_ReturnsFalse() =>
        Assert.False(new CallSiteWhitelist().IsWhitelisted(string.Empty));

    [Fact] public void IsWhitelisted_WithNonAtLine_ReturnsFalse()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Namespace.TypeName");
        Assert.False(wl.IsWhitelisted("Not a stack trace"));
    }

    [Fact] public void IsWhitelisted_WithExactTypeMatch_ReturnsTrue()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("EfCoreNPlusOneGuard.Services.MyService");
        Assert.True(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_WithExactTypeAndMethodMatch_ReturnsTrue()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("EfCoreNPlusOneGuard.Services.MyService", "GetData");
        Assert.True(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_WithExactTypeAndDifferentMethod_ReturnsFalse()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("EfCoreNPlusOneGuard.Services.MyService", "GetData");
        Assert.False(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.SaveData (at C:/file.cs:15)"));
    }

    [Fact] public void IsWhitelisted_WithExactTypeAndNullMethod_ReturnsTrue()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("EfCoreNPlusOneGuard.Services.MyService", null);
        Assert.True(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)"));
        Assert.True(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.SaveData (at C:/file.cs:15)"));
    }

    [Fact] public void IsWhitelisted_WithPatternMatch_ReturnsTrue()
    {
        var wl = new CallSiteWhitelist();
        wl.AddPattern("EfCoreNPlusOneGuard.*");
        Assert.True(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_WithPatternPartialMatch_ReturnsTrue()
    {
        var wl = new CallSiteWhitelist();
        wl.AddPattern("*.Services.*");
        Assert.True(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_WithPatternNoMatch_ReturnsFalse()
    {
        var wl = new CallSiteWhitelist();
        wl.AddPattern("EfCoreNPlusOneGuard.Controllers.*");
        Assert.False(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_WithMultipleEntries_MatchesAny()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("EfCoreNPlusOneGuard.Services.OtherService");
        wl.AddPattern("EfCoreNPlusOneGuard.*");
        Assert.True(wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_WithComplexStackTrace_ReturnsTrueWhenMatching()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("EfCoreNPlusOneGuard.Services.MyService", "GetData");
        var trace = @"at EfCoreNPlusOneGuard.Services.OtherService.Process ()
at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)
at System.Threading.Tasks.Task.<>c.b__100_0()";
        Assert.True(wl.IsWhitelisted(trace));
    }

    [Fact] public void IsWhitelisted_WithComplexStackTrace_ReturnsFalseWhenNoMatch()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("EfCoreNPlusOneGuard.Services.OtherService");
        var trace = @"at EfCoreNPlusOneGuard.Controllers.HomeController.Index ()
at Microsoft.EntityFrameworkCore.Query.Internal.QueryCompiler.ExecuteAsync()
at System.Threading.Tasks.Task.<>c.b__100_0()";
        Assert.False(wl.IsWhitelisted(trace));
    }

    [Fact] public void Clear_WithEntries_RemovesAll()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Type1");
        wl.Add("Type2");
        wl.AddPattern("Pattern*");
        Assert.Equal(3, wl.Count);
        wl.Clear();
        Assert.Equal(0, wl.Count);
    }

    [Fact] public void Clear_WithEmpty_DoesNotThrow() =>
        new CallSiteWhitelist().Clear();

    [Fact] public void Count_WithMultipleAdds_ReturnsCorrectCount()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Type1");
        wl.Add("Type2", "Method");
        wl.AddPattern("Pattern*");
        Assert.Equal(3, wl.Count);
    }

    [Fact] public async Task IsWhitelisted_WhileEntriesAreAddedConcurrently_DoesNotThrow()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Seed.Type");
        const string trace = "at Other.Namespace.Service.Run (at file.cs:1)";
        var deadline = DateTimeOffset.UtcNow.AddSeconds(1);

        var readers = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() =>
            {
                while (DateTimeOffset.UtcNow < deadline)
                    Assert.False(wl.IsWhitelisted(trace));
            }))
            .ToArray();

        var writer = Task.Run(() =>
        {
            for (var i = 0; DateTimeOffset.UtcNow < deadline; i++)
            {
                if (i % 2 == 0)
                    wl.Add($"Generated.Type{i}");
                else
                    wl.AddFingerprint($"hash{i}");
            }
        });

        // Task.WhenAll rethrows any InvalidOperationException raised by a reader or the writer.
        await Task.WhenAll(readers.Append(writer));

        Assert.True(wl.Count > 1);
    }

    [Fact] public async Task GetNeverMatchedEntries_EntryMatchedOnAnotherThread_IsNotReportedStale()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("EfCoreNPlusOneGuard.Services.MyService", "GetData");

        var matched = await Task.Run(() => wl.IsWhitelisted("at EfCoreNPlusOneGuard.Services.MyService.GetData (at C:/file.cs:10)"));

        Assert.True(matched);
        Assert.Empty(wl.GetNeverMatchedEntries());
    }

    [Fact] public void IsWhitelisted_GenericMethodFrame_MatchesArityFreeTypeAndMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", "Method");
        Assert.True(wl.IsWhitelisted("at Ns.Type`1.Method[T](T value) (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_GenericMethodWithDottedTypeArgument_MatchesMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Repo", "Load");
        Assert.True(wl.IsWhitelisted("at Ns.Repo.Load[System.String](String key) (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_NestedTypeFrame_MatchesPlusSeparatedType()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Outer+Inner", "Method");
        Assert.True(wl.IsWhitelisted("at Ns.Outer+Inner.Method () (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_NestedTypeFrame_DoesNotMatchOuterType()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Outer");
        Assert.False(wl.IsWhitelisted("at Ns.Outer+Inner.Method () (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_AsyncStateMachineFrame_MatchesOwningMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", "LoadAsync");
        Assert.True(wl.IsWhitelisted("at Ns.Type.<LoadAsync>d__5.MoveNext() (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_AsyncStateMachineInNestedType_MatchesOwningMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", "LoadAsync");
        Assert.True(wl.IsWhitelisted("at Ns.Type+<LoadAsync>d__5.MoveNext() (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_AsyncStateMachineFrame_DoesNotMatchOtherMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", "SaveAsync");
        Assert.False(wl.IsWhitelisted("at Ns.Type.<LoadAsync>d__5.MoveNext() (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_LambdaFrame_MatchesEnclosingType()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Program");
        Assert.True(wl.IsWhitelisted("at Ns.Program.<Main>b__0_0() (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_LambdaFrame_MatchesEnclosingMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Program", "Main");
        Assert.True(wl.IsWhitelisted("at Ns.Program.<Main>b__0_0() (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_LocalizedAtPrefix_ReturnsFalse()
    {
        // Limitation: only the English "at " prefix is recognized; localized runtimes are not parsed.
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type");
        Assert.False(wl.IsWhitelisted("bei Ns.Type.GetData() (bei C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_ExpiryInThePast_ReturnsFalse()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", "Method", DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.False(wl.IsWhitelisted("at Ns.Type.Method () (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_ExpiryInTheFuture_ReturnsTrue()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", "Method", DateTimeOffset.UtcNow.AddMinutes(10));
        Assert.True(wl.IsWhitelisted("at Ns.Type.Method () (at C:/file.cs:10)"));
    }

    [Fact] public void GetExpiredEntries_OneTickBeforeExpiry_DoesNotReportEntry()
    {
        var expiry = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", expiresAtUtc: expiry);
        Assert.Empty(wl.GetExpiredEntries(expiry.AddTicks(-1)));
    }

    [Fact] public void GetExpiredEntries_ExactlyAtExpiry_ReportsEntry()
    {
        var expiry = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", expiresAtUtc: expiry);
        Assert.Single(wl.GetExpiredEntries(expiry));
    }

    [Fact] public void IsWhitelisted_ExpiredMatchingEntry_IsNotMarkedMatched()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Type", "Method", DateTimeOffset.UtcNow.AddMinutes(-1));

        Assert.False(wl.IsWhitelisted("at Ns.Type.Method () (at C:/file.cs:10)"));
        Assert.Single(wl.GetNeverMatchedEntries());
    }

    [Fact] public void LogStaleEntries_MatchedEntry_IsNotReported()
    {
        var wl = new CallSiteWhitelist();
        wl.Add("Ns.Matched", "Method");
        wl.Add("Ns.Unmatched", "Method");
        Assert.True(wl.IsWhitelisted("at Ns.Matched.Method () (at C:/file.cs:10)"));

        var logger = new CapturingLogger();
        var reported = wl.LogStaleEntries(logger);

        Assert.Equal(1, reported);
        Assert.Single(logger.Messages);
        Assert.Contains("exact:Ns.Unmatched.Method", logger.Messages[0]);
    }

    [Fact] public void IsWhitelisted_PatternWithMethodWildcard_MatchesMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.AddPattern("Ns.Type.Load*");
        Assert.True(wl.IsWhitelisted("at Ns.Type.LoadAsync () (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_PatternWithMethodWildcard_DoesNotMatchOtherMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.AddPattern("Ns.Type.Load*");
        Assert.False(wl.IsWhitelisted("at Ns.Type.SaveAsync () (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_PatternWithMethodWildcard_MatchesAsyncStateMachineFrame()
    {
        var wl = new CallSiteWhitelist();
        wl.AddPattern("Ns.Type.Load*");
        Assert.True(wl.IsWhitelisted("at Ns.Type.<LoadAsync>d__5.MoveNext() (at C:/file.cs:10)"));
    }

    [Fact] public void IsWhitelisted_PatternTypeOnly_MatchesAnyMethod()
    {
        var wl = new CallSiteWhitelist();
        wl.AddPattern("Ns.Type");
        Assert.True(wl.IsWhitelisted("at Ns.Type.Anything () (at C:/file.cs:10)"));
    }

    /// <summary>
    /// Minimal <see cref="ILogger"/> that records formatted messages so tests can assert on diagnostics output.
    /// </summary>
    private sealed class CapturingLogger : ILogger
    {
        public List<string> Messages { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();

            public void Dispose()
            {
            }
        }
    }
}
