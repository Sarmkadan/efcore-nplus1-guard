using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// A detector for duplicate queries.
/// </summary>
/// <remarks>
/// This class tracks the frequency of queries and returns groups of queries that have been executed more than a specified threshold.
/// </remarks>
public class DuplicateQueryDetector
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateQueryDetector"/> class.
    /// </summary>
    /// <param name="threshold">The minimum number of times a query must be executed to be considered a duplicate.</param>
    public DuplicateQueryDetector(int threshold = 2)
    {
        _threshold = threshold;
    }

    private readonly int _threshold;

    /// <summary>
    /// A dictionary mapping query keys to their execution counts.
    /// </summary>
    private readonly Dictionary<(string sql, string? parameters), int> _queryCounts = new();

    /// <summary>
    /// Guards <see cref="_queryCounts"/>. Recording can run concurrently across DbContexts, so every access takes this lock.
    /// </summary>
    private readonly object _sync = new();

    /// <summary>
    /// Gets the threshold value.
    /// </summary>
    /// <returns>The threshold value.</returns>
    public int GetThreshold()
    {
        return _threshold;
    }

    /// <summary>
    /// Records a query execution.
    /// </summary>
    /// <param name="sql">The SQL query.</param>
    /// <param name="parameters">The query parameters.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="sql"/> is null, empty, or whitespace.</exception>
    public void Record(string sql, string? parameters)
    {
        Increment(sql, parameters);
    }

    /// <summary>
    /// Increments the execution count for a query under the lock and returns the count produced by this increment.
    /// </summary>
    private int Increment(string sql, string? parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);

        lock (_sync)
        {
            // Single hash lookup: returns a reference to the existing slot or to a newly added zeroed slot.
            ref int count = ref CollectionsMarshal.GetValueRefOrAddDefault(_queryCounts, (sql, parameters), out _);
            return ++count;
        }
    }

    /// <summary>
    /// Asynchronously records a query execution. Intended for use from async interceptor hooks
    /// (for example <c>ReaderExecutingAsync</c>). No I/O is performed, so the operation completes synchronously.
    /// </summary>
    /// <param name="sql">The SQL query.</param>
    /// <param name="parameters">The query parameters.</param>
    /// <param name="cancellationToken">A token that cancels the operation before the execution is recorded.</param>
    /// <returns>A task that completes when the execution has been recorded.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="sql"/> is null, empty, or whitespace.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled before recording.</exception>
    public ValueTask RecordAsync(string sql, string? parameters, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Record(sql, parameters);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Records a query execution and reports whether that query has reached the duplicate threshold.
    /// Intended for use from async interceptor hooks. No I/O is performed, so the operation completes synchronously.
    /// </summary>
    /// <param name="sql">The SQL query.</param>
    /// <param name="parameters">The query parameters.</param>
    /// <param name="cancellationToken">A token that cancels the operation before the execution is recorded.</param>
    /// <returns>
    /// The duplicate group for this query when its execution count is at or above the threshold; otherwise <see langword="null"/>.
    /// </returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="sql"/> is null, empty, or whitespace.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled before recording.</exception>
    public ValueTask<DuplicateQueryGroup?> AnalyzeAsync(string sql, string? parameters, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var count = Increment(sql, parameters);

        if (count >= _threshold)
        {
            return ValueTask.FromResult<DuplicateQueryGroup?>(new DuplicateQueryGroup
            {
                Sql = sql,
                Parameters = parameters,
                Count = count
            });
        }

        return ValueTask.FromResult<DuplicateQueryGroup?>(null);
    }

    /// <summary>
    /// Asynchronously gets the groups of duplicate queries.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    /// <returns>A task that resolves to the list of duplicate query groups.</returns>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled.</exception>
    public Task<IReadOnlyList<DuplicateQueryGroup>> GetDuplicatesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetDuplicates());
    }

    /// <summary>
    /// Gets the groups of duplicate queries.
    /// </summary>
    /// <returns>A list of duplicate query groups.</returns>
    public IReadOnlyList<DuplicateQueryGroup> GetDuplicates()
    {
        var result = new List<DuplicateQueryGroup>();
        lock (_sync)
        {
            foreach (var kvp in _queryCounts)
            {
                if (kvp.Value >= _threshold)
                {
                    result.Add(new DuplicateQueryGroup
                    {
                        Sql = kvp.Key.sql,
                        Parameters = kvp.Key.parameters,
                        Count = kvp.Value
                    });
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Clears the query execution counts.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _queryCounts.Clear();
        }
    }

    /// <summary>
    /// A group of duplicate queries.
    /// </summary>
    public class DuplicateQueryGroup
    {
        /// <summary>
        /// Gets the SQL query.
        /// </summary>
        public string Sql { get; set; } = string.Empty;

        /// <summary>
        /// Gets the query parameters.
        /// </summary>
        public string? Parameters { get; set; }

        /// <summary>
        /// Gets the number of times the query has been executed.
        /// </summary>
        public int Count { get; set; }

        /// <summary>
        /// Returns a concise, informative string representation of this duplicate query group.
        /// </summary>
        /// <returns>A string containing the SQL, parameters, and execution count.</returns>
        public override string ToString() => $"DuplicateQueryGroup {{ Sql = {Sql}, Parameters = {Parameters}, Count = {Count} }}";
    }
}
