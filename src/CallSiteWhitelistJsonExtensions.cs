#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Provides JSON serialization extensions for <see cref="CallSiteWhitelist"/>.
/// </summary>
public static class CallSiteWhitelistJsonExtensions
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new CallSiteWhitelistConverter() }
    };

    /// <summary>
    /// Serializes the whitelist to a JSON string.
    /// </summary>
    /// <param name="value">The whitelist to serialize.</param>
    /// <param name="indented">Whether to format the JSON with indentation.</param>
    /// <returns>The JSON string.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="value"/> is null.</exception>
    public static string ToJson(this CallSiteWhitelist value, bool indented = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        var options = indented ? new JsonSerializerOptions(Options) { WriteIndented = true } : Options;
        return JsonSerializer.Serialize(value, options);
    }

    /// <summary>
    /// Deserializes a whitelist from a JSON string.
    /// </summary>
    /// <param name="json">The JSON string to deserialize.</param>
    /// <returns>The deserialized whitelist.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="json"/> is null or empty.</exception>
    /// <exception cref="JsonException">Thrown when JSON parsing fails.</exception>
    /// <exception cref="WhitelistParseException">Thrown when an entry is malformed; see <see cref="WhitelistParseException.LineNumber"/>.</exception>
    public static CallSiteWhitelist? FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrEmpty(json);
        return JsonSerializer.Deserialize<CallSiteWhitelist>(json, Options);
    }

    /// <summary>
    /// Attempts to deserialize a whitelist from a JSON string.
    /// </summary>
    /// <param name="json">The JSON string to deserialize.</param>
    /// <param name="value">The deserialized whitelist if successful; otherwise null.</param>
    /// <returns>True if successful; otherwise false. Malformed JSON and malformed entries both return false.</returns>
    public static bool TryFromJson(string json, out CallSiteWhitelist? value)
    {
        try
        {
            value = FromJson(json);
            return true;
        }
        catch (WhitelistParseException)
        {
            value = null;
            return false;
        }
        catch (JsonException)
        {
            value = null;
            return false;
        }
    }
}

internal sealed class CallSiteWhitelistConverter : JsonConverter<CallSiteWhitelist>
{
    /// <summary>
    /// Converts between <see cref="CallSiteWhitelist"/> and JSON representation.
    /// </summary>
    public CallSiteWhitelistConverter()
    {
    }

    private static readonly FieldInfo? EntriesField = typeof(CallSiteWhitelist).GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// Reads and converts the JSON to a <see cref="CallSiteWhitelist"/>.
    /// </summary>
    /// <param name="reader">The reader to read from.</param>
    /// <param name="typeToConvert">The type to convert.</param>
    /// <param name="options">The serializer options.</param>
    /// <returns>The deserialized whitelist.</returns>
    /// <exception cref="JsonException">Thrown when JSON parsing fails or required properties are missing.</exception>
    /// <remarks>
    /// Entries are numbered from 1 in array order; that number is reported as
    /// <see cref="WhitelistParseException.LineNumber"/> when an entry is malformed.
    /// </remarks>
    /// <exception cref="JsonException">Thrown when the JSON itself is syntactically invalid.</exception>
    /// <exception cref="WhitelistParseException">Thrown when an entry is malformed (empty or whitespace value, missing or wrongly typed property, unknown type, or uncompilable pattern).</exception>
    public override CallSiteWhitelist? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var whitelist = new CallSiteWhitelist();
        using var doc = JsonDocument.ParseValue(ref reader);

        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new WhitelistParseException("Whitelist JSON must be an array of entries.");

        var entryNumber = 0;
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            entryNumber++;
            ReadEntry(whitelist, element, entryNumber);
        }
        return whitelist;
    }

    private static void ReadEntry(CallSiteWhitelist whitelist, JsonElement element, int entryNumber)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new WhitelistParseException("Entry must be a JSON object.", entryNumber);

        var type = RequiredString(element, "type", entryNumber);
        var expiresAtUtc = ReadExpiry(element, entryNumber);

        switch (type)
        {
            case "exact":
                var typeName = RequiredString(element, "typeName", entryNumber);
                string? methodName = null;
                if (element.TryGetProperty("methodName", out var mn) && mn.ValueKind != JsonValueKind.Null)
                {
                    methodName = mn.ValueKind == JsonValueKind.String
                        ? mn.GetString()
                        : throw new WhitelistParseException("Property 'methodName' must be a string.", entryNumber);
                    if (string.IsNullOrWhiteSpace(methodName))
                        throw new WhitelistParseException("Property 'methodName' is empty or whitespace.", entryNumber, methodName);
                }
                whitelist.Add(typeName, methodName, expiresAtUtc);
                break;

            case "pattern":
                var pattern = RequiredString(element, "pattern", entryNumber);
                if (!whitelist.TryAddPattern(pattern, out var patternError, expiresAtUtc))
                    throw new WhitelistParseException(patternError!.Reason, entryNumber, pattern, patternError);
                break;

            case "fingerprint":
                var fingerprintHash = RequiredString(element, "fingerprintHash", entryNumber);
                whitelist.AddFingerprint(fingerprintHash, expiresAtUtc);
                break;

            default:
                throw new WhitelistParseException(
                    $"Unknown entry type '{type}'. Expected 'exact', 'pattern', or 'fingerprint'.", entryNumber, type);
        }
    }

    private static string RequiredString(JsonElement element, string property, int entryNumber)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
            throw new WhitelistParseException($"Missing required property '{property}'.", entryNumber);

        if (value.ValueKind != JsonValueKind.String)
            throw new WhitelistParseException($"Property '{property}' must be a string.", entryNumber);

        var text = value.GetString()!;
        if (string.IsNullOrWhiteSpace(text))
            throw new WhitelistParseException($"Property '{property}' is empty or whitespace.", entryNumber, text);

        return text;
    }

    private static DateTimeOffset? ReadExpiry(JsonElement element, int entryNumber)
    {
        if (!element.TryGetProperty("expiresAtUtc", out var exp) || exp.ValueKind == JsonValueKind.Null)
            return null;

        if (exp.ValueKind != JsonValueKind.String || !exp.TryGetDateTimeOffset(out var expiry))
            throw new WhitelistParseException("Property 'expiresAtUtc' must be a valid ISO 8601 date-time.", entryNumber);

        return expiry;
    }

    /// <summary>
    /// Writes the <see cref="CallSiteWhitelist"/> to JSON.
    /// </summary>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="options">The serializer options.</param>
    /// <exception cref="InvalidOperationException">Thrown when the internal _entries field cannot be found.</exception>
    public override void Write(Utf8JsonWriter writer, CallSiteWhitelist value, JsonSerializerOptions options)
    {
        if (EntriesField == null)
            throw new InvalidOperationException("Could not find _entries field in CallSiteWhitelist.");

        var entries = (System.Collections.IEnumerable)EntriesField.GetValue(value)!;

        writer.WriteStartArray();
        foreach (var entry in entries)
        {
            var entryType = entry.GetType();
            var expiresAtUtc = (DateTimeOffset?)entryType.GetProperty("ExpiresAtUtc")!.GetValue(entry);

            if (entryType.Name == "ExactEntry")
            {
                var typeName = (string)entryType.GetProperty("TypeName")!.GetValue(entry)!;
                var methodName = (string?)entryType.GetProperty("MethodName")!.GetValue(entry);
                writer.WriteStartObject();
                writer.WriteString("type", "exact");
                writer.WriteString("typeName", typeName);
                if (methodName != null)
                    writer.WriteString("methodName", methodName);
                WriteExpiry(writer, expiresAtUtc);
                writer.WriteEndObject();
            }
            else if (entryType.Name == "PatternEntry")
            {
                var pattern = (string)entryType.GetProperty("Pattern")!.GetValue(entry)!;
                writer.WriteStartObject();
                writer.WriteString("type", "pattern");
                writer.WriteString("pattern", pattern);
                WriteExpiry(writer, expiresAtUtc);
                writer.WriteEndObject();
            }
            else if (entryType.Name == "FingerprintEntry")
            {
                var fingerprintHash = (string)entryType.GetProperty("FingerprintHash")!.GetValue(entry)!;
                writer.WriteStartObject();
                writer.WriteString("type", "fingerprint");
                writer.WriteString("fingerprintHash", fingerprintHash);
                WriteExpiry(writer, expiresAtUtc);
                writer.WriteEndObject();
            }
        }
        writer.WriteEndArray();

        static void WriteExpiry(Utf8JsonWriter writer, DateTimeOffset? expiresAtUtc)
        {
            if (expiresAtUtc is { } value)
                writer.WriteString("expiresAtUtc", value);
        }
    }
}