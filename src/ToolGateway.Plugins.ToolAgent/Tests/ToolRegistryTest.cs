using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Exercises <see cref="ToolRegistry"/> catalog building, naming, caching, argument checks,
/// timeouts, error isolation, truncation, unknown-name refresh throttling, and disposal against
/// in-memory tool sources.
/// </summary>
public sealed class ToolRegistryTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "tool-registry";
    public string Description => "Builds catalogs from multiple sources and invokes tools with validation, timeouts, truncation, and refresh throttling";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        var weatherSchema = FakeToolSource.Schema("""
            {"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}
            """);

        var weather = new FakeToolSource("weather",
        [
            new SourceTool("get_weather", "Current weather", weatherSchema),
            new SourceTool("get.weather", null, FakeToolSource.Schema("""{"properties":{}}""")),
            new SourceTool("slow", "Sleeps", default)
        ],
        call: async (tool, args, token) =>
        {
            if (tool == "slow")
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
            return tool switch
            {
                "get_weather" => new SourceToolResult(false, $"Sunny in {args["city"].GetString()}"),
                "get.weather" => new SourceToolResult(true, new string('x', 900)),
                _ => new SourceToolResult(false, "done")
            };
        });

        var broken = new FakeToolSource("broken", [], listFailure: new InvalidOperationException(@"server exited: C:\secret\path\server.exe"));
        var throwing = new FakeToolSource("boom",
            [new SourceTool("explode", "Throws", default)],
            call: (_, _, _) => throw new InvalidOperationException(@"kaboom at C:\secret\path"));

        var config = new ToolAgentConfig { ToolCallTimeoutSeconds = 1, MaxResultChars = 500, ToolListCacheSeconds = 300 };
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var registry = new ToolRegistry([weather, broken, throwing], config, NullLogger<ToolRegistry>.Instance, clock);

        // --- Catalog ----------------------------------------------------------
        var catalog = await registry.GetCatalogAsync(false, ct);
        var names = catalog.Tools.Select(t => t.Name).ToList();
        Check(names.Contains("weather__get_weather"), "Qualified name weather__get_weather missing");
        Check(names.Count(n => n.StartsWith("weather__get_weather", StringComparison.Ordinal)) == 2,
            "Colliding sanitized names (get_weather / get.weather) were not both exposed");
        Check(names.Distinct(StringComparer.Ordinal).Count() == names.Count, "Duplicate tool names in catalog");
        Check(names.All(ToolNaming.IsValid), "Catalog contains an invalid function name");
        Check(names.Contains("boom__explode"), "Tool from a healthy second source missing");

        var brokenStatus = catalog.Sources.Single(s => s.Name == "broken");
        Check(!brokenStatus.Healthy && brokenStatus.Error == ToolRegistry.ToolListingFailedMessage,
            $"Failing source not reported with the stable listing error (got '{brokenStatus.Error}')");
        Check(catalog.Sources.All(s => s.Error?.Contains("secret", StringComparison.Ordinal) != true),
            "Source exception text leaked into the catalog");
        Check(catalog.Sources.Single(s => s.Name == "weather").ToolCount == 3, "Weather source tool count wrong");

        var dotted = catalog.Tools.Single(t => t.OriginalName == "get.weather");
        Check(dotted.Description == "get.weather", "Missing description did not fall back to the tool name");
        Check(dotted.InputSchema.GetProperty("type").GetString() == "object", "Schema without type was not normalized to object");
        var slow = catalog.Tools.Single(t => t.OriginalName == "slow");
        Check(slow.InputSchema.ValueKind == JsonValueKind.Object && slow.InputSchema.GetProperty("type").GetString() == "object",
            "Undefined schema was not replaced with an empty object schema");
        Check(catalog.Tools.Single(t => t.OriginalName == "get_weather").Name == "weather__get_weather",
            "The already-valid name get_weather did not keep its exact qualified name");

        // --- Names stay bound to their tool across refreshes ------------------
        // A server that first lists only get.weather and later adds get_weather must not move the first advertised name.
        var evolving = new FakeToolSource("weather", [new SourceTool("get.weather", "Dotted", default)]);
        await using (var stable = new ToolRegistry([evolving], config, NullLogger<ToolRegistry>.Instance, clock))
        {
            var firstName = (await stable.GetCatalogAsync(false, ct)).Tools.Single().Name;
            evolving.Tools = [.. evolving.Tools, new SourceTool("get_weather", "Plain", default)];
            var refreshed = await stable.GetCatalogAsync(true, ct);
            Check(refreshed.Tools.Single(t => t.OriginalName == "get.weather").Name == firstName,
                $"get.weather moved from '{firstName}' when get_weather appeared");
            Check(refreshed.Tools.Single(t => t.OriginalName == "get_weather").Name == "weather__get_weather" &&
                  firstName != "weather__get_weather", $"get_weather did not get its own plain name (get.weather is '{firstName}')");
            await stable.InvokeAsync(firstName, Json("{}"), ct);
            Check(evolving.Calls.LastOrDefault().Tool == "get.weather",
                $"After the refresh '{firstName}' called '{evolving.Calls.LastOrDefault().Tool}' instead of get.weather");
        }

        // A tool literally named like get.weather's hashed name gets a name of its own, also when it replaces get.weather
        // in a later listing: the name advertised for get.weather never calls it. A tool listed twice is one tool.
        var hashedName = ToolNaming.Qualify("local", "get.weather");
        var literalTool = hashedName["local__".Length..];
        var replacing = new FakeToolSource("local",
        [
            new SourceTool("get.weather", null, default),
            new SourceTool(literalTool, null, default),
            new SourceTool("other", null, default),
            new SourceTool("other", null, default)
        ]);
        await using (var replaceRegistry = new ToolRegistry([replacing], config, NullLogger<ToolRegistry>.Instance, clock))
        {
            var together = (await replaceRegistry.GetCatalogAsync(false, ct)).Tools;
            Check(together.Count == 3 && together.Single(t => t.OriginalName == "get.weather").Name == hashedName &&
                  together.Single(t => t.OriginalName == literalTool).Name != hashedName,
                $"Listed together, get.weather and {literalTool} did not get distinct names: [{string.Join(", ", together.Select(t => t.Name))}]");

            replacing.Tools = [new SourceTool(literalTool, null, default)];
            var replaced = await replaceRegistry.GetCatalogAsync(true, ct);
            Check(replaced.Tools.Single().Name != hashedName,
                $"After {literalTool} replaced get.weather it took over get.weather's name '{hashedName}'");
            await ExpectThrows<UnknownToolException>(() => replaceRegistry.InvokeAsync(hashedName, Json("{}"), ct),
                "get.weather's advertised name after get.weather was replaced", errors);
            Check(!replacing.Calls.Any(c => c.Tool == literalTool), $"get.weather's advertised name called {literalTool}");
        }

        // --- Caching ----------------------------------------------------------
        var listsBefore = weather.ListCount;
        var brokenListsBefore = broken.ListCount;
        await registry.GetCatalogAsync(false, ct);
        Check(weather.ListCount == listsBefore && broken.ListCount == brokenListsBefore, "Cached catalog re-listed sources before expiry");
        clock.Advance(TimeSpan.FromSeconds(31)); // a failed source is retried after 30s; a healthy one keeps its 300s
        await registry.GetCatalogAsync(false, ct);
        Check(broken.ListCount == brokenListsBefore + 1, "The failed source was not retried after 30s");
        Check(weather.ListCount == listsBefore, "A healthy source was re-listed because another source had failed");
        await registry.GetCatalogAsync(true, ct);
        Check(weather.ListCount == listsBefore + 1, "forceRefresh did not re-list sources");
        await registry.GetCatalogAsync(true, ct);
        Check(weather.ListCount == listsBefore + 2, "A sequential forceRefresh (same clock time) did not re-list sources");

        // Concurrent forced refreshes coalesce: callers waiting behind an in-flight refresh reuse its result.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        weather.ListGate = gate.Task;
        var listsBeforeConcurrent = weather.ListCount;
        var concurrent = Enumerable.Range(0, 5).Select(_ => registry.GetCatalogAsync(true, ct)).ToList();
        gate.SetResult();
        await Task.WhenAll(concurrent);
        weather.ListGate = null;
        Check(weather.ListCount == listsBeforeConcurrent + 1,
            $"5 concurrent forced refreshes listed the source {weather.ListCount - listsBeforeConcurrent} time(s), expected 1");

        // --- Invocation -------------------------------------------------------
        var ok = await registry.InvokeAsync("weather__get_weather", Json("""{"city":"Oslo"}"""), ct);
        Check(!ok.IsError && ok.Content == "Sunny in Oslo" && !ok.Truncated, $"Successful call returned '{ok.Content}' (error={ok.IsError})");
        Check(weather.Calls.Last().Tool == "get_weather", "Source received the gateway name instead of its original tool name");

        await ExpectThrows<ToolArgumentException>(() => registry.InvokeAsync("weather__get_weather", Json("{}"), ct),
            "Missing required argument", errors);
        await ExpectThrows<ToolArgumentException>(() => registry.InvokeAsync("weather__get_weather", Json("[1,2]"), ct),
            "Non-object arguments", errors);

        var truncated = await registry.InvokeAsync(dotted.Name, default, ct);
        Check(truncated.IsError, "Tool-reported error flag was lost");
        Check(truncated.Truncated && truncated.Content.StartsWith(new string('x', 500), StringComparison.Ordinal) &&
              truncated.Content.Contains("truncated 400 characters", StringComparison.Ordinal),
            "Long output was not truncated to MaxResultChars with a marker");

        var timedOut = await registry.InvokeAsync("weather__slow", Json("{}"), ct);
        Check(timedOut.IsError && timedOut.Content.Contains("timed out", StringComparison.Ordinal),
            $"Slow tool did not time out cleanly: '{timedOut.Content}'");

        var thrown = await registry.InvokeAsync("boom__explode", Json("{}"), ct);
        Check(thrown.IsError && thrown.Content == ToolRegistry.ToolCallFailedMessage,
            $"Source exception not returned as the stable error result: '{thrown.Content}'");

        // --- Unknown names: throttled forced refresh --------------------------
        var listsBeforeUnknown = weather.ListCount;
        await ExpectThrows<UnknownToolException>(() => registry.InvokeAsync("weather__nope", Json("{}"), ct),
            "Unknown tool (fresh catalog)", errors);
        await ExpectThrows<UnknownToolException>(() => registry.InvokeAsync("weather__nope_again", Json("{}"), ct),
            "Second unknown tool (fresh catalog)", errors);
        Check(weather.ListCount == listsBeforeUnknown,
            $"Unknown tool names re-listed sources within {ToolRegistry.UnknownToolRefreshInterval.TotalSeconds:0}s of the last refresh");

        // A tool that appears after the last listing is found by one refresh once the catalog is old enough.
        weather.Tools = [.. weather.Tools, new SourceTool("new_tool", "Added later", default)];
        clock.Advance(ToolRegistry.UnknownToolRefreshInterval + TimeSpan.FromSeconds(1));
        var added = await registry.InvokeAsync("weather__new_tool", Json("{}"), ct);
        Check(!added.IsError, "Newly added tool was not resolved by refreshing the catalog");
        Check(weather.ListCount == listsBeforeUnknown + 1, $"Resolving the new tool re-listed {weather.ListCount - listsBeforeUnknown} time(s), expected 1");

        // Names no catalog entry can have (blank, spaces, dots) are unknown at once, even when the catalog is old enough
        // to refresh for an unknown name.
        clock.Advance(ToolRegistry.UnknownToolRefreshInterval + TimeSpan.FromSeconds(1));
        var listsBeforeInvalid = weather.ListCount;
        await ExpectThrows<UnknownToolException>(() => registry.InvokeAsync(" ", Json("{}"), ct), "Whitespace-only tool name", errors);
        await ExpectThrows<UnknownToolException>(() => registry.InvokeAsync("", Json("{}"), ct), "Empty tool name", errors);
        await ExpectThrows<UnknownToolException>(() => registry.InvokeAsync("weather__get.weather", Json("{}"), ct),
            "Tool name with a character no gateway name has", errors);
        Check(weather.ListCount == listsBeforeInvalid, "A name that cannot be a gateway name re-listed the sources");

        // --- Helpers and disposal --------------------------------------------
        var (small, smallTruncated) = ToolRegistry.Truncate("abc", 500);
        Check(small == "abc" && !smallTruncated, "Short text was altered by Truncate");

        var disposed = new ToolRegistry([new FakeToolSource("x", [])], new ToolAgentConfig(), NullLogger<ToolRegistry>.Instance, TimeProvider.System);
        await disposed.DisposeAsync();
        await disposed.DisposeAsync(); // idempotent
        await ExpectThrows<ObjectDisposedException>(() => disposed.GetCatalogAsync(false, ct), "Catalog after disposal", errors);
        await ExpectThrows<ObjectDisposedException>(() => disposed.InvokeAsync("x__y", Json("{}"), ct), "Invoke after disposal", errors);

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Registry catalog, caching, invocation, throttling, and disposal behave correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static async Task ExpectThrows<TException>(Func<Task> action, string label, List<string> errors)
        where TException : Exception
    {
        try
        {
            await action();
            errors.Add($"{label}: expected {typeof(TException).Name} but the call succeeded");
        }
        catch (TException)
        {
            // expected
        }
        catch (Exception ex)
        {
            errors.Add($"{label}: expected {typeof(TException).Name} but got {ex.GetType().Name}: {ex.Message}");
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
