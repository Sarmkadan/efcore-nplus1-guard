using System;
using System.Collections.Generic;
using System.Linq;
using EfCoreNPlusOneGuard;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Xunit;

namespace EfCoreNPlusOneGuard.Tests;

public class NPlusOneReportingTests
{
    [Fact]
    public void UseNPlusOneGuard_LoggerFactoryProvided_LogsNPlus1Suspected()
    {
        using var connection = OpenSeededDatabase();
        var loggerFactory = new CapturingLoggerFactory();
        var builder = new DbContextOptionsBuilder<ReportingContext>().UseSqlite(connection);
        builder.UseNPlusOneGuard(o => o.Threshold = 3, loggerFactory);

        RunNPlusOneWorkload(builder.Options);

        Assert.Contains(loggerFactory.Entries, e =>
            e.Level == LogLevel.Warning && e.Message.StartsWith("N+1 query pattern suspected", StringComparison.Ordinal));
    }

    [Fact]
    public void UseNPlusOneGuard_TwoReporters_BothReceiveIncident()
    {
        using var connection = OpenSeededDatabase();
        var first = new RecordingReporter();
        var second = new RecordingReporter();
        var builder = new DbContextOptionsBuilder<ReportingContext>().UseSqlite(connection);
        builder.UseNPlusOneGuard(o => o.Threshold = 3, null, first, second);

        RunNPlusOneWorkload(builder.Options);

        Assert.Single(first.Incidents);
        Assert.Single(second.Incidents);
        Assert.Same(first.Incidents[0], second.Incidents[0]);
    }

    [Fact]
    public void UseNPlusOneGuard_FirstReporterThrows_SecondReporterStillReceivesIncidentAndQueryCompletes()
    {
        using var connection = OpenSeededDatabase();
        var loggerFactory = new CapturingLoggerFactory();
        var second = new RecordingReporter();
        var builder = new DbContextOptionsBuilder<ReportingContext>().UseSqlite(connection);
        builder.UseNPlusOneGuard(o => o.Threshold = 3, loggerFactory, new ThrowingReporter(), second);

        var exception = Record.Exception(() => RunNPlusOneWorkload(builder.Options));

        Assert.Null(exception);
        Assert.Single(second.Incidents);
        Assert.Contains(loggerFactory.Entries, e =>
            e.Level == LogLevel.Error && e.Message.Contains(nameof(ThrowingReporter), StringComparison.Ordinal));
    }

    [Fact]
    public void UseNPlusOneGuard_ServiceProvider_ResolvesLoggerFactoryAndReporters()
    {
        using var connection = OpenSeededDatabase();
        var loggerFactory = new CapturingLoggerFactory();
        var reporter = new RecordingReporter();
        var services = new TestServiceProvider(loggerFactory, new[] { reporter });
        var builder = new DbContextOptionsBuilder<ReportingContext>().UseSqlite(connection);
        builder.UseNPlusOneGuard(services, o => o.Threshold = 3);

        RunNPlusOneWorkload(builder.Options);

        Assert.Single(reporter.Incidents);
        Assert.Contains(loggerFactory.Entries, e => e.Level == LogLevel.Warning);
    }

    private static SqliteConnection OpenSeededDatabase()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        // Seeding uses a context without the guard so inserts are not counted as queries.
        var seedOptions = new DbContextOptionsBuilder<ReportingContext>().UseSqlite(connection).Options;
        using var seed = new ReportingContext(seedOptions);
        seed.Database.EnsureCreated();

        for (var b = 1; b <= 3; b++)
        {
            var blog = new Blog { Name = $"Blog {b}" };
            blog.Posts.Add(new Post { Title = $"Post {b}" });
            seed.Blogs.Add(blog);
        }

        seed.SaveChanges();
        return connection;
    }

    // Three blogs, one posts query per blog: the third posts query reaches Threshold = 3 and raises one incident.
    private static void RunNPlusOneWorkload(DbContextOptions<ReportingContext> options)
    {
        using var context = new ReportingContext(options);
        foreach (var blog in context.Blogs.ToList())
        {
            _ = context.Posts.Where(p => p.BlogId == blog.Id).ToList();
        }
    }

    public sealed class Blog
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public List<Post> Posts { get; } = new();
    }

    public sealed class Post
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public int BlogId { get; set; }
    }

    public sealed class ReportingContext : DbContext
    {
        public ReportingContext(DbContextOptions<ReportingContext> options) : base(options)
        {
        }

        public DbSet<Blog> Blogs => Set<Blog>();
        public DbSet<Post> Posts => Set<Post>();
    }

    private sealed class RecordingReporter : IIncidentReporter
    {
        public List<NPlusOneIncident> Incidents { get; } = new();

        public void Report(NPlusOneIncident incident) => Incidents.Add(incident);
    }

    private sealed class ThrowingReporter : IIncidentReporter
    {
        public void Report(NPlusOneIncident incident) => throw new InvalidOperationException("reporter failure");
    }

    private sealed class TestServiceProvider(ILoggerFactory loggerFactory, IEnumerable<IIncidentReporter> reporters)
        : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(ILoggerFactory))
            {
                return loggerFactory;
            }

            if (serviceType == typeof(IEnumerable<IIncidentReporter>))
            {
                return reporters;
            }

            return null;
        }
    }

    private sealed record LogEntry(LogLevel Level, string Message);

    private sealed class CapturingLoggerFactory : ILoggerFactory
    {
        public List<LogEntry> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Entries);

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(List<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            entries.Add(new LogEntry(logLevel, formatter(state, exception)));
        }
    }
}
