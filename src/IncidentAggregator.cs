using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Collects N+1 incidents in-memory and groups them by fingerprint.
/// Thread-safe implementation with bounded capacity and time-window filtering.
/// </summary>
/// <remarks>
/// At most <c>maxTrackedFingerprints</c> fingerprints are tracked. When a new fingerprint arrives
/// at capacity, the least recently used fingerprint is evicted together with all of its incidents,
/// so <see cref="All"/>, <see cref="GetScanSummary"/> and <see cref="BuildSummaryText"/> only reflect
/// the fingerprints currently tracked. A single fingerprint's incident list is not capped.
/// </remarks>
public sealed class IncidentAggregator
{
    // All fields below are read and written only while holding _lruLock.
    private readonly ConcurrentDictionary<string, List<NPlusOneIncident>> _incidentsByFingerprint = new();

    // Tracks the most recent time a fingerprint was seen for LRU eviction.
    private readonly ConcurrentDictionary<string, DateTime> _lastSeenByFingerprint = new();

    // Configuration options
    private readonly int _maxTrackedFingerprints;
    private readonly TimeSpan? _timeWindow;

    // LRU state: _lruList is ordered least -> most recently used; _lruNodes gives O(1) access to a fingerprint's node.
    private readonly LinkedList<string> _lruList = new();
    private readonly Dictionary<string, LinkedListNode<string>> _lruNodes = new();
    private readonly object _lruLock = new();

    // Count of incidents that a reporter could not persist after exhausting its retries.
    private int _droppedIncidents;

    /// <summary>
    /// Gets the number of incidents that a reporter failed to persist after exhausting
    /// its write retries (e.g. due to a locked file, permission errors, or a full disk)
    /// and had to drop instead of taking down the observed application.
    /// </summary>
    /// <value>The total count of dropped incidents observed so far.</value>
    public int DroppedIncidents => Volatile.Read(ref _droppedIncidents);

    /// <summary>
    /// Records that a reporter dropped an incident because it could not be persisted
    /// after exhausting its write retries. Safe to call from any thread.
    /// </summary>
    public void RecordDroppedIncident()
    {
        Interlocked.Increment(ref _droppedIncidents);
    }

    /// <summary>
    /// Represents a fingerprint offender with its occurrence count and the last time it was seen.
    /// </summary>
    /// <param name="Fingerprint">The query fingerprint.</param>
    /// <param name="Count">The number of times this fingerprint occurred.</param>
    /// <param name="LastSeen">The last time this fingerprint was seen in UTC.</param>
    public sealed record TopOffender(string Fingerprint, int Count, DateTime LastSeen)
    {
        /// <summary>
        /// Gets whether this offender is within the configured time window.
        /// </summary>
        /// <param name="timeWindow">The time window to check against. If null, always returns true.</param>
        /// <returns>True if the offender is within the time window; otherwise, false.</returns>
        public bool IsWithinTimeWindow(TimeSpan? timeWindow)
        {
            if (timeWindow is null)
            {
                return true;
            }

            var age = DateTime.UtcNow - LastSeen;
            return age <= timeWindow.Value;
        }
    }

    /// <summary>
    /// Represents a scan summary containing aggregated incident data.
    /// </summary>
    /// <param name="TotalQueries">Total number of queries tracked.</param>
    /// <param name="UniqueFingerprints">Number of unique query fingerprints.</param>
    /// <param name="TopOffenders">Top 5 fingerprint offenders by occurrence count.</param>
    public sealed record Summary(int TotalQueries, int UniqueFingerprints, IReadOnlyList<TopOffender> TopOffenders);

    /// <summary>
    /// Initializes a new instance of the <see cref="IncidentAggregator"/> class with default settings.
    /// </summary>
    public IncidentAggregator()
        : this(maxTrackedFingerprints: 10_000, timeWindow: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IncidentAggregator"/> class with custom settings.
    /// </summary>
    /// <param name="maxTrackedFingerprints">Maximum number of unique fingerprints to track before evicting old entries. Default is 10,000.</param>
    /// <param name="timeWindow">Optional time window for filtering incidents. If null, all incidents are tracked indefinitely.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="maxTrackedFingerprints"/> is less than 1, or if
    /// <paramref name="timeWindow"/> is non-null and not positive.
    /// </exception>
    public IncidentAggregator(int maxTrackedFingerprints = 10_000, TimeSpan? timeWindow = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTrackedFingerprints, 1);
        if (timeWindow.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeWindow.Value, TimeSpan.Zero, nameof(timeWindow));
        }

        _maxTrackedFingerprints = maxTrackedFingerprints;
        _timeWindow = timeWindow;
    }

    /// <summary>
    /// Gets a summary of the collected incidents including total count, unique fingerprints,
    /// and top offenders. This data can be consumed by reporters to provide scan summaries.
    /// </summary>
    /// <param name="timeWindow">Optional time window to filter incidents. If null, uses the aggregator's configured time window.</param>
    /// <returns>A summary of the collected incidents.</returns>
    public Summary GetScanSummary(TimeSpan? timeWindow = null)
    {
        lock (_lruLock)
        {
            var effectiveTimeWindow = timeWindow ?? _timeWindow;
            var totalCount = _incidentsByFingerprint.Values.Sum(list => list.Count);
            var uniqueCount = _incidentsByFingerprint.Count;
            var offenders = GetTopOffenders(5, effectiveTimeWindow);

            return new Summary(
                TotalQueries: totalCount,
                UniqueFingerprints: uniqueCount,
                TopOffenders: offenders
            );
        }
    }

    /// <summary>
    /// Adds an incident to the aggregator.
    /// </summary>
    /// <param name="incident">The incident to add.</param>
    /// <exception cref="ArgumentNullException">Thrown if incident is null.</exception>
    public void Add(NPlusOneIncident incident)
    {
        ArgumentNullException.ThrowIfNull(incident);

        var fingerprint = incident.SqlQuery ?? string.Empty;
        var now = DateTime.UtcNow;

        lock (_lruLock)
        {
            if (_lruNodes.TryGetValue(fingerprint, out var node))
            {
                // Known fingerprint: move it to the most-recently-used end.
                _lruList.Remove(node);
                _lruList.AddLast(node);
            }
            else
            {
                // New fingerprint: make room first so the tracked count never exceeds capacity.
                if (_lruNodes.Count >= _maxTrackedFingerprints)
                {
                    // Evict the least recently used fingerprint together with its incidents.
                    var oldest = _lruList.First!;
                    _lruList.RemoveFirst();
                    _lruNodes.Remove(oldest.Value);
                    _incidentsByFingerprint.TryRemove(oldest.Value, out _);
                    _lastSeenByFingerprint.TryRemove(oldest.Value, out _);
                }

                _lruNodes[fingerprint] = _lruList.AddLast(fingerprint);
            }

            if (!_incidentsByFingerprint.TryGetValue(fingerprint, out var incidents))
            {
                incidents = new List<NPlusOneIncident>();
                _incidentsByFingerprint[fingerprint] = incidents;
            }

            incidents.Add(incident);
            _lastSeenByFingerprint[fingerprint] = now;
        }
    }

    /// <summary>
    /// Gets the count of incidents grouped by fingerprint.
    /// </summary>
    /// <returns>A read‑only dictionary mapping fingerprints to incident counts.</returns>
    public IReadOnlyDictionary<string, int> CountsByFingerprint()
    {
        lock (_lruLock)
        {
            var result = new Dictionary<string, int>(_incidentsByFingerprint.Count);
            foreach (var kvp in _incidentsByFingerprint)
            {
                result[kvp.Key] = kvp.Value.Count;
            }

            return result;
        }
    }

    /// <summary>
    /// Gets all collected incidents for the fingerprints currently tracked. Incidents of evicted
    /// fingerprints are not included. Order is grouped by fingerprint, not by arrival time.
    /// </summary>
    /// <returns>A read‑only list of all incidents.</returns>
    public IReadOnlyList<NPlusOneIncident> All()
    {
        lock (_lruLock)
        {
            return _incidentsByFingerprint.Values.SelectMany(list => list).ToList().AsReadOnly();
        }
    }

    /// <summary>
    /// Builds a human‑readable summary text of the collected incidents.
    /// </summary>
    /// <param name="timeWindow">Optional time window to filter incidents. If null, uses the aggregator's configured time window.</param>
    /// <returns>A summary string.</returns>
    public string BuildSummaryText(TimeSpan? timeWindow = null)
    {
        lock (_lruLock)
        {
            var effectiveTimeWindow = timeWindow ?? _timeWindow;

            var totalCount = _incidentsByFingerprint.Values.Sum(list => list.Count);
            if (totalCount == 0)
            {
                return "No N+1 incidents detected.";
            }

            var uniqueCount = _incidentsByFingerprint.Count;
            var groupedCount = _incidentsByFingerprint
                .Where(kvp => kvp.Value.Count > 1)
                .Sum(kvp => kvp.Value.Count);

            var builder = new StringBuilder();
            builder.AppendLine($"N+1 Guard Summary ({DateTime.UtcNow:yyyy-MM-dd HH:mm:ss UTC})");
            builder.AppendLine();
            builder.AppendLine($"Total incidents: {totalCount}");
            builder.AppendLine($"Unique query fingerprints: {uniqueCount}");
            builder.AppendLine($"Total duplicate queries: {groupedCount}");
            builder.AppendLine();

            if (uniqueCount > 0)
            {
                builder.AppendLine("Top fingerprints by occurrence:");
                foreach (var kvp in _incidentsByFingerprint
                    .OrderByDescending(kvp => kvp.Value.Count)
                    .Take(10))
                {
                    builder.AppendLine($" {kvp.Value.Count}x: {kvp.Key}");
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>
    /// Returns the top <paramref name="n"/> fingerprints with the highest total execution counts,
    /// ordered descending. Each entry includes the fingerprint, its count, and the last‑seen timestamp.
    /// </summary>
    /// <param name="n">The maximum number of offenders to return.</param>
    /// <param name="timeWindow">Optional time window to filter incidents. If null, all incidents are considered.</param>
    /// <returns>A read‑only list of <see cref="TopOffender"/> records.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if n is less than 0.</exception>
    public IReadOnlyList<TopOffender> GetTopOffenders(int n, TimeSpan? timeWindow = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(n);

        var effectiveTimeWindow = timeWindow ?? _timeWindow;

        lock (_lruLock)
        {
            var offenders = _incidentsByFingerprint
                .Select(kvp => new TopOffender(
                    Fingerprint: kvp.Key,
                    Count: kvp.Value.Count,
                    LastSeen: _lastSeenByFingerprint.TryGetValue(kvp.Key, out var dt) ? dt : DateTime.MinValue))
                .Where(o => !effectiveTimeWindow.HasValue || o.IsWithinTimeWindow(effectiveTimeWindow))
                .OrderByDescending(o => o.Count)
                .ThenByDescending(o => o.LastSeen)
                .Take(n)
                .ToList();

            return offenders;
        }
    }

    /// <summary>
    /// Clears all collected incidents.
    /// </summary>
    public void Clear()
    {
        lock (_lruLock)
        {
            _incidentsByFingerprint.Clear();
            _lastSeenByFingerprint.Clear();
            _lruNodes.Clear();
            _lruList.Clear();
        }
    }
}
