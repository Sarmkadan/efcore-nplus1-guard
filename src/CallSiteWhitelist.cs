#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// A whitelist of call‑site signatures for which the N+1 guard should be ignored.
/// Supports exact type/method entries, glob-style wildcard patterns, and query
/// fingerprint-hash entries, each with an optional expiry date so suppressions do
/// not silently live forever.
/// </summary>
public sealed class CallSiteWhitelist
{
    private abstract class Entry
    {
        /// <summary>UTC instant after which this entry is no longer honored, if any.</summary>
        public DateTimeOffset? ExpiresAtUtc { get; init; }

        /// <summary>Whether this entry has ever produced a match via <see cref="IsWhitelisted"/> or <see cref="IsFingerprintWhitelisted"/>.</summary>
        public bool Matched
        {
            get => Volatile.Read(ref _matched);
            set => Volatile.Write(ref _matched, value);
        }

        private bool _matched;

        public bool IsExpired(DateTimeOffset now) => ExpiresAtUtc is { } expiry && now >= expiry;

        /// <summary>A human-readable label used for diagnostics/logging.</summary>
        public abstract string Describe();
    }

    private sealed class ExactEntry : Entry
    {
        public string TypeName { get; }
        public string? MethodName { get; }

        public ExactEntry(string typeName, string? methodName)
        {
            TypeName = typeName;
            MethodName = methodName;
        }

        public override string Describe() =>
            MethodName is null ? $"exact:{TypeName}" : $"exact:{TypeName}.{MethodName}";
    }

    private sealed class PatternEntry : Entry
    {
        public string Pattern { get; }
        public Regex Regex { get; }
private readonly ConcurrentDictionary<string, Regex> _patternCache;

        public PatternEntry(string pattern, ConcurrentDictionary<string, Regex> patternCache)
        {
            Pattern = pattern;
_patternCache = patternCache ?? throw new ArgumentNullException(nameof(patternCache));
            // Escape regex meta characters except '*', then replace '*' with '.*'
            var escaped = Regex.Escape(pattern).Replace(@"\*", ".*");
            // Cache the compiled regex to avoid recompiling the same pattern multiple times
            try
            {
                Regex = _patternCache.GetOrAdd(pattern, p => new Regex($"^{escaped}$", RegexOptions.Compiled));
            }
            catch (RegexParseException ex)
            {
                throw new WhitelistParseException("Pattern cannot be compiled.", null, pattern, ex);
            }
        }

        public override string Describe() => $"pattern:{Pattern}";
    }

    private sealed class FingerprintEntry : Entry
    {
        public string FingerprintHash { get; }

        public FingerprintEntry(string fingerprintHash) => FingerprintHash = fingerprintHash;

        public override string Describe() => $"fingerprint:{FingerprintHash}";
    }

    // Copy-on-write: writers publish a new list via ImmutableInterlocked, readers take a
    // snapshot with Volatile.Read and never observe a collection being modified. An
    // ImmutableList (a reference type) is used rather than ImmutableArray (a struct) so that
    // Volatile/Interlocked apply, and so the reflection-based access in CallSiteWhitelistValidation
    // and CallSiteWhitelistJsonExtensions can still treat the field as IList/IEnumerable.
    private ImmutableList<Entry> _entries = ImmutableList<Entry>.Empty;
private readonly ConcurrentDictionary<string, Regex> _patternCache = new();

    /// <summary>
    /// Adds an exact type/method pair to the whitelist.
    /// </summary>
    /// <param name="typeName">Fully qualified type name.</param>
    /// <param name="methodName">Optional method name. If null, any method of the type is whitelisted.</param>
    /// <param name="expiresAtUtc">Optional UTC instant after which this entry stops matching.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="typeName"/> is null or whitespace.</exception>
    public void Add(string typeName, string? methodName = null, DateTimeOffset? expiresAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);

        AddEntry(new ExactEntry(typeName, methodName) { ExpiresAtUtc = expiresAtUtc });
    }

    /// <summary>
    /// Adds a wildcard pattern to the whitelist. Supports '*' as a wildcard, e.g.
    /// <c>MyApp.Services.ReportService.*</c>. A frame matches when the pattern matches either the
    /// type name (<c>MyApp.Services.ReportService</c>) or the type-qualified method name
    /// (<c>MyApp.Services.ReportService.LoadAsync</c>), so <c>MyApp.Services.ReportService.Load*</c>
    /// matches methods whose names start with "Load".
    /// </summary>
    /// <param name="wildcardPattern">Pattern to match type names.</param>
    /// <param name="expiresAtUtc">Optional UTC instant after which this entry stops matching.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="wildcardPattern"/> is null or whitespace.</exception>
    public void AddPattern(string wildcardPattern, DateTimeOffset? expiresAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wildcardPattern);

        AddEntry(new PatternEntry(wildcardPattern, _patternCache) { ExpiresAtUtc = expiresAtUtc });
    }

    /// <summary>
    /// Attempts to add a wildcard pattern to the whitelist without throwing. Unlike
    /// <see cref="AddPattern"/>, a malformed pattern (empty, whitespace-only, or not compilable)
    /// is reported through <paramref name="error"/> and the whitelist is left unchanged.
    /// </summary>
    /// <param name="wildcardPattern">Pattern to match type names.</param>
    /// <param name="error">The parse error if the pattern was rejected; otherwise null.</param>
    /// <param name="expiresAtUtc">Optional UTC instant after which this entry stops matching.</param>
    /// <returns>True if the pattern was added; otherwise false.</returns>
    public bool TryAddPattern(string wildcardPattern, out WhitelistParseException? error, DateTimeOffset? expiresAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(wildcardPattern))
        {
            error = new WhitelistParseException("Pattern is empty or whitespace.", null, wildcardPattern);
            return false;
        }

        try
        {
            AddPattern(wildcardPattern, expiresAtUtc);
            error = null;
            return true;
        }
        catch (WhitelistParseException ex)
        {
            error = ex;
            return false;
        }
    }

    /// <summary>
    /// Attempts to parse a whitelist from its JSON configuration representation without throwing.
    /// Malformed JSON and malformed entries (empty values, missing properties, unknown entry types,
    /// patterns that cannot be compiled) both yield <see langword="false"/>; the reason is returned in
    /// <paramref name="error"/>, and <see cref="WhitelistParseException.LineNumber"/> identifies the
    /// 1-based position of the offending entry when it is known.
    /// </summary>
    /// <param name="json">The JSON array of whitelist entries.</param>
    /// <param name="whitelist">The parsed whitelist if successful; otherwise null.</param>
    /// <param name="error">The parse error if parsing failed; otherwise null.</param>
    /// <returns>True if the whitelist was parsed; otherwise false.</returns>
    public static bool TryParse(string json, out CallSiteWhitelist? whitelist, out WhitelistParseException? error)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            whitelist = null;
            error = new WhitelistParseException("Whitelist JSON is empty or whitespace.");
            return false;
        }

        try
        {
            whitelist = CallSiteWhitelistJsonExtensions.FromJson(json);
            if (whitelist is null)
            {
                error = new WhitelistParseException("Whitelist JSON must be an array of entries, not null.");
                return false;
            }

            error = null;
            return true;
        }
        catch (WhitelistParseException ex)
        {
            whitelist = null;
            error = ex;
            return false;
        }
        catch (System.Text.Json.JsonException ex)
        {
            whitelist = null;
            error = new WhitelistParseException($"Invalid JSON: {ex.Message}", null, null, ex);
            return false;
        }
    }

    /// <summary>
    /// Adds a query-fingerprint hash entry to the whitelist. Fingerprint hashes are stable
    /// across line-number shifts, unlike call-site strings, and are matched via
    /// <see cref="IsFingerprintWhitelisted"/> against <see cref="QueryFingerprint.CommandTextHash"/>.
    /// </summary>
    /// <param name="fingerprintHash">The fingerprint hash to whitelist.</param>
    /// <param name="expiresAtUtc">Optional UTC instant after which this entry stops matching.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="fingerprintHash"/> is null or whitespace.</exception>
    public void AddFingerprint(string fingerprintHash, DateTimeOffset? expiresAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(fingerprintHash);

        AddEntry(new FingerprintEntry(fingerprintHash) { ExpiresAtUtc = expiresAtUtc });
    }

    private void AddEntry(Entry entry) =>
        ImmutableInterlocked.Update(ref _entries, static (list, e) => list.Add(e), entry);

    private readonly record struct CallFrame(string TypeName, string MethodName);

    private static readonly Regex AsyncStateMachineType = new(@"^<(?<method>[^>]+)>d__\d+$", RegexOptions.CultureInvariant);
    private static readonly Regex LambdaMethod = new(@"^<(?<method>[^>]+)>[bg]__", RegexOptions.CultureInvariant);
    private static readonly Regex GenericArity = new("`[0-9]+", RegexOptions.CultureInvariant);

    // Parses "at Ns.Type.Method (...)" into a frame whose type is arity-free ("Ns.Type`1" -> "Ns.Type")
    // and whose method is the user-written name: "Ns.Type.<LoadAsync>d__5.MoveNext" and
    // "Ns.Type+<LoadAsync>d__5.MoveNext" both map to Ns.Type.LoadAsync, and "Ns.Type.<Main>b__0_0"
    // maps to Ns.Type.Main. Generic argument lists such as "[T]" or "[System.String]" are removed before
    // the last '.' is located. Lines that do not start with the English "at " prefix are not parsed.
    private static bool TryParseFrame(string line, out CallFrame frame)
    {
        frame = default;

        var trimmed = line.Trim();
        if (!trimmed.StartsWith("at ", StringComparison.Ordinal))
            return false;

        var afterAt = trimmed.Substring(3).Trim();
        var endIndex = afterAt.IndexOf('(');
        if (endIndex < 0)
            endIndex = afterAt.IndexOf(' ');
        if (endIndex < 0)
            endIndex = afterAt.Length;

        var fullMethod = StripGenericArguments(afterAt.Substring(0, endIndex).Trim());

        var lastDot = fullMethod.LastIndexOf('.');
        if (lastDot < 0)
            return false; // cannot parse

        var typeName = GenericArity.Replace(fullMethod.Substring(0, lastDot), string.Empty);
        var methodName = fullMethod.Substring(lastDot + 1);

        var separator = typeName.LastIndexOfAny(new[] { '.', '+' });
        if (separator >= 0)
        {
            var stateMachine = AsyncStateMachineType.Match(typeName.Substring(separator + 1));
            if (stateMachine.Success)
            {
                frame = new CallFrame(typeName.Substring(0, separator), stateMachine.Groups["method"].Value);
                return true;
            }
        }

        var lambda = LambdaMethod.Match(methodName);
        if (lambda.Success)
            methodName = lambda.Groups["method"].Value;

        frame = new CallFrame(typeName, methodName);
        return true;
    }

    private static string StripGenericArguments(string name)
    {
        if (name.IndexOf('[') < 0)
            return name;

        var builder = new StringBuilder(name.Length);
        var depth = 0;
        foreach (var c in name)
        {
            if (c == '[')
                depth++;
            else if (c == ']')
                depth = Math.Max(0, depth - 1);
            else if (depth == 0)
                builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Determines whether any frame in the provided stack trace matches a non-expired
    /// exact or pattern whitelist entry. Matching entries are marked as matched for
    /// dead-suppression diagnostics.
    /// </summary>
    /// <param name="stackTrace">The stack trace string.</param>
    /// <returns>True if a match is found; otherwise false.</returns>
    public bool IsWhitelisted(string stackTrace)
    {
        if (string.IsNullOrEmpty(stackTrace))
            return false;

        var now = DateTimeOffset.UtcNow;
        var entries = Volatile.Read(ref _entries);

        foreach (var line in stackTrace.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParseFrame(line, out var frame))
                continue;

            foreach (var entry in entries)
            {
                if (entry.IsExpired(now))
                    continue;

                switch (entry)
                {
                    case ExactEntry exact when string.Equals(exact.TypeName, frame.TypeName, StringComparison.Ordinal)
                        && (exact.MethodName == null || string.Equals(exact.MethodName, frame.MethodName, StringComparison.Ordinal)):
                        exact.Matched = true;
                        return true;
                    case PatternEntry pattern when pattern.Regex.IsMatch(frame.TypeName)
                        || pattern.Regex.IsMatch(frame.TypeName + "." + frame.MethodName):
                        pattern.Matched = true;
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether the given query fingerprint hash matches a non-expired
    /// fingerprint whitelist entry. Matching entries are marked as matched for
    /// dead-suppression diagnostics.
    /// </summary>
    /// <param name="fingerprintHash">The fingerprint hash to check, typically <see cref="QueryFingerprint.CommandTextHash"/>.</param>
    /// <returns>True if a fingerprint entry matches; otherwise false.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="fingerprintHash"/> is null or whitespace.</exception>
    public bool IsFingerprintWhitelisted(string fingerprintHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(fingerprintHash);

        var now = DateTimeOffset.UtcNow;

        foreach (var entry in Volatile.Read(ref _entries))
        {
            if (entry is FingerprintEntry fp && !fp.IsExpired(now) &&
                string.Equals(fp.FingerprintHash, fingerprintHash, StringComparison.Ordinal))
            {
                fp.Matched = true;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns descriptions of entries that are already expired as of <paramref name="asOfUtc"/>.
    /// Intended for startup diagnostics so dead suppressions can be cleaned up.
    /// </summary>
    /// <param name="asOfUtc">The UTC instant to evaluate expiry against.</param>
    /// <returns>A read-only list of human-readable entry descriptions.</returns>
    public IReadOnlyList<string> GetExpiredEntries(DateTimeOffset asOfUtc) =>
        Volatile.Read(ref _entries).Where(e => e.IsExpired(asOfUtc)).Select(e => e.Describe()).ToList();

    /// <summary>
    /// Returns descriptions of entries that have never produced a match since this
    /// instance was created (or last reloaded). Intended for startup diagnostics so
    /// dead suppressions can be cleaned up.
    /// </summary>
    /// <returns>A read-only list of human-readable entry descriptions.</returns>
    public IReadOnlyList<string> GetNeverMatchedEntries() =>
        Volatile.Read(ref _entries).Where(e => !e.Matched).Select(e => e.Describe()).ToList();

    /// <summary>
    /// Gets the number of entries in the whitelist.
    /// </summary>
    public int Count => Volatile.Read(ref _entries).Count;

    /// <summary>
    /// Clears all entries from the whitelist.
    /// </summary>
    public void Clear()
    {
        Interlocked.Exchange(ref _entries, ImmutableList<Entry>.Empty);
    }
}
