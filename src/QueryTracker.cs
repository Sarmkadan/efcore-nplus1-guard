using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Потокобезопасный класс для хранения скользящего окна выполненных запросов.
/// </summary>
public sealed partial class QueryTracker
{
    private readonly ConcurrentDictionary<TrackingKey, ImmutableList<DateTimeOffset>> _queryTimestamps = new();
    private readonly TimeSpan _detectionWindow;
    private readonly int _threshold;
    private readonly NPlusOneGuardOptions _options;
    private readonly ILogger _logger;

    /// <summary>
    /// Инициализирует новый экземпляр класса QueryTracker.
    /// </summary>
    /// <param name="options">Параметры детекции N+1.</param>
    /// <param name="logger">Optional logger for <c>QueryObserved</c>, <c>NPlus1Suspected</c> and <c>CallSiteWhitelisted</c> events. Defaults to a null logger.</param>
    public QueryTracker(NPlusOneGuardOptions options, ILogger? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _detectionWindow = options.DetectionWindow;
        _threshold = options.Threshold;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Регистрирует выполнение запроса и проверяет на наличие инцидента N+1.
    /// Severity is <see cref="NPlusOneSeverity.High"/> when the repeat count reaches
    /// <see cref="NPlusOneGuardOptions.MediumSeverityThreshold"/>,
    /// <see cref="NPlusOneSeverity.Medium"/> when it reaches
    /// <see cref="NPlusOneGuardOptions.LowSeverityThreshold"/> but stays below
    /// <see cref="NPlusOneGuardOptions.MediumSeverityThreshold"/>, and
    /// <see cref="NPlusOneSeverity.Low"/> otherwise.
    /// </summary>
    /// <param name="fp">Отпечаток запроса.</param>
    /// <param name="options">Параметры детекции N+1.</param>
    /// <returns>Инцидент N+1, если счётчик в окне превысил порог; иначе null.</returns>
    public NPlusOneIncident? Record(QueryFingerprint fp, NPlusOneGuardOptions options)
    {
        var now = DateTimeOffset.UtcNow;

        // Counts are kept per active NPlusOneGuardScope; without one the scope part of the key is null (global).
        var scope = NPlusOneGuardScope.Current;
        if (scope is not null && !scope.TryAttach(this))
        {
            return null;
        }

        var key = new TrackingKey(scope, fp);

        // Очистка устаревших записей за пределами DetectionWindow
        CleanupOldRecords(now);

        // Добавление текущего timestamp
        var updatedTimestamps = _queryTimestamps.AddOrUpdate(
            key,
            _ => ImmutableList.Create(now),
            (_, existing) => existing.Add(now)
        );

        QueryTrackerLog.QueryObserved(_logger, fp.CommandTextHash, updatedTimestamps.Count);

        // Проверка на превышение порога
        if (updatedTimestamps.Count >= options.Threshold)
        {
            // A whitelisted fingerprint or call site suppresses the incident entirely.
            var whitelist = options.CallSiteWhitelist;
            if (whitelist is not null)
            {
                if (whitelist.IsFingerprintWhitelisted(fp.CommandTextHash))
                {
                    QueryTrackerLog.CallSiteWhitelisted(_logger, null, fp.CommandTextHash);
                    return null;
                }

                if (whitelist.IsWhitelisted(Environment.StackTrace))
                {
                    QueryTrackerLog.CallSiteWhitelisted(
                        _logger, _logger.IsEnabled(LogLevel.Debug) ? ExtractCallSite(options.MaxStackFrames) : null,
                        fp.CommandTextHash);
                    return null;
                }
            }

            // Determine severity based on configurable thresholds
            NPlusOneSeverity severity;
            if (updatedTimestamps.Count >= options.MediumSeverityThreshold)
            {
                severity = NPlusOneSeverity.High;
            }
            else if (updatedTimestamps.Count >= options.LowSeverityThreshold)
            {
                severity = NPlusOneSeverity.Medium;
            }
            else
            {
                severity = NPlusOneSeverity.Low;
            }

            var incident = new NPlusOneIncident
            {
                SqlQuery = fp.NormalizedSql,
                Count = updatedTimestamps.Count,
                Severity = severity,
                StackTrace = Environment.StackTrace,
                FirstSeenUtc = updatedTimestamps[0],
                WindowElapsed = now - updatedTimestamps[0]
            };

            // Capture call site if enabled
            incident.CallSite = ExtractCallSite(_options.MaxStackFrames);

            if (options.LogOnDetection)
            {
                var elapsedMs = (now - updatedTimestamps[0]).TotalMilliseconds;
                QueryTrackerLog.NPlus1Suspected(
                    _logger, incident.CallSite, incident.Count, elapsedMs, incident.Severity, incident.SqlQuery);
            }

            return incident;
        }

        return null;
    }

    /// <summary>
    /// Extracts the call site from the current stack trace, skipping EF Core, System, Microsoft,
    /// and frames belonging to this library. Returns a formatted string like
    /// "MethodName at FileName:line" or null if no suitable frame is found.
    /// </summary>
    /// <param name="maxStackFrames">The maximum number of stack frames to capture.</param>
    /// <returns>The formatted call site or null.</returns>
    private string? ExtractCallSite(int maxStackFrames)
    {
        if (_options.CaptureCallSites == CaptureCallSiteMode.Never)
        {
            return null;
        }

        try
        {
            var stack = new StackTrace(maxStackFrames, true);
            var frames = stack.GetFrames() ?? Array.Empty<StackFrame>();

            foreach (var frame in frames)
            {
                var method = frame.GetMethod();
                if (method == null)
                {
                    continue;
                }

                var declaringType = method.DeclaringType;
                if (declaringType == null)
                {
                    continue;
                }

                var typeName = declaringType.FullName ?? declaringType.Name;

                // Skip EF Core frames
                if (typeName.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase) ||
                    typeName.StartsWith("System.Data", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Skip generic System namespace frames, but allow common LINQ/Collections/Text namespaces
                if (typeName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) &&
                    !typeName.StartsWith("System.Linq", StringComparison.OrdinalIgnoreCase) &&
                    !typeName.StartsWith("System.Collections", StringComparison.OrdinalIgnoreCase) &&
                    !typeName.StartsWith("System.Text", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Skip other Microsoft.* frames
                if (typeName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Skip frames from this library
                if (typeName.StartsWith("EfCoreNPlusOneGuard", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // This is the first application frame
                var methodName = method.Name;
                var fileName = frame.GetFileName();
                var lineNumber = frame.GetFileLineNumber();

                var callSite = methodName;
                if (!string.IsNullOrEmpty(fileName))
                {
                    // Use only the file name, not the full path, for readability
                    var shortFileName = System.IO.Path.GetFileName(fileName);
                    callSite += " at " + shortFileName;
                    if (lineNumber > 0)
                    {
                        callSite += ":" + lineNumber;
                    }
                }

                return callSite;
            }
        }
        catch
        {
            // Swallow any exception – call site is optional.
        }

        return null;
    }

    /// <summary>
    /// Сбрасывает все сохранённые записи.
    /// </summary>
    public void Reset()
    {
        _queryTimestamps.Clear();
    }

    /// <summary>
    /// Removes every count recorded under <paramref name="scope"/>. Called when the scope is disposed.
    /// </summary>
    /// <param name="scope">The scope whose counts are discarded.</param>
    internal void DropScope(NPlusOneGuardScope.ScopeToken scope)
    {
        foreach (var key in _queryTimestamps.Keys)
        {
            if (ReferenceEquals(key.Scope, scope))
            {
                _queryTimestamps.TryRemove(key, out _);
            }
        }
    }

    /// <summary>
    /// Checks if a query should be ignored based on TagWith("nplus1:ignore") comments.
    /// EF Core's TagWith method adds SQL comments like: -- nplus1:ignore or /* nplus1:ignore */
    /// </summary>
    /// <param name="commandText">The SQL command text to check.</param>
    /// <returns>True if the query should be ignored; otherwise false.</returns>
    private bool ShouldIgnoreQuery(string commandText)
    {
        if (string.IsNullOrWhiteSpace(commandText))
        {
            return false;
        }

        // Supports both -- style comments (single line) and /* */ style comments (multi-line)

        // Remove string literals first to avoid false positives inside strings
        var withoutStrings = StringLiteralRegex().Replace(commandText, "''");

        return SingleLineIgnoreRegex().IsMatch(withoutStrings) || BlockIgnoreRegex().IsMatch(withoutStrings);
    }

    private readonly record struct TrackingKey(NPlusOneGuardScope.ScopeToken? Scope, QueryFingerprint Fingerprint);

    [GeneratedRegex("'[^']*'")]
    private static partial Regex StringLiteralRegex();

    [GeneratedRegex(@"--\s*nplus1:\s*ignore", RegexOptions.IgnoreCase)]
    private static partial Regex SingleLineIgnoreRegex();

    [GeneratedRegex(@"/\*\s*nplus1:\s*ignore\s*\*/", RegexOptions.IgnoreCase)]
    private static partial Regex BlockIgnoreRegex();

    private void CleanupOldRecords(DateTimeOffset now)
    {
        foreach (var kvp in _queryTimestamps)
        {
            var key = kvp.Key;
            var timestamps = kvp.Value;
            var cutoff = now.Subtract(_detectionWindow);
            var recentTimestamps = timestamps.Where(t => t >= cutoff).ToImmutableList();

            if (recentTimestamps.IsEmpty)
            {
                _queryTimestamps.TryRemove(key, out _);
            }
            else if (recentTimestamps.Count != timestamps.Count)
            {
                _queryTimestamps.TryUpdate(key, recentTimestamps, timestamps);
            }
        }
    }

    /// <summary>
    /// Tracks query execution count (backward compatibility method).
    /// </summary>
    /// <param name="commandText">The SQL command text.</param>
    /// <param name="onDetected">Optional callback invoked when an N+1 incident is detected.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="commandText"/> is <see langword="null"/>.</exception>
    /// <exception cref="NPlusOneDetectedException">Thrown when an incident is detected and <see cref="NPlusOneGuardOptions.ThrowOnDetection"/> is <see langword="true"/>.</exception>
    public void TrackExecution(string commandText, Action<NPlusOneIncident>? onDetected = null)
    {
        if (commandText is null)
        {
            throw new ArgumentNullException(nameof(commandText));
        }

        // Check for TagWith("nplus1:ignore") comments before tracking
        if (ShouldIgnoreQuery(commandText))
        {
            return;
        }

        var fp = QueryFingerprint.Create(commandText, "QueryTracker.TrackExecution");
        var incident = Record(fp, _options);

        if (incident != null)
        {
            onDetected?.Invoke(incident);

            if (_options.ThrowOnDetection)
            {
                throw new NPlusOneDetectedException(incident);
            }
        }
    }
}
