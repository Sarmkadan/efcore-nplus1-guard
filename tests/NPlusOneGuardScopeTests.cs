using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using EfCoreNPlusOneGuard;
using Xunit;

namespace EfCoreNPlusOneGuard.Tests;

public class NPlusOneGuardScopeTests
{
    private const string Sql = "SELECT * FROM Orders WHERE CustomerId = @p0";

    [Fact]
    public async Task Begin_TwoParallelScopesEachRunningTwice_DoesNotTrigger()
    {
        var options = new NPlusOneGuardOptions { Threshold = 3, CaptureCallSites = CaptureCallSiteMode.Never };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create(Sql, "Test");

        var runs = new[] { "request-1", "request-2" }
            .Select(name => Task.Run(async () =>
            {
                using var scope = NPlusOneGuardScope.Begin(name);
                var results = new List<NPlusOneIncident?>
                {
                    tracker.Record(fp, options)
                };
                await Task.Yield();
                results.Add(tracker.Record(fp, options));
                return results;
            }))
            .ToArray();

        var all = await Task.WhenAll(runs);

        Assert.All(all.SelectMany(results => results), incident => Assert.Null(incident));
    }

    [Fact]
    public void Begin_OneScopeRunningThreeTimes_Triggers()
    {
        var options = new NPlusOneGuardOptions { Threshold = 3, CaptureCallSites = CaptureCallSiteMode.Never };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create(Sql, "Test");

        using var scope = NPlusOneGuardScope.Begin("request");
        tracker.Record(fp, options);
        tracker.Record(fp, options);
        var incident = tracker.Record(fp, options);

        Assert.NotNull(incident);
        Assert.Equal(3, incident.Count);
    }

    [Fact]
    public void Dispose_ScopeWithCounts_ClearsOnlyThatScopesEntries()
    {
        var options = new NPlusOneGuardOptions { Threshold = 3, CaptureCallSites = CaptureCallSiteMode.Never };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create(Sql, "Test");

        tracker.Record(fp, options); // global count, outside any scope

        var scope = NPlusOneGuardScope.Begin("request");
        tracker.Record(fp, options);
        tracker.Record(fp, options);
        Assert.Equal(2, TrackedEntryCount(tracker));

        scope.Dispose();

        Assert.Equal(1, TrackedEntryCount(tracker));
    }

    [Fact]
    public void Begin_ScopedCounts_AreSeparateFromGlobalCounts()
    {
        var options = new NPlusOneGuardOptions { Threshold = 2, CaptureCallSites = CaptureCallSiteMode.Never };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create(Sql, "Test");

        tracker.Record(fp, options); // global count 1

        using (NPlusOneGuardScope.Begin("request"))
        {
            var incident = tracker.Record(fp, options); // scoped count 1
            Assert.Null(incident);
        }

        var global = tracker.Record(fp, options); // global count 2
        Assert.NotNull(global);
        Assert.Equal(2, global.Count);
    }

    private static int TrackedEntryCount(QueryTracker tracker)
    {
        var field = typeof(QueryTracker).GetField("_queryTimestamps", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return ((ICollection)field.GetValue(tracker)!).Count;
    }
}
