using EfCoreNPlusOneGuard;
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
}
