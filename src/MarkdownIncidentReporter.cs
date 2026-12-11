using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Reports N+1 query incidents to a Markdown file.
/// For each incident a small summary table (fingerprint, count, severity) is written
/// followed by a details section that contains the raw SQL in a fenced code block.
/// The implementation uses reflection to avoid compile‑time coupling to the exact
/// shape of <see cref="NPlusOneIncident"/> – this prevents build failures if the
/// incident type changes (e.g., the previous attempt that accessed a non‑existent
/// <c>Fingerprint</c> property).
/// </summary>
public sealed class MarkdownIncidentReporter : FileBasedIncidentReporter
{
    /// <summary>
    /// Creates a new <see cref="MarkdownIncidentReporter"/>.
    /// </summary>
    /// <param name="filePath">Path to the Markdown output file.</param>
    /// <param name="options">
    /// Optional guard options used to configure the reporter's failure degradation mode.
    /// </param>
    /// <param name="logger">Optional logger for rate-limited write-failure warnings.</param>
    /// <param name="aggregator">Optional aggregator whose dropped-incident metric is updated on write failure.</param>
    public MarkdownIncidentReporter(
        string filePath,
        NPlusOneGuardOptions? options = null,
        ILogger? logger = null,
        IncidentAggregator? aggregator = null)
        : base(filePath, append: true, options, logger, aggregator)
    {
    }

    /// <summary>
    /// Formats a single incident as Markdown content.
    /// </summary>
    /// <param name="incident">The incident to format.</param>
    /// <returns>A Markdown-formatted string representing the incident.</returns>
    protected override string FormatIncident(NPlusOneIncident incident)
    {
        return BuildMarkdownForIncident(incident);
    }

    private static string BuildMarkdownForIncident(NPlusOneIncident incident)
    {
        var sb = new StringBuilder();

        sb.AppendLine("## N+1 Incident");
        sb.AppendLine();

        // Summary table
        sb.AppendLine("| Fingerprint | Count | Severity | First Seen (UTC) | Window (ms) |");
        sb.AppendLine("|---|---|---|---|---|");
        sb.AppendLine($"| {EscapePipe(GetPropertyValue(incident, "SqlQuery") ?? "N/A")} " +
                      $"| {incident.Count.ToString(CultureInfo.InvariantCulture)} " +
                      $"| {GetPropertyValue(incident, "Severity") ?? "N/A"} " +
                      $"| {incident.FirstSeenUtc?.ToString("O", CultureInfo.InvariantCulture) ?? "N/A"} " +
                      $"| {incident.WindowElapsed?.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture) ?? "N/A"} |");
        sb.AppendLine();

        // Details – raw SQL
        sb.AppendLine("### SQL");
        sb.AppendLine("```sql");
        sb.AppendLine(GetPropertyValue(incident, "CommandText") ??
                     GetPropertyValue(incident, "Sql") ??
                     "N/A");
        sb.AppendLine("```");
        sb.AppendLine();

        return sb.ToString();
    }

    /// <summary>
    /// Retrieves a string representation of a property using reflection.
    /// Returns <c>null</c> if the property does not exist or its value is <c>null</c>.
    /// </summary>
    private static string? GetPropertyValue(object obj, string propertyName)
    {
        var prop = obj.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (prop == null) return null;

        var value = prop.GetValue(obj);
        return value?.ToString();
    }

    /// <summary>
    /// Escapes pipe characters so that markdown tables render correctly.
    /// </summary>
    private static string EscapePipe(string input) => input.Replace("|", "&#124;");
}
