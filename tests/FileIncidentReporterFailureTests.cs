using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Xunit;

namespace EfCoreNPlusOneGuard;

public class FileIncidentReporterFailureTests : IDisposable
{
    private readonly string _testFilePath;
    private FileStream? _lockHolder;
    private bool _disposed;

    public FileIncidentReporterFailureTests()
    {
        // FileBasedIncidentReporter only accepts paths under the current working directory.
        _testFilePath = Path.Combine(Directory.GetCurrentDirectory(), $"FileIncidentReporterFailureTests_{Guid.NewGuid()}.log");
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            ReleaseLock();
            if (File.Exists(_testFilePath))
            {
                File.Delete(_testFilePath);
            }
        }

        _disposed = true;
    }

    /// <summary>
    /// Opens the report file with <see cref="FileShare.None"/> so that every write attempt fails
    /// with <see cref="IOException"/>, simulating a file locked by a log shipper or antivirus.
    /// </summary>
    private void LockFile()
    {
        _lockHolder = new FileStream(_testFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private void ReleaseLock()
    {
        _lockHolder?.Dispose();
        _lockHolder = null;
    }

    private static NPlusOneIncident CreateIncident() => new()
    {
        SqlQuery = "SELECT * FROM Orders WHERE CustomerId = 1",
        Count = 6,
        Severity = NPlusOneSeverity.Low,
        StackTrace = "at MyApp.Services.OrderService.GetOrders() in OrderService.cs:line 17",
        CallSite = "MyApp.Services.OrderService.GetOrders",
    };

    [Fact]
    public async Task ReportAsync_WithLockedFileInDefaultMode_DoesNotThrowAndCountsDroppedIncident()
    {
        // Arrange
        LockFile();
        var aggregator = new IncidentAggregator();
        using var reporter = new FileIncidentReporter(_testFilePath, aggregator: aggregator);

        // Act
        await reporter.ReportAsync(CreateIncident());

        // Assert
        Assert.Equal(1, aggregator.DroppedIncidents);
    }

    [Fact]
    public async Task ReportAsync_WithLockedFileInSilentMode_DropsWithoutLogging()
    {
        // Arrange
        LockFile();
        var logger = new CapturingLogger();
        var aggregator = new IncidentAggregator();
        var options = new NPlusOneGuardOptions { ReporterFailureMode = ReporterFailureMode.Silent };
        using var reporter = new FileIncidentReporter(_testFilePath, options: options, logger: logger, aggregator: aggregator);

        // Act
        await reporter.ReportAsync(CreateIncident());

        // Assert
        Assert.Equal(1, aggregator.DroppedIncidents);
        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task ReportAsync_WithLockedFileInThrowMode_ThrowsIOException()
    {
        // Arrange
        LockFile();
        var aggregator = new IncidentAggregator();
        var options = new NPlusOneGuardOptions { ReporterFailureMode = ReporterFailureMode.Throw };
        using var reporter = new FileIncidentReporter(_testFilePath, options: options, aggregator: aggregator);

        // Act & Assert
        await Assert.ThrowsAsync<IOException>(() => reporter.ReportAsync(CreateIncident()));
        Assert.Equal(1, aggregator.DroppedIncidents);
    }

    [Fact]
    public void Report_WithLockedFileInThrowMode_PropagatesIOExceptionToCaller()
    {
        // Arrange
        LockFile();
        var aggregator = new IncidentAggregator();
        var options = new NPlusOneGuardOptions { ReporterFailureMode = ReporterFailureMode.Throw };
        using var reporter = new FileIncidentReporter(_testFilePath, options: options, aggregator: aggregator);

        // Act & Assert: the synchronous Report must surface the failure on the calling thread.
        Assert.Throws<IOException>(() => reporter.Report(CreateIncident()));
        Assert.Equal(1, aggregator.DroppedIncidents);
    }

    [Fact]
    public async Task ReportAsync_WithLockedFileInLogOnceMode_LogsWarningOnlyOncePerInterval()
    {
        // Arrange
        LockFile();
        var logger = new CapturingLogger();
        var aggregator = new IncidentAggregator();
        var options = new NPlusOneGuardOptions
        {
            ReporterFailureMode = ReporterFailureMode.LogOnce,
            ReporterFailureLogInterval = TimeSpan.FromHours(1),
        };
        using var reporter = new FileIncidentReporter(_testFilePath, options: options, logger: logger, aggregator: aggregator);

        // Act
        for (var i = 0; i < 3; i++)
        {
            await reporter.ReportAsync(CreateIncident());
        }

        // Assert
        Assert.Equal(3, aggregator.DroppedIncidents);
        Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task ReportAsync_WhenLockIsReleasedDuringRetries_WritesIncidentWithoutDropping()
    {
        // Arrange
        LockFile();
        var aggregator = new IncidentAggregator();
        using var reporter = new FileIncidentReporter(_testFilePath, aggregator: aggregator);

        // Act: release the lock while the first retry backoff is in progress.
        var pending = reporter.ReportAsync(CreateIncident());
        await Task.Delay(TimeSpan.FromMilliseconds(60));
        ReleaseLock();
        await pending;

        // Assert
        Assert.Equal(0, aggregator.DroppedIncidents);
        var content = await File.ReadAllTextAsync(_testFilePath);
        Assert.Contains("SELECT * FROM Orders WHERE CustomerId = 1", content);
    }

    [Fact]
    public async Task ReportAsync_WithLockedFileAndNoAggregator_DoesNotThrow()
    {
        // Arrange
        LockFile();
        using var reporter = new FileIncidentReporter(_testFilePath);

        // Act
        var exception = await Record.ExceptionAsync(() => reporter.ReportAsync(CreateIncident()));

        // Assert
        Assert.Null(exception);
    }

    /// <summary>
    /// Minimal <see cref="ILogger"/> that records every entry so tests can assert on log volume and level.
    /// </summary>
    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => new NoopScope();

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }

        private sealed class NoopScope : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
