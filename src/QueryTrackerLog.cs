// Copyright (c) 2023-present EF Core N+1 Guard contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

#nullable enable
using Microsoft.Extensions.Logging;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Source-generated structured log events emitted by <see cref="QueryTracker"/>.
/// </summary>
internal static partial class QueryTrackerLog
{
    /// <summary>Logs that a query was recorded in the sliding window.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="fingerprint">Hash identifying the normalized query.</param>
    /// <param name="count">Number of executions of this query inside the detection window.</param>
    [LoggerMessage(EventId = 1001, Level = LogLevel.Trace,
        Message = "Query observed: Fingerprint={Fingerprint}, WindowCount={Count}")]
    public static partial void QueryObserved(ILogger logger, string fingerprint, int count);

    /// <summary>Logs a detected N+1 pattern.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="callSite">The first application frame, or <c>null</c> when not captured.</param>
    /// <param name="count">Repeat count inside the detection window.</param>
    /// <param name="elapsedMs">Milliseconds between the first and the latest execution in the window.</param>
    /// <param name="severity">Severity assigned to the incident.</param>
    /// <param name="sql">Normalized SQL of the repeated query.</param>
    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning,
        Message = "N+1 query pattern suspected: CallSite={CallSite}, Count={Count}, ElapsedMs={ElapsedMs}, Severity={Severity}, Sql={Sql}")]
    public static partial void NPlus1Suspected(
        ILogger logger, string? callSite, int count, double elapsedMs, NPlusOneSeverity severity, string sql);

    /// <summary>Logs that an incident was suppressed by the call-site or fingerprint whitelist.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="callSite">The call site that matched the whitelist, or <c>null</c> when unknown.</param>
    /// <param name="fingerprint">Hash of the query whose incident was suppressed.</param>
    [LoggerMessage(EventId = 1003, Level = LogLevel.Debug,
        Message = "N+1 incident suppressed by whitelist: CallSite={CallSite}, Fingerprint={Fingerprint}")]
    public static partial void CallSiteWhitelisted(ILogger logger, string? callSite, string fingerprint);
}
