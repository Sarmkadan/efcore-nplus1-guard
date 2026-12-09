// Copyright (c) 2023-present EF Core N+1 Guard contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

#nullable enable

using System;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// The exception that is thrown when a <see cref="CallSiteWhitelist"/> entry is malformed,
/// e.g. an empty or whitespace-only value, a missing required property, or a pattern that
/// cannot be compiled. Carries the entry position and offending value for diagnostics.
/// </summary>
public sealed class WhitelistParseException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="WhitelistParseException"/> class.
    /// </summary>
    /// <param name="reason">A short description of what is wrong with the entry.</param>
    /// <param name="lineNumber">
    /// The 1-based position of the offending entry in the configuration, or <see langword="null"/>
    /// when the problem is not tied to a specific entry.
    /// </param>
    /// <param name="pattern">The offending value (pattern, type name, or hash), if any.</param>
    /// <param name="innerException">The underlying exception, if any.</param>
    public WhitelistParseException(string reason, int? lineNumber = null, string? pattern = null, Exception? innerException = null)
        : base(BuildMessage(reason, lineNumber, pattern), innerException)
    {
        Reason = reason;
        LineNumber = lineNumber;
        Pattern = pattern;
    }

    /// <summary>
    /// Gets the short description of what is wrong with the entry, without location details.
    /// </summary>
    public string Reason { get; }

    /// <summary>
    /// Gets the 1-based position of the offending entry in the configuration, or <see langword="null"/>
    /// if the error is not tied to a specific entry.
    /// </summary>
    public int? LineNumber { get; }

    /// <summary>
    /// Gets the offending value (pattern, type name, or fingerprint hash), or <see langword="null"/> if none.
    /// </summary>
    public string? Pattern { get; }

    private static string BuildMessage(string reason, int? lineNumber, string? pattern)
    {
        var location = lineNumber is { } line ? $"Whitelist entry {line}: " : "Whitelist: ";
        var value = pattern is null ? string.Empty : $" (value: '{pattern}')";
        return $"{location}{reason}{value}";
    }
}
