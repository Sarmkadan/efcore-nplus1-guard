// Copyright (c) 2023-present EF Core N+1 Guard contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

#nullable enable

using Microsoft.Extensions.Logging;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Builds the detection callback that forwards each incident to every registered <see cref="IIncidentReporter"/>.
/// </summary>
internal static partial class NPlusOneReporterFanOut
{
    /// <summary>
    /// Creates a callback that reports each incident to all <paramref name="reporters"/> in order.
    /// A reporter that throws is logged and skipped, so the remaining reporters still run and the
    /// query that triggered the incident is not affected.
    /// </summary>
    /// <param name="reporters">The reporters to fan out to. The list is copied; later changes are not observed.</param>
    /// <param name="logger">The logger that receives reporter failures.</param>
    /// <returns>The callback, or <see langword="null"/> when <paramref name="reporters"/> is empty.</returns>
    public static Action<NPlusOneIncident>? Create(IReadOnlyList<IIncidentReporter> reporters, ILogger logger)
    {
        if (reporters.Count == 0)
        {
            return null;
        }

        var snapshot = reporters.ToArray();

        return incident =>
        {
            foreach (var reporter in snapshot)
            {
                try
                {
                    reporter.Report(incident);
                }
                catch (Exception ex)
                {
                    ReporterFailed(logger, reporter.GetType().FullName ?? reporter.GetType().Name, ex);
                }
            }
        };
    }

    [LoggerMessage(EventId = 1004, Level = LogLevel.Error,
        Message = "Incident reporter {ReporterType} failed; remaining reporters still ran")]
    private static partial void ReporterFailed(ILogger logger, string reporterType, Exception exception);
}
