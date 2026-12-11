## QueryFingerprintValidationResult

The QueryFingerprintValidationResult class represents the validation result of a query fingerprint. It contains information about the query fingerprint's validity, validation errors, and metadata used for fingerprinting.

The QueryFingerprintValidationResult class contains the following public members:
* CommandTextHash: a string representing the command text hash
* NormalizedSql: a string representing the normalized SQL
* CallSite: a string representing the call site
* IsValid: a boolean indicating whether the query fingerprint is valid
* ValidationErrors: a string array containing validation errors

Example usage:
```csharp
var result = new QueryFingerprintValidationResult
{
    CommandTextHash = "abc123",
    NormalizedSql = "SELECT * FROM Users WHERE Id = @__userId_0",
    CallSite = "MyApp.Services.UserService.GetUser(Int32 id)",
    IsValid = true,
    ValidationErrors = Array.Empty<string>()
};
```

## IncidentAggregator

The `IncidentAggregator` class collects N+1 incidents in-memory and groups them by query fingerprint. It provides thread-safe operations for adding incidents, retrieving counts by fingerprint, accessing all incidents, building summary reports, and clearing collected data.

Example usage:
```csharp
var aggregator = new IncidentAggregator();

// Add incidents
aggregator.Add(new NPlusOneIncident
{
    SqlQuery = "SELECT * FROM Orders WHERE CustomerId = @customerId",
    CallSite = "OrderService.GetOrdersForCustomer(Int32 customerId)",
    ExecutionCount = 10
});

aggregator.Add(new NPlusOneIncident
{
    SqlQuery = "SELECT * FROM Orders WHERE CustomerId = @customerId",
    CallSite = "OrderService.GetOrdersForCustomer(Int32 customerId)",
    ExecutionCount = 10
});

aggregator.Add(new NPlusOneIncident
{
    SqlQuery = "SELECT * FROM Products WHERE CategoryId = @categoryId",
    CallSite = "ProductService.GetProductsByCategory(Int32 categoryId)",
    ExecutionCount = 5
});

// Get counts by fingerprint
var counts = aggregator.CountsByFingerprint();
// {"SELECT * FROM Orders WHERE CustomerId = @customerId": 2, "SELECT * FROM Products WHERE CategoryId = @categoryId": 1}

// Get all incidents
var allIncidents = aggregator.All();

// Build summary text
var summary = aggregator.BuildSummaryText();
/*
N+1 Guard Summary (2026-07-18 12:34:56 UTC)

Total incidents: 3
Unique query fingerprints: 2
Total duplicate queries: 2

Top fingerprints by occurrence:
 2x: SELECT * FROM Orders WHERE CustomerId = @customerId
 1x: SELECT * FROM Products WHERE CategoryId = @categoryId
*/

// Clear all incidents
aggregator.Clear();
```

## QueryStatisticsValidation

The `QueryStatisticsValidation` static class provides validation helpers for `QueryStatistics` and its nested `QueryStatistics.QueryStatEntry` instances. It offers methods to validate query statistics, check validity, and ensure validity with appropriate exception throwing.

Example usage:

```csharp
using System;
using EfCoreNPlusOneGuard;


// Create query statistics with some entries
var stats = new QueryStatistics();
stats.Add("SELECT * FROM Users WHERE Id = @id", 10, TimeSpan.FromMilliseconds(150));
stats.Add("SELECT * FROM Orders WHERE CustomerId = @customerId", 5, TimeSpan.FromMilliseconds(80));

// Validate the statistics
var validationErrors = stats.Validate();
if (validationErrors.Count > 0)
{
    Console.WriteLine("Validation errors found:");
    foreach (var error in validationErrors)
    {
        Console.WriteLine($"- {error}");
    }
}
else
{
    Console.WriteLine("Query statistics are valid!");
}

// Check if valid
bool isValid = stats.IsValid();
Console.WriteLine($"Is valid: {isValid}");

// Ensure validity (throws if invalid)
try
{
    stats.EnsureValid();
    Console.WriteLine("Statistics validated successfully");
}
catch (Exception ex)
{
    Console.WriteLine($"Validation failed: {ex.Message}");
}

// Validate individual entries
foreach (var entry in stats.TopByCount(int.MaxValue))
{
    bool entryValid = entry.IsValid();
    Console.WriteLine($"Entry '{entry.Sql}' is valid: {entryValid}");
    
    try
    {
        entry.EnsureValid();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Entry validation failed: {ex.Message}");
    }
}
```

## NPlusOneIncidentExtensions

`NPlusOneIncidentExtensions` provides a set of LINQ‑style extension methods for analysing collections of `NPlusOneIncident` objects.  
The methods enable filtering by severity or count, grouping by normalized query patterns, summarising totals, ordering by severity and count, and retrieving the most severe incidents, all without modifying the original collection.

**Example usage**

```csharp
using System;
using System.Collections.Generic;
using EfCoreNPlusOneGuard;

var incidents = new List<NPlusOneIncident>
{
    new NPlusOneIncident
    {
        SqlQuery = "SELECT * FROM Users",
        CallSite = "UserService.GetAll()",
        Severity = NPlusOneSeverity.High,
        Count = 5
    },
    new NPlusOneIncident
    {
        SqlQuery = "SELECT * FROM Orders",
        CallSite = "OrderService.GetAll()",
        Severity = NPlusOneSeverity.Medium,
        Count = 3
    },
    new NPlusOneIncident
    {
        SqlQuery = "SELECT * FROM Users",
        CallSite = "UserService.GetAll()",
        Severity = NPlusOneSeverity.High,
        Count = 2
    }
};

// Basic aggregations
int total = incidents.TotalCount();
int highTotal = incidents.TotalCountBySeverity(NPlusOneSeverity.High);
string summary = incidents.ToSummaryString();

// Filtering
var highSeverity = incidents.FilterBySeverity(NPlusOneSeverity.High);
var minCount = incidents.FilterByMinCount(4);

// Ordering and selection
var ordered = incidents.OrderBySeverityAndCount();
var mostSevere = incidents.GetMostSevere();
var topTwo = incidents.GetTopSevere(2);

// Predicates
bool hasHigh = incidents.HasHighSeverity();
bool anyLarge = incidents.AnyExceedsCount(4);

// Grouping by normalized query pattern
var groups = incidents.GroupByQueryPattern();

Console.WriteLine($"Total incidents: {total}");
Console.WriteLine(summary);
Console.WriteLine($"Most severe query: {mostSevere?.SqlQuery}");
Console.WriteLine($"Has high severity: {hasHigh}");
Console.WriteLine($"Any incident with count >= 4: {anyLarge}");
```

The example demonstrates how the extension methods can be combined to produce rich diagnostics and reports from a simple list of `NPlusOneIncident` objects.

## NPlusOneGuardOptionsExtensions

The `NPlusOneGuardOptionsExtensions` static class provides extension methods for the `NPlusOneGuardOptions` class. These methods offer convenient ways to check configuration options and retrieve string representations of numeric values without directly accessing the properties.

Example usage:

```csharp
using System;
using EfCoreNPlusOneGuard;

// Create options with default values
var options = new NPlusOneGuardOptions();

// Check if a query pattern is ignored
bool isIgnored = options.IsQueryIgnored("SELECT * FROM Users");
Console.WriteLine($"Is query ignored: {isIgnored}");

// Get threshold as formatted string
string threshold = options.GetThresholdString();
Console.WriteLine($"Threshold: {threshold}");

// Get detection window as formatted string
string detectionWindow = options.GetDetectionWindowString();
Console.WriteLine($"Detection window: {detectionWindow}");

// Check if throw on detection is enabled
bool throwOnDetection = options.IsThrowOnDetectionEnabled();
Console.WriteLine($"Throw on detection: {throwOnDetection}");

// Check if log on detection is enabled
bool logOnDetection = options.IsLogOnDetectionEnabled();
Console.WriteLine($"Log on detection: {logOnDetection}");
```

## CallSiteWhitelistJsonExtensions

`CallSiteWhitelistJsonExtensions` adds JSON‑serialization support for `CallSiteWhitelist`. It provides extension methods to convert a whitelist to a JSON string and static helpers to deserialize from JSON, using a custom `CallSiteWhitelistConverter` that knows how to read and write the internal whitelist entries.

Example usage:

```csharp
using System;
using EfCoreNPlusOneGuard;

var whitelist = new CallSiteWhitelist();
whitelist.Add("MyApp.Services.UserService", "GetUser");
whitelist.AddPattern("MyApp.Repositories.*");

// Serialize the whitelist to a formatted JSON string
string json = whitelist.ToJson(indented: true);
Console.WriteLine("Serialized whitelist:");
Console.WriteLine(json);

// Deserialize back to a whitelist instance
var deserialized = CallSiteWhitelistJsonExtensions.FromJson(json);
Console.WriteLine($"Deserialized contains {deserialized?.Count ?? 0} entries.");

// Or use the TryFromJson variant
if (CallSiteWhitelistJsonExtensions.TryFromJson(json, out var parsed))
{
    Console.WriteLine("Successfully parsed whitelist with TryFromJson.");
}
```

The `CallSiteWhitelistConverter` implements `JsonConverter<CallSiteWhitelist>` and is automatically used by the `ToJson`/`FromJson` methods, handling both exact and pattern entries via its `Read` and `Write` overrides.


## QueryFingerprintValidationJsonExtensions

The `QueryFingerprintValidationJsonExtensions` static class provides JSON serialization and deserialization helpers for `QueryFingerprintValidationResult` objects. It enables converting query fingerprint validation results to JSON strings and parsing them back from JSON, supporting both compact and indented formatting.

Example usage:

```csharp
using System;
using EfCoreNPlusOneGuard;

// Create a query fingerprint
var fingerprint = new QueryFingerprint(
    "SELECT * FROM Users WHERE Id = @id",
    "MyApp.Services.UserService.GetUser(Int32 id)"
);

// Validate and serialize to JSON
string json = fingerprint.ToJson(indented: true);
Console.WriteLine("Validation result:");
Console.WriteLine(json);

// Deserialize back to a validation result instance
var result = QueryFingerprintValidationJsonExtensions.FromJson(json);
Console.WriteLine($"Is valid: {result.IsValid}");
Console.WriteLine($"Command text hash: {result.CommandTextHash}");
Console.WriteLine($"Normalized SQL: {result.NormalizedSql}");
Console.WriteLine($"Call site: {result.CallSite}");
Console.WriteLine($"Validation errors: {string.Join(", ", result.ValidationErrors)}");

// Or use the TryFromJson variant for safer parsing
if (QueryFingerprintValidationJsonExtensions.TryFromJson(json, out var parsedResult))
{
    Console.WriteLine("Successfully parsed validation result with TryFromJson.");
}
```

## Failing tests on N+1 (test-assertion mode)

The most valuable place to catch an N+1 pattern is in CI, before it ships - not in a production
dashboard. `InMemoryIncidentReporter` collects incidents in-memory (thread-safe, `AsyncLocal`-scoped)
and `QueryTrackerExtensions.AssertNoNPlusOne` wraps a piece of code under test, failing with an
`NPlusOneDetectedException` whose message lists every offending fingerprint if any N+1 was detected.

First, wire your `DbContext` so the `onDetected` callback forwards into the ambient reporter:

```csharp
services.AddDbContext<AppDbContext>(options =>
    options
        .UseSqlServer(connectionString)
        .UseNPlusOneGuard(
            configure: o => o.Threshold = 3,
            onDetected: incident => InMemoryIncidentReporter.Current?.Report(incident)));
```

Then, in an xUnit test, wrap the repository call under test in `AssertNoNPlusOne`:

```csharp
using EfCoreNPlusOneGuard;
using Xunit;

public class OrderRepositoryTests
{
    [Fact]
    public void GetOrdersWithCustomers_DoesNotTriggerNPlusOne()
    {
        using var context = CreateContext();
        var repository = new OrderRepository(context);

        context.AssertNoNPlusOne(() =>
        {
            var orders = repository.GetOrdersWithCustomers();
            foreach (var order in orders)
            {
                _ = order.Customer.Name; // would N+1 if Customer isn't eagerly loaded
            }
        });
    }
}
```

If `GetOrdersWithCustomers` lazily loads `Customer` per order, the test fails with a message like:

```
EfCoreNPlusOneGuard.NPlusOneDetectedException : N+1 query pattern(s) detected while asserting no N+1 (1 distinct offender(s)):

  fingerprint: 9F3C21A0
  count:       12
  sql:         select * from customers where id = ?
  call site:   GetOrdersWithCustomers at OrderRepository.cs:42
```

An `IServiceProvider` overload is also available for tests that resolve their `DbContext` from a
DI container: `serviceProvider.AssertNoNPlusOne(() => { ... })`.

## IncidentAggregatorTests

The `IncidentAggregatorTests` class contains unit tests for the `IncidentAggregator` class, verifying its thread-safe behavior, incident accumulation by fingerprint, and summary generation capabilities.

Example usage (from the test class):
```csharp
var aggregator = new IncidentAggregator();
aggregator.Add(new NPlusOneIncident
{
    SqlQuery = "SELECT * FROM Users WHERE Id = @p0",
    Count = 1,
    Severity = NPlusOneSeverity.Medium,
    StackTrace = "at UserRepository.GetUser()",
    CallSite = "UserRepository.GetUser"
});

// Verify incident was added
var allIncidents = aggregator.All();
Assert.Single(allIncidents);
```

## QueryFingerprintTests

The `QueryFingerprintTests` class contains unit tests that verify the `QueryFingerprint` class's ability to normalize SQL command text, handle varying parameter styles, and ensure consistent equality and hash code generation. These tests confirm that queries with different formatting, casing, whitespace, or string literals are correctly normalized into identical fingerprints when their logical structure matches.

Example usage demonstrating the underlying `QueryFingerprint` behavior verified by these tests:
```csharp
using EfCoreNPlusOneGuard;

// Create fingerprints from differently formatted queries
var fp1 = QueryFingerprint.Create("SELECT * FROM Users WHERE Id = @id", "MyApp.Services.UserService.GetUser");
var fp2 = QueryFingerprint.Create("  select * from users where id = @userId  ", "MyApp.Services.UserService.GetUser");

// Normalization ensures they are considered equal
bool areEqual = fp1.Equals(fp2); // true
Console.WriteLine($"Fingerprints match: {areEqual}");

// Hash codes are consistent for equal fingerprints
Console.WriteLine($"Hash codes match: {fp1.GetHashCode() == fp2.GetHashCode()}");

// Different call sites produce different fingerprints
var fp3 = QueryFingerprint.Create("SELECT * FROM Users WHERE Id = @id", "OtherApp.Services.OtherService.GetUser");
Console.WriteLine($"Different call site: {fp1.Equals(fp3)}"); // false
```

## DuplicateQueryDetectorTests

The `DuplicateQueryDetectorTests` class verifies the behavior of the `DuplicateQueryDetector` component, which tracks SQL queries and identifies repeated executions that may indicate N+1 query patterns. It ensures that the detector correctly handles edge cases like null or empty input, respects configurable thresholds for duplicate counts, and accurately groups and reports repeated queries while ignoring distinct ones.

Example usage:
```csharp
using EfCoreNPlusOneGuard;

var detector = new DuplicateQueryDetector(threshold: 2);

// Record queries executed during a request
detector.Record("SELECT * FROM Users WHERE Id = @p0");
detector.Record("SELECT * FROM Users WHERE Id = @p0");
detector.Record("SELECT * FROM Orders WHERE UserId = @p0");

// Retrieve detected duplicates
var duplicates = detector.GetDuplicates();

if (duplicates.Count > 0)
{
    foreach (var group in duplicates)
    {
        Console.WriteLine($"Duplicate query detected: {group.Sql} (count: {group.Count})");
    }
}

// Reset the detector for the next request
detector.Clear();
```

## Per-request scoping in ASP.NET Core

By default the interceptor counts identical queries across the whole process, so ten concurrent requests that
each load one order by id can look like one N+1. `NPlusOneGuardScope.Begin()` opts a unit of work into its own
counts: while the returned scope is active, repeats are counted only within that scope, and disposing it discards
them. Outside any scope, counting stays global.

A middleware that opens a scope per request:

```csharp
app.Use(async (context, next) =>
{
    using var _ = NPlusOneGuardScope.Begin("http-request");
    await next(context);
});
```

Register it before the endpoints that use the `DbContext`, and keep `UseNPlusOneGuard` on the context as usual.
Scopes follow the async flow, so queries issued by tasks started inside the request are counted in that request.

## License

Released under the [MIT License](LICENSE).
