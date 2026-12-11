using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Intercepts database commands to detect N+1 query patterns.
///
/// Example of registering the interceptor with Entity Framework Core:
/// <code>
/// var options = new NPlusOneGuardOptions()
///     .SetDetectThreshold(2)
///     .SetMinDurationToReporting);
///
/// var optionsBuilder = new DbContextOptionsBuilder&lt;MyDbContext&gt;();
/// optionsBuilder
///     .UseSqlServer(connectionString)
///     .AddInterceptors(new NPlusOneGuardInterceptor(options, incident =>
///     {
///         // Handle the detected N+1 query incident
///         logger.Warning("N+1 query detected: {Sql}", incident.Sql);
///     }));
///
/// var dbContextOptions = optionsBuilder.Options;
/// </code>
/// </summary>
public sealed class NPlusOneGuardInterceptor : DbCommandInterceptor
{
    private readonly NPlusOneGuardOptions _options;
    private readonly Action<NPlusOneIncident>? _onDetected;
    private readonly QueryTracker _tracker;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="NPlusOneGuardInterceptor"/> class.
    /// </summary>
    /// <param name="options">The guard options.</param>
    /// <param name="onDetected">Optional callback invoked when an N+1 incident is detected.</param>
    /// <param name="logger">Optional logger used for detection and diagnostic messages.</param>
    public NPlusOneGuardInterceptor(
        NPlusOneGuardOptions options,
        Action<NPlusOneIncident>? onDetected = null,
        ILogger? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _onDetected = onDetected;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<NPlusOneGuardInterceptor>.Instance;
        _tracker = new QueryTracker(options, _logger);

        // Log diagnostics for stale whitelist entries at startup
        if (_options.CallSiteWhitelist is { } whitelist)
        {
            whitelist.LogStaleEntries(_logger);
        }
    }

    /// <summary>
    /// Intercepts synchronous reader execution.
    /// </summary>
    /// <param name="command">The database command.</param>
    /// <param name="eventData">Event data.</param>
    /// <param name="result">The interception result.</param>
    /// <returns>The interception result.</returns>
    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        if (command == null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (eventData == null)
        {
            throw new ArgumentNullException(nameof(eventData));
        }

        Track(command.CommandText);

        return base.ReaderExecuting(command, eventData, result);
    }

    /// <summary>
    /// Intercepts asynchronous reader execution.
    /// </summary>
    /// <param name="command">The database command.</param>
    /// <param name="eventData">Event data.</param>
    /// <param name="result">The interception result.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The interception result.</returns>
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        if (command == null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (eventData == null)
        {
            throw new ArgumentNullException(nameof(eventData));
        }

        cancellationToken.ThrowIfCancellationRequested();
        Track(command.CommandText);

        return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Intercepts synchronous scalar execution (for example <c>Count()</c>, <c>Any()</c> or raw scalar queries).
    /// </summary>
    /// <param name="command">The database command.</param>
    /// <param name="eventData">Event data.</param>
    /// <param name="result">The interception result.</param>
    /// <returns>The interception result.</returns>
    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result)
    {
        if (command == null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (eventData == null)
        {
            throw new ArgumentNullException(nameof(eventData));
        }

        Track(command.CommandText);

        return base.ScalarExecuting(command, eventData, result);
    }

    /// <summary>
    /// Intercepts asynchronous scalar execution (for example <c>CountAsync()</c> or <c>AnyAsync()</c>).
    /// </summary>
    /// <param name="command">The database command.</param>
    /// <param name="eventData">Event data.</param>
    /// <param name="result">The interception result.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The interception result.</returns>
    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        if (command == null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (eventData == null)
        {
            throw new ArgumentNullException(nameof(eventData));
        }

        cancellationToken.ThrowIfCancellationRequested();
        Track(command.CommandText);

        return await base.ScalarExecutingAsync(command, eventData, result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Intercepts synchronous non-query execution. Tracked only when
    /// <see cref="NPlusOneGuardOptions.TrackNonQueryCommands"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="command">The database command.</param>
    /// <param name="eventData">Event data.</param>
    /// <param name="result">The interception result.</param>
    /// <returns>The interception result.</returns>
    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result)
    {
        if (command == null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (eventData == null)
        {
            throw new ArgumentNullException(nameof(eventData));
        }

        if (_options.TrackNonQueryCommands)
        {
            Track(command.CommandText);
        }

        return base.NonQueryExecuting(command, eventData, result);
    }

    /// <summary>
    /// Intercepts asynchronous non-query execution. Tracked only when
    /// <see cref="NPlusOneGuardOptions.TrackNonQueryCommands"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="command">The database command.</param>
    /// <param name="eventData">Event data.</param>
    /// <param name="result">The interception result.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The interception result.</returns>
    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (command == null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (eventData == null)
        {
            throw new ArgumentNullException(nameof(eventData));
        }

        if (_options.TrackNonQueryCommands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Track(command.CommandText);
        }

        return await base.NonQueryExecutingAsync(command, eventData, result, cancellationToken).ConfigureAwait(false);
    }

    private void Track(string commandText)
    {
        if (commandText == null)
        {
            throw new ArgumentNullException(nameof(commandText));
        }

        foreach (var pattern in _options.IgnoredQueryPatterns)
        {
            if (commandText.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        _tracker.TrackExecution(commandText, HandleDetection);
    }

    private void HandleDetection(NPlusOneIncident incident)
    {
        // The N+1 warning itself is logged by QueryTracker (NPlus1Suspected) when LogOnDetection is set.
        _onDetected?.Invoke(incident);
    }
}
