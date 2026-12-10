using System;
using System.Threading;
using EfCoreNPlusOneGuard;
using Xunit;

namespace EfCoreNPlusOneGuard.Tests;

public class QueryTrackerSeverityTests
{
    [Fact]
    public void Record_BelowThreshold_ReturnsNull()
    {
        var options = new NPlusOneGuardOptions { Threshold = 3 };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create("SELECT * FROM Products", "Test");

        Assert.Null(tracker.Record(fp, options));
        Assert.Null(tracker.Record(fp, options));
    }

    [Fact]
    public void Record_AtThreshold_ReturnsIncidentWithFingerprintSqlQuery()
    {
        var options = new NPlusOneGuardOptions { Threshold = 2 };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create("SELECT * FROM Products WHERE Id = 42", "Test");

        tracker.Record(fp, options);
        var incident = tracker.Record(fp, options);

        Assert.NotNull(incident);
        Assert.Equal(fp.NormalizedSql, incident.SqlQuery);
    }

    [Theory]
    [InlineData(2, NPlusOneSeverity.Low)]
    [InlineData(3, NPlusOneSeverity.Medium)]
    [InlineData(4, NPlusOneSeverity.Medium)]
    public void Record_CountAroundLowSeverityThreshold_ReturnsExpectedSeverity(int count, NPlusOneSeverity expected)
    {
        var severity = RecordAndGetLastSeverity(count, lowSeverityThreshold: 3, mediumSeverityThreshold: 5);

        Assert.Equal(expected, severity);
    }

    [Theory]
    [InlineData(4, NPlusOneSeverity.Medium)]
    [InlineData(5, NPlusOneSeverity.High)]
    [InlineData(6, NPlusOneSeverity.High)]
    public void Record_CountAroundMediumSeverityThreshold_ReturnsExpectedSeverity(int count, NPlusOneSeverity expected)
    {
        var severity = RecordAndGetLastSeverity(count, lowSeverityThreshold: 3, mediumSeverityThreshold: 5);

        Assert.Equal(expected, severity);
    }

    private static NPlusOneSeverity RecordAndGetLastSeverity(int count, int lowSeverityThreshold, int mediumSeverityThreshold)
    {
        var options = new NPlusOneGuardOptions
        {
            Threshold = 1,
            LowSeverityThreshold = lowSeverityThreshold,
            MediumSeverityThreshold = mediumSeverityThreshold
        };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create("SELECT * FROM Products", "Test");

        NPlusOneIncident? incident = null;
        for (var i = 0; i < count; i++)
        {
            incident = tracker.Record(fp, options);
        }

        return incident!.Severity;
    }

    [Fact]
    public void Record_WhitelistedFingerprint_SuppressesIncident()
    {
        var whitelist = new CallSiteWhitelist();
        var options = new NPlusOneGuardOptions
        {
            Threshold = 1,
            CallSiteWhitelist = whitelist
        };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create("SELECT * FROM Products", "Test");
        whitelist.AddFingerprint(fp.CommandTextHash);

        var incident = tracker.Record(fp, options);

        Assert.Null(incident);
    }

    [Fact]
    public void Record_OutsideDetectionWindow_DoesNotTriggerIncident()
    {
        var options = new NPlusOneGuardOptions
        {
            Threshold = 2,
            DetectionWindow = TimeSpan.FromMilliseconds(50)
        };
        var tracker = new QueryTracker(options);
        var fp = QueryFingerprint.Create("SELECT * FROM Products", "Test");

        Assert.Null(tracker.Record(fp, options));
        Thread.Sleep(TimeSpan.FromMilliseconds(150));

        Assert.Null(tracker.Record(fp, options));
        Assert.NotNull(tracker.Record(fp, options));
    }
}
