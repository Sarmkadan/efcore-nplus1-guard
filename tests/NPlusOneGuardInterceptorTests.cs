using System.Collections.Generic;
using System.Linq;
using EfCoreNPlusOneGuard;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EfCoreNPlusOneGuard.Tests;

public class NPlusOneGuardInterceptorTests
{
    // The nplus1:ignore check lives in QueryTracker.TrackExecution, which the interceptor delegates to.
    // With Threshold = 1 every non-ignored query is an incident on its first execution.
    private static int CountDetections(string commandText)
    {
        var options = new NPlusOneGuardOptions { Threshold = 1, LogOnDetection = false };
        var tracker = new QueryTracker(options);
        var detections = 0;

        tracker.TrackExecution(commandText, _ => detections++);

        return detections;
    }

    [Fact]
    public void TrackExecution_BlockCommentIgnoreTag_SuppressesDetection()
    {
        Assert.Equal(0, CountDetections("/* nplus1:ignore */ SELECT * FROM Products"));
    }

    [Fact]
    public void TrackExecution_LineCommentIgnoreTag_SuppressesDetection()
    {
        Assert.Equal(0, CountDetections("-- nplus1:ignore\nSELECT * FROM Products"));
    }

    [Fact]
    public void TrackExecution_IgnoreTagInsideStringLiteral_DoesNotSuppressDetection()
    {
        Assert.Equal(1, CountDetections("SELECT '-- nplus1:ignore' FROM Products"));
    }

    [Fact]
    public void TrackExecution_IgnoreTagInsideBlockStringLiteral_DoesNotSuppressDetection()
    {
        Assert.Equal(1, CountDetections("SELECT '/* nplus1:ignore */' FROM Products"));
    }

    [Fact]
    public void TrackExecution_MixedCaseIgnoreTag_SuppressesDetection()
    {
        Assert.Equal(0, CountDetections("-- NPLUS1: IGNORE\nSELECT * FROM Products"));
    }

    [Fact]
    public void CountLoop_FiveScalarQueriesAtThresholdThree_RaisesIncidentsFromThreeOnward()
    {
        using var connection = OpenSeededDatabase();
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o =>
        {
            o.Threshold = 3;
            o.DetectionWindow = TimeSpan.FromSeconds(10);
        }, incidents);

        for (var groupId = 1; groupId <= 5; groupId++)
        {
            _ = context.Items.Count(i => i.GroupId == groupId);
        }

        Assert.Equal(new[] { 3, 4, 5 }, incidents.Select(i => i.Count).ToArray());
    }

    [Fact]
    public void RawUpdateLoop_NonQueryTrackingDisabledByDefault_RaisesNoIncident()
    {
        using var connection = OpenSeededDatabase();
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o =>
        {
            o.Threshold = 3;
            o.DetectionWindow = TimeSpan.FromSeconds(10);
        }, incidents);

        for (var groupId = 1; groupId <= 5; groupId++)
        {
            context.Database.ExecuteSqlRaw("UPDATE Items SET GroupId = GroupId WHERE GroupId = {0}", groupId);
        }

        Assert.Empty(incidents);
    }

    [Fact]
    public void RawUpdateLoop_TrackNonQueryCommandsEnabled_RaisesIncidentsFromThreeOnward()
    {
        using var connection = OpenSeededDatabase();
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o =>
        {
            o.Threshold = 3;
            o.DetectionWindow = TimeSpan.FromSeconds(10);
            o.TrackNonQueryCommands = true;
        }, incidents);

        for (var groupId = 1; groupId <= 5; groupId++)
        {
            context.Database.ExecuteSqlRaw("UPDATE Items SET GroupId = GroupId WHERE GroupId = {0}", groupId);
        }

        Assert.Equal(new[] { 3, 4, 5 }, incidents.Select(i => i.Count).ToArray());
    }

    private static SqliteConnection OpenSeededDatabase()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        // Seeding uses a context without the guard so inserts are not counted as queries.
        var seedOptions = new DbContextOptionsBuilder<ItemContext>().UseSqlite(connection).Options;
        using var seed = new ItemContext(seedOptions);
        seed.Database.EnsureCreated();
        seed.Items.AddRange(Enumerable.Range(1, 5).Select(groupId => new Item { GroupId = groupId }));
        seed.SaveChanges();

        return connection;
    }

    private static ItemContext CreateContext(
        SqliteConnection connection,
        Action<NPlusOneGuardOptions> configure,
        List<NPlusOneIncident> incidents)
    {
        var builder = new DbContextOptionsBuilder<ItemContext>().UseSqlite(connection);
        builder.UseNPlusOneGuard(configure, incidents.Add);
        return new ItemContext(builder.Options);
    }

    public sealed class Item
    {
        public int Id { get; set; }
        public int GroupId { get; set; }
    }

    public sealed class ItemContext : DbContext
    {
        public ItemContext(DbContextOptions<ItemContext> options) : base(options)
        {
        }

        public DbSet<Item> Items => Set<Item>();
    }
}
