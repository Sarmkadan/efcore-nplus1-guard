using System;
using System.IO;
using System.Linq;
using Xunit;

namespace EfCoreNPlusOneGuard.Tests;

public class GitHubAnnotationReporterTests : IDisposable
{
    private readonly TextWriter _originalError;
    private readonly StringWriter _captured = new();

    public GitHubAnnotationReporterTests()
    {
        // Console.Error is process-wide, so capture it for the lifetime of each test.
        _originalError = Console.Error;
        Console.SetError(_captured);
    }

    public void Dispose()
    {
        Console.SetError(_originalError);
        _captured.Dispose();
    }

    private string[] CapturedLines() =>
        _captured.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();

    [Fact]
    public void Report_WithMultiLineSql_EmitsSingleAnnotationLine()
    {
        var reporter = new GitHubAnnotationReporter();
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT *\nFROM Users\r\nWHERE Id = @p0",
            Count = 2,
            Severity = NPlusOneSeverity.Medium
        };

        reporter.Report(incident);

        var lines = CapturedLines();
        Assert.Single(lines);
        Assert.StartsWith("::warning::N+1 Query Detected: 2 duplicate queries", lines[0]);
        Assert.Contains("SELECT *%0AFROM Users%0D%0AWHERE Id = @p0", lines[0]);
    }

    [Fact]
    public void Report_WithPercentAndDoubleColonInSql_EscapesPercentAndKeepsText()
    {
        var reporter = new GitHubAnnotationReporter();
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT '100%' AS Pct -- a::b",
            Count = 3,
            Severity = NPlusOneSeverity.High
        };

        reporter.Report(incident);

        var lines = CapturedLines();
        Assert.Single(lines);
        Assert.StartsWith("::warning::N+1 Query Detected", lines[0]);
        Assert.Contains("SELECT '100%25' AS Pct -- a::b", lines[0]);
    }

    [Fact]
    public void Report_WithWindowsPathCallSite_EscapesColonInFileProperty()
    {
        var reporter = new GitHubAnnotationReporter(includeCallSite: true);
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT 1",
            Count = 2,
            Severity = NPlusOneSeverity.Low,
            CallSite = @"C:\src\Repo\UserRepository.cs:line 42"
        };

        reporter.Report(incident);

        var lines = CapturedLines();
        Assert.Single(lines);
        Assert.StartsWith(@"::warning file=C%3A\src\Repo\UserRepository.cs,line=42::N+1 Query Detected", lines[0]);
    }

    [Fact]
    public void Report_WithWindowsPathInStackTrace_ExtractsFileAndLine()
    {
        var reporter = new GitHubAnnotationReporter(includeStackTrace: true);
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT 1",
            Count = 2,
            Severity = NPlusOneSeverity.Low,
            StackTrace = "   at Svc.Load(Int32 id) in C:\\src\\Svc.cs:line 17\n"
        };

        reporter.Report(incident);

        var lines = CapturedLines();
        Assert.Single(lines);
        Assert.StartsWith(@"::warning file=C%3A\src\Svc.cs,line=17::N+1 Query Detected", lines[0]);
    }

    [Fact]
    public void Report_WithParenthesisedWindowsPathInStackTrace_UsesTrailingLineNumber()
    {
        var reporter = new GitHubAnnotationReporter(includeStackTrace: true);
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT 1",
            Count = 2,
            Severity = NPlusOneSeverity.Low,
            StackTrace = "   at Svc.Load(C:\\src\\Svc.cs:123)\n"
        };

        reporter.Report(incident);

        var lines = CapturedLines();
        Assert.Single(lines);
        Assert.StartsWith(@"::warning file=C%3A\src\Svc.cs,line=123::N+1 Query Detected", lines[0]);
    }

    [Fact]
    public void Report_WithNoSourceLocation_OmitsFileAndLineProperties()
    {
        var reporter = new GitHubAnnotationReporter(includeStackTrace: true, includeCallSite: true);
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT 1",
            Count = 2,
            Severity = NPlusOneSeverity.Low,
            StackTrace = string.Empty,
            CallSite = null
        };

        reporter.Report(incident);

        var lines = CapturedLines();
        Assert.Single(lines);
        Assert.StartsWith("::warning::N+1 Query Detected", lines[0]);
        Assert.DoesNotContain("file=", lines[0]);
        Assert.DoesNotContain("line=", lines[0]);
    }
}
