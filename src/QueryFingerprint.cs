#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Immutable representation of a query fingerprint.
/// </summary>
public sealed class QueryFingerprint : IEquatable<QueryFingerprint>
{
    /// <summary>
    /// Maximum length of <see cref="NormalizedSql"/>, including the truncation marker.
    /// </summary>
    private const int MaxNormalizedSqlLength = 8192;

    /// <summary>
    /// Appended to <see cref="NormalizedSql"/> when the normalized text was cut to fit.
    /// </summary>
    private const string TruncationMarker = "...";

    /// <summary>
    /// SHA256 hash of the normalized SQL.
    /// </summary>
    public string CommandTextHash { get; }

    /// <summary>
    /// Normalized SQL string (literals/parameters removed, whitespace collapsed, lower‑cased).
    /// Longer than 8192 characters, only the first 8189 are kept followed by "...";
    /// <see cref="CommandTextHash"/> still covers the full normalized text.
    /// </summary>
    public string NormalizedSql { get; }

    /// <summary>
    /// Call site information (e.g. stack trace or method name).
    /// </summary>
    public string CallSite { get; }

    [JsonConstructor]
private QueryFingerprint(string commandTextHash, string normalizedSql, string callSite)
    {
        ArgumentNullException.ThrowIfNull(commandTextHash);
        ArgumentNullException.ThrowIfNull(normalizedSql);
        ArgumentNullException.ThrowIfNull(callSite);

        CommandTextHash = commandTextHash;
        NormalizedSql = normalizedSql;
        CallSite = callSite;
    }

    /// <summary>
    /// Creates a new <see cref="QueryFingerprint"/> from raw command text and call site.
    /// </summary>
    /// <param name="commandText">The raw SQL command text.</param>
    /// <param name="callSite">The call site information.</param>
    /// <returns>A new <see cref="QueryFingerprint"/> instance.</returns>
    public static QueryFingerprint Create(string commandText, string callSite)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        ArgumentNullException.ThrowIfNull(callSite);

// Apply length limit to the call site to prevent excessive memory allocation and DoS via unbounded strings
callSite = TruncateCallSite(callSite);

        // The hash covers the full normalized SQL (streamed, never truncated); only the stored
        // NormalizedSql display string is bounded.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var normalized = NormalizeSql(commandText.AsSpan(), hash);
        var hashHex = Convert.ToHexStringLower(hash.GetHashAndReset());

        return new QueryFingerprint(hashHex, normalized, callSite);
    }

/// <summary>
/// Truncates call site information to prevent excessive memory allocation.
/// </summary>
/// <param name="callSite">The call site information to truncate.</param>
/// <returns>The truncated call site information, or the original if within limits.</returns>
private static string TruncateCallSite(string callSite)
{
    const int maxLength = 4096; // 4KB
    if (callSite.Length <= maxLength)
    {
        return callSite;
    }
    
    // Truncate to maxLength, preserving the end which typically contains the most
    // relevant method name and file information
    return callSite.Substring(callSite.Length - maxLength);
}

    /// <summary>
    /// Normalizes SQL by removing literals/parameters, collapsing whitespace, and converting to lower case.
    /// Performs a single, allocation-conscious pass over the input span instead of chaining several
    /// <see cref="Regex"/> replacements (which each allocate an intermediate string and pay regex
    /// engine overhead), keeping this on the per-query hot path cheap. Every normalized character is
    /// streamed into <paramref name="hash"/> and into a bounded display buffer, so the full normalized
    /// text is never materialized.
    /// </summary>
    /// <param name="span">The raw SQL command text.</param>
    /// <param name="hash">Receives the UTF-8 bytes of the complete normalized SQL.</param>
    /// <returns>The normalized SQL, cut to at most <see cref="MaxNormalizedSqlLength"/> characters (head kept, "..." appended when cut).</returns>
    private static string NormalizeSql(ReadOnlySpan<char> span, IncrementalHash hash)
    {
        var writer = new NormalizedSqlWriter(hash, span.Length);

        for (var i = 0; i < span.Length; i++)
        {
            var c = span[i];

            if (c == '\'')
            {
                // Consume a '...'-delimited string literal (matches the previous '[^']*' regex).
                var j = i + 1;
                while (j < span.Length && span[j] != '\'')
                {
                    j++;
                }

                if (j < span.Length)
                {
                    writer.Write('?');
                    i = j;
                    continue;
                }

                // No closing quote found; copy the character verbatim.
                writer.Write(c);
                continue;
            }

            if ((c == '@' || c == ':') && i + 1 < span.Length && IsWordChar(span[i + 1]))
            {
                var j = i + 1;
                while (j < span.Length && IsWordChar(span[j]))
                {
                    j++;
                }

                writer.Write('?');
                i = j - 1;
                continue;
            }

            if (c == '?')
            {
                var j = i + 1;
                while (j < span.Length && char.IsAsciiDigit(span[j]))
                {
                    j++;
                }

                writer.Write('?');
                i = j - 1;
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                var j = i + 1;
                while (j < span.Length && char.IsAsciiDigit(span[j]))
                {
                    j++;
                }

                writer.Write('?');
                i = j - 1;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                writer.MarkSpace();
                continue;
            }

            writer.Write(char.ToLowerInvariant(c));
        }

        return writer.Complete();
    }

    /// <summary>
    /// Receives normalized SQL characters one at a time. Characters are UTF-8 encoded in fixed-size
    /// chunks and fed to the <see cref="IncrementalHash"/>, while only the first
    /// <see cref="MaxNormalizedSqlLength"/> characters are kept for display. Memory use is constant
    /// regardless of input length.
    /// </summary>
    private sealed class NormalizedSqlWriter
    {
        private const int ChunkSize = 512;

        private readonly IncrementalHash _hash;
        private readonly Encoder _encoder = Encoding.UTF8.GetEncoder();
        private readonly char[] _chunk = new char[ChunkSize];
        private readonly byte[] _bytes = new byte[Encoding.UTF8.GetMaxByteCount(ChunkSize + 1)];
        private readonly StringBuilder _display;
        private int _chunkLength;
        private bool _pendingSpace;
        private bool _emittedAny;
        private bool _overflowed;

        public NormalizedSqlWriter(IncrementalHash hash, int inputLength)
        {
            _hash = hash;
            _display = new StringBuilder(Math.Min(inputLength, MaxNormalizedSqlLength));
        }

        /// <summary>
        /// Emits a normalized character, first emitting a deferred separator space if one is pending.
        /// </summary>
        public void Write(char c)
        {
            if (_pendingSpace)
            {
                Put(' ');
                _pendingSpace = false;
            }

            Put(c);
        }

        /// <summary>
        /// Records a whitespace run. It becomes a single space only if more content follows, so
        /// leading and trailing whitespace is dropped.
        /// </summary>
        public void MarkSpace()
        {
            _pendingSpace = _emittedAny;
        }

        /// <summary>
        /// Flushes the hash input and returns the display string.
        /// </summary>
        /// <returns>The display string, cut and marked with "..." when the normalized text exceeded the limit.</returns>
        public string Complete()
        {
            Flush(flushEncoder: true);
            return _overflowed ? _display.Append(TruncationMarker).ToString() : _display.ToString();
        }

        private void Put(char c)
        {
            _emittedAny = true;

            if (_display.Length < MaxNormalizedSqlLength - TruncationMarker.Length)
            {
                _display.Append(c);
            }
            else
            {
                _overflowed = true;
            }

            _chunk[_chunkLength++] = c;
            if (_chunkLength == ChunkSize)
            {
                Flush(flushEncoder: false);
            }
        }

        private void Flush(bool flushEncoder)
        {
            var byteCount = _encoder.GetBytes(_chunk.AsSpan(0, _chunkLength), _bytes.AsSpan(), flushEncoder);
            _hash.AppendData(_bytes, 0, byteCount);
            _chunkLength = 0;
        }
    }

    /// <summary>
    /// Determines whether a character is a "word" character (letter, digit, or underscore) for the
    /// purposes of matching <c>@name</c> / <c>:name</c> parameter placeholders.
    /// </summary>
    /// <param name="c">The character to test.</param>
    /// <returns><see langword="true"/> if the character is a word character; otherwise <see langword="false"/>.</returns>
    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>
    /// Strips compiler-generated frames from the call site string.
    /// </summary>
    private static string StripCompilerFrames(string callSite)
    {
        var frames = callSite.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
        var strippedFrames = frames.Where(frame => !frame.Contains("d__"));
        return string.Join(Environment.NewLine, strippedFrames);
    }

    /// <summary>
    /// Determines whether the specified object is a <see cref="QueryFingerprint"/> equal to this instance.
    /// </summary>
    /// <param name="obj">The object to compare with.</param>
    /// <returns><c>true</c> if the object is an equal fingerprint; otherwise, <c>false</c>.</returns>
    public override bool Equals(object? obj) => Equals(obj as QueryFingerprint);

    /// <summary>
    /// Determines whether the specified fingerprint is equal to this instance.
    /// </summary>
    /// <param name="other">The fingerprint to compare with.</param>
    /// <returns><c>true</c> if the command text hash, normalized SQL and call site match; otherwise, <c>false</c>.</returns>
    public bool Equals(QueryFingerprint? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return CommandTextHash == other.CommandTextHash && NormalizedSql == other.NormalizedSql && CallSite == StripCompilerFrames(other.CallSite);
    }

    /// <summary>
    /// Returns a hash code consistent with <see cref="Equals(QueryFingerprint?)"/>.
    /// </summary>
    /// <returns>A hash code for this fingerprint.</returns>
    public override int GetHashCode()
    {
        return HashCode.Combine(CommandTextHash, NormalizedSql, CallSite);
    }

    /// <summary>
    /// Determines whether two fingerprints are equal.
    /// </summary>
    /// <param name="left">The first fingerprint.</param>
    /// <param name="right">The second fingerprint.</param>
    /// <returns><c>true</c> if both are equal or both are null; otherwise, <c>false</c>.</returns>
    public static bool operator ==(QueryFingerprint? left, QueryFingerprint? right) =>
        EqualityComparer<QueryFingerprint>.Default.Equals(left, right);

    /// <summary>
    /// Determines whether two fingerprints are not equal.
    /// </summary>
    /// <param name="left">The first fingerprint.</param>
    /// <param name="right">The second fingerprint.</param>
    /// <returns><c>true</c> if the fingerprints differ; otherwise, <c>false</c>.</returns>
    public static bool operator !=(QueryFingerprint? left, QueryFingerprint? right) =>
        !(left == right);
}
