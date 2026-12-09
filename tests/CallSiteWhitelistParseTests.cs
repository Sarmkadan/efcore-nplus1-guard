using System;
using EfCoreNPlusOneGuard;
using Xunit;

namespace EfCoreNPlusOneGuard.Tests;

public class CallSiteWhitelistParseTests
{
    [Fact]
    public void TryParse_ValidJson_ReturnsTrueAndPopulatesWhitelist()
    {
        const string json = """
            [
              { "type": "exact", "typeName": "App.Services.ReportService", "methodName": "Run" },
              { "type": "pattern", "pattern": "App.Controllers.*" },
              { "type": "fingerprint", "fingerprintHash": "abc123" }
            ]
            """;

        var ok = CallSiteWhitelist.TryParse(json, out var whitelist, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.NotNull(whitelist);
        Assert.Equal(3, whitelist!.Count);
    }

    [Fact]
    public void TryParse_InvalidJson_ReturnsFalseWithoutThrowing()
    {
        var ok = CallSiteWhitelist.TryParse("[ { \"type\": ", out var whitelist, out var error);

        Assert.False(ok);
        Assert.Null(whitelist);
        Assert.NotNull(error);
        Assert.NotNull(error!.InnerException);
    }

    [Fact]
    public void TryParse_EmptyInput_ReturnsFalse()
    {
        Assert.False(CallSiteWhitelist.TryParse("   ", out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void TryParse_WhitespacePatternOnSecondEntry_ReportsLineNumberAndPattern()
    {
        const string json = """
            [
              { "type": "pattern", "pattern": "App.*" },
              { "type": "pattern", "pattern": "   " }
            ]
            """;

        var ok = CallSiteWhitelist.TryParse(json, out var whitelist, out var error);

        Assert.False(ok);
        Assert.Null(whitelist);
        Assert.NotNull(error);
        Assert.Equal(2, error!.LineNumber);
        Assert.Equal("   ", error.Pattern);
    }

    [Fact]
    public void TryParse_MissingTypeName_ReportsLineNumber()
    {
        const string json = """[ { "type": "exact" } ]""";

        Assert.False(CallSiteWhitelist.TryParse(json, out _, out var error));
        Assert.Equal(1, error!.LineNumber);
        Assert.Contains("typeName", error.Reason);
    }

    [Fact]
    public void TryParse_EmptyFingerprintHash_ReturnsFalse()
    {
        const string json = """[ { "type": "fingerprint", "fingerprintHash": "" } ]""";

        Assert.False(CallSiteWhitelist.TryParse(json, out _, out var error));
        Assert.Equal(1, error!.LineNumber);
    }

    [Fact]
    public void TryParse_UnknownEntryType_ReportsTypeAsPattern()
    {
        const string json = """[ { "type": "regex", "pattern": "x" } ]""";

        Assert.False(CallSiteWhitelist.TryParse(json, out _, out var error));
        Assert.Equal(1, error!.LineNumber);
        Assert.Equal("regex", error.Pattern);
    }

    [Fact]
    public void TryParse_InvalidExpiry_ReturnsFalse()
    {
        const string json = """[ { "type": "pattern", "pattern": "App.*", "expiresAtUtc": "not-a-date" } ]""";

        Assert.False(CallSiteWhitelist.TryParse(json, out _, out var error));
        Assert.Equal(1, error!.LineNumber);
    }

    [Fact]
    public void TryParse_JsonNull_ReturnsFalse()
    {
        Assert.False(CallSiteWhitelist.TryParse("null", out var whitelist, out var error));
        Assert.Null(whitelist);
        Assert.NotNull(error);
    }

    [Fact]
    public void FromJson_MalformedEntry_ThrowsWhitelistParseExceptionWithLineNumber()
    {
        const string json = """[ { "type": "pattern", "pattern": "App.*" }, { "type": "exact", "typeName": " " } ]""";

        var ex = Assert.Throws<WhitelistParseException>(() => CallSiteWhitelistJsonExtensions.FromJson(json));

        Assert.Equal(2, ex.LineNumber);
        Assert.Contains("Whitelist entry 2", ex.Message);
    }

    [Fact]
    public void TryFromJson_MalformedEntry_ReturnsFalse()
    {
        const string json = """[ { "type": "exact", "typeName": "" } ]""";

        Assert.False(CallSiteWhitelistJsonExtensions.TryFromJson(json, out var value));
        Assert.Null(value);
    }

    [Fact]
    public void TryAddPattern_ValidPattern_ReturnsTrueAndAddsEntry()
    {
        var whitelist = new CallSiteWhitelist();

        Assert.True(whitelist.TryAddPattern("App.Services.*", out var error));
        Assert.Null(error);
        Assert.Equal(1, whitelist.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void TryAddPattern_EmptyOrWhitespacePattern_ReturnsFalseWithoutThrowing(string? pattern)
    {
        var whitelist = new CallSiteWhitelist();

        Assert.False(whitelist.TryAddPattern(pattern!, out var error));
        Assert.NotNull(error);
        Assert.Equal(0, whitelist.Count);
    }

    [Fact]
    public void AddPattern_EmptyPattern_StillThrowsArgumentException()
    {
        var whitelist = new CallSiteWhitelist();

        Assert.Throws<ArgumentException>(() => whitelist.AddPattern(string.Empty));
    }

    [Fact]
    public void WhitelistParseException_WithoutLineNumber_OmitsEntryPrefix()
    {
        var ex = new WhitelistParseException("Pattern is empty or whitespace.", null, "  ");

        Assert.DoesNotContain("entry", ex.Message);
        Assert.Contains("'  '", ex.Message);
    }
}
