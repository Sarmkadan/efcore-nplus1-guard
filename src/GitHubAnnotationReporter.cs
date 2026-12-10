using System;
using System.Collections.Generic;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Reports N+1 incidents as GitHub Actions annotations.
/// Each incident is emitted as a ::warning:: annotation that appears directly in the CI logs
/// with clickable links to the source file and line number when available.
/// </summary>
public sealed class GitHubAnnotationReporter : IIncidentReporter
{
    private readonly bool _includeStackTrace;
    private readonly bool _includeCallSite;

    /// <summary>
    /// Initializes a new instance of the <see cref="GitHubAnnotationReporter"/> class.
    /// </summary>
    /// <param name="includeStackTrace">When <see langword="true"/>, includes stack trace information in the annotation message.</param>
    /// <param name="includeCallSite">When <see langword="true"/>, includes call site information in the annotation message.</param>
    public GitHubAnnotationReporter(bool includeStackTrace = false, bool includeCallSite = false)
    {
        _includeStackTrace = includeStackTrace;
        _includeCallSite = includeCallSite;
    }

    /// <summary>
    /// Reports a single incident as a GitHub Actions annotation.
    /// </summary>
    /// <param name="incident">The incident to report.</param>
    public void Report(NPlusOneIncident incident)
    {
        if (incident == null)
        {
            throw new ArgumentNullException(nameof(incident));
        }

        var message = BuildAnnotationMessage(incident);
        Console.Error.WriteLine(message);
    }


    private string BuildAnnotationMessage(NPlusOneIncident incident)
    {
        // GitHub Actions annotation format:
        // ::warning file={file},line={line}::{message}
        // ::error::{message} for errors
        // ::notice::{message} for notices

        var severity = "warning";
        string? file = null;
        string? line = null;
        var messageBuilder = new System.Text.StringBuilder();

        // Build the base message with incident details
        messageBuilder.Append($"N+1 Query Detected: {incident.Count} duplicate {(incident.Count == 1 ? "query" : "queries")}");

        if (!string.IsNullOrEmpty(incident.SqlQuery))
        {
            messageBuilder.Append($" | Query: {Truncate(incident.SqlQuery, 100)}");
        }

        messageBuilder.Append($" | Severity: {incident.Severity}");

        var baseMessage = messageBuilder.ToString();

        // Try to extract file and line information from stack trace
        if (_includeStackTrace && incident.StackTrace != null)
        {
            var stackFrames = incident.StackTrace.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (stackFrames.Length > 0)
            {
                // Look for file path and line number in stack frames
                // Format: "   at Namespace.Class.Method(File.cs:line 123)"
                foreach (var frame in stackFrames)
                {
                    var fileLineMatch = System.Text.RegularExpressions.Regex.Match(frame, @"in (.*?):line (\d+)");
                    if (fileLineMatch.Success)
                    {
                        file = fileLineMatch.Groups[1].Value.Trim();
                        line = fileLineMatch.Groups[2].Value;
                        break;
                    }

                    // Alternative format: "   at Namespace.Class.Method(File.cs:123)"
                    // Anchored on the closing parenthesis so drive letters such as "C:\" are not mistaken for line numbers
                    var altMatch = System.Text.RegularExpressions.Regex.Match(frame, @"\((.+?):(\d+)\)\s*$");
                    if (altMatch.Success)
                    {
                        file = altMatch.Groups[1].Value.Trim();
                        line = altMatch.Groups[2].Value;
                        break;
                    }
                }
            }
        }

        // If call site is available and enabled, use it for file/line
        if (_includeCallSite && !string.IsNullOrEmpty(incident.CallSite))
        {
            // Call site format: "FilePath.cs:line 123" or "FilePath.cs:123"
            var callSiteMatch = System.Text.RegularExpressions.Regex.Match(incident.CallSite, @"^(.+?):(?:line )?(\d+)$");
            if (callSiteMatch.Success)
            {
                file = callSiteMatch.Groups[1].Value.Trim();
                line = callSiteMatch.Groups[2].Value;
            }
            else
            {
                // Just use call site as file path
                file = incident.CallSite;
            }
        }

        // Omit file/line properties entirely when no source location is known
        var properties = new List<string>();
        if (file != null)
        {
            properties.Add($"file={EscapeProperty(file)}");
            if (line != null)
            {
                properties.Add($"line={line}");
            }
        }

        var propertyText = properties.Count == 0 ? string.Empty : " " + string.Join(",", properties);
        return $"::{severity}{propertyText}::{EscapeData(baseMessage)}";
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return value.Length <= maxLength ? value : value.Substring(0, maxLength) + "...";
    }

    /// <summary>
    /// Escapes message data per the GitHub Actions workflow-commands spec, so that
    /// newlines in SQL cannot terminate the command and start a new one.
    /// </summary>
    private static string EscapeData(string value) =>
        value.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");

    /// <summary>
    /// Escapes a property value (file, line) per the GitHub Actions workflow-commands spec.
    /// </summary>
    private static string EscapeProperty(string value) =>
        EscapeData(value).Replace(":", "%3A").Replace(",", "%2C");
}