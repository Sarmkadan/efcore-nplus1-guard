using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace EfCoreNPlusOneGuard.Tests;

public class CsvIncidentReporterTests : IDisposable
{
    private readonly string _tempFilePath;
    private readonly CsvIncidentReporter _reporter;

    public CsvIncidentReporterTests()
    {
        // FileBasedIncidentReporter only accepts paths under the current working directory.
        _tempFilePath = Path.Combine(Directory.GetCurrentDirectory(), Guid.NewGuid().ToString("N") + ".csv");
        _reporter = new CsvIncidentReporter(_tempFilePath, append: true);
    }

    public void Dispose()
    {
        if (File.Exists(_tempFilePath))
        {
            File.Delete(_tempFilePath);
        }
    }

    [Fact]
    public void Constructor_WithNullFilePath_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new CsvIncidentReporter(null!, append: true));
    }

    [Fact]
    public void Constructor_WithValidParameters_CreatesInstance()
    {
        using var reporter = new CsvIncidentReporter(_tempFilePath, append: false);
        Assert.NotNull(reporter);
    }

    [Fact]
    public async Task Report_WithNullIncident_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _reporter.ReportAsync(null!));
    }

    [Fact]
    public async Task Report_WithValidIncident_WritesCsvLine()
    {
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT * FROM Users WHERE Id = @p0",
            Count = 3,
            Severity = NPlusOneSeverity.High,
            CallSite = "UserRepository.GetUsers"
        };

        await _reporter.ReportAsync(incident);

        Assert.True(File.Exists(_tempFilePath));
        var content = File.ReadAllText(_tempFilePath);
        // Append mode on a fresh file writes no header (the header is only written on truncate).
        var lines = content.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);
        Assert.Contains("SELECT * FROM Users WHERE Id = @p0", content);
        Assert.Contains(",3,High,", content);
        Assert.Contains("UserRepository.GetUsers", content);
    }

    [Fact]
    public void Report_ThenReadImmediately_ContainsCsvLineWithoutDelay()
    {
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT * FROM Users WHERE Id = @p0",
            Count = 5,
            Severity = NPlusOneSeverity.Low,
            CallSite = "UserRepository.Immediate"
        };

        _reporter.Report(incident);

        // No delay: the row must already be on disk when Report returns.
        var content = File.ReadAllText(_tempFilePath);
        Assert.Contains(",5,Low,", content);
        Assert.Contains("UserRepository.Immediate", content);
    }

    [Fact]
    public async Task ReportBatch_WithNullIncidents_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _reporter.ReportBatchAsync(null!));
    }

    [Fact]
    public async Task ReportBatch_WithEmptyCollection_DoesNotCreateFile()
    {
        await _reporter.ReportBatchAsync(new List<NPlusOneIncident>());

        // Nothing to write, so the reporter must not touch the file.
        Assert.False(File.Exists(_tempFilePath));
    }

    [Fact]
    public async Task ReportBatch_WithValidIncidents_WritesMultipleLines()
    {
        var incidents = new List<NPlusOneIncident>
        {
            new NPlusOneIncident
            {
                SqlQuery = "SELECT * FROM Users WHERE Id = @p0",
                Count = 5,
                Severity = NPlusOneSeverity.High,
                CallSite = "UserRepository.GetUsers"
            },
            new NPlusOneIncident
            {
                SqlQuery = "SELECT * FROM Orders WHERE UserId = @p0",
                Count = 10,
                Severity = NPlusOneSeverity.Medium,
                CallSite = "OrderRepository.GetOrders"
            }
        };

        await _reporter.ReportBatchAsync(incidents);

        Assert.True(File.Exists(_tempFilePath));
        var content = File.ReadAllText(_tempFilePath);
        var lines = content.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("SELECT * FROM Users WHERE Id = @p0", content);
        Assert.Contains("SELECT * FROM Orders WHERE UserId = @p0", content);
        Assert.Contains(",5,High,", content);
        Assert.Contains(",10,Medium,", content);
    }

    [Fact]
    public async Task ReportBatch_WithNullInCollection_SkipsNullIncident()
    {
        var incidents = new List<NPlusOneIncident?>
        {
            new NPlusOneIncident
            {
                SqlQuery = "SELECT * FROM Products",
                Count = 1,
                Severity = NPlusOneSeverity.Low,
                CallSite = "ProductRepo.Get"
            },
            null,
            new NPlusOneIncident
            {
                SqlQuery = "SELECT * FROM Categories",
                Count = 2,
                Severity = NPlusOneSeverity.Medium,
                CallSite = "CategoryRepo.Get"
            }
        };

        // The reporter skips null entries internally.
        await _reporter.ReportBatchAsync(incidents!);

        Assert.True(File.Exists(_tempFilePath));
        var content = File.ReadAllText(_tempFilePath);
        var lines = content.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("SELECT * FROM Products", content);
        Assert.Contains("SELECT * FROM Categories", content);
    }

    [Fact]
    public async Task Report_WithIncidentHavingNullFields_HandlesGracefully()
    {
        var incident = new NPlusOneIncident
        {
            SqlQuery = null!,
            Count = 1,
            Severity = NPlusOneSeverity.Low,
            CallSite = null
        };

        await _reporter.ReportAsync(incident);

        Assert.True(File.Exists(_tempFilePath));
        var content = File.ReadAllText(_tempFilePath);
        // Empty fingerprint, duration, call site and first-seen fields, between count and severity.
        Assert.Contains(",1,Low,,,", content);
    }

    [Fact]
    public async Task Report_WithWindowElapsed_WritesNonZeroDurationMs()
    {
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT * FROM Users WHERE Id = @p0",
            Count = 3,
            Severity = NPlusOneSeverity.High,
            CallSite = "UserRepository.GetUsers",
            WindowElapsed = TimeSpan.FromMilliseconds(250)
        };

        await _reporter.ReportAsync(incident);

        var fields = ReadSingleRowFields();
        Assert.Equal("250.000", fields[3]);
        Assert.True(double.Parse(fields[3], CultureInfo.InvariantCulture) > 0);
    }

    [Fact]
    public async Task Report_WithNullWindowElapsed_WritesEmptyDurationField()
    {
        var incident = new NPlusOneIncident
        {
            SqlQuery = "SELECT * FROM Users WHERE Id = @p0",
            Count = 3,
            Severity = NPlusOneSeverity.High,
            CallSite = "UserRepository.GetUsers",
            WindowElapsed = null
        };

        await _reporter.ReportAsync(incident);

        var fields = ReadSingleRowFields();
        Assert.Equal(string.Empty, fields[3]);
    }

    private string[] ReadSingleRowFields()
    {
        var lines = File.ReadAllLines(_tempFilePath);
        Assert.Single(lines);
        return lines[0].Split(',');
    }

    [Fact]
    public async Task Report_WithAppendFalse_TruncatesFileOnFirstWrite()
    {
        // First reporter writes a line with append = true
        var firstReporter = new CsvIncidentReporter(_tempFilePath, append: true);
        var firstIncident = new NPlusOneIncident
        {
            SqlQuery = "First incident",
            Count = 1,
            Severity = NPlusOneSeverity.Low,
            CallSite = "Test.First"
        };
        await firstReporter.ReportAsync(firstIncident);

        // Second reporter uses append = false, which should truncate before writing
        var secondReporter = new CsvIncidentReporter(_tempFilePath, append: false);
        var secondIncident = new NPlusOneIncident
        {
            SqlQuery = "Second incident",
            Count = 2,
            Severity = NPlusOneSeverity.Medium,
            CallSite = "Test.Second"
        };
        await secondReporter.ReportAsync(secondIncident);

        var finalContent = File.ReadAllText(_tempFilePath);
        // Truncating write emits the header followed by the second incident only.
        var lines = finalContent.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.DoesNotContain("First incident", finalContent);
        Assert.Contains("Second incident", finalContent);
    }
}
