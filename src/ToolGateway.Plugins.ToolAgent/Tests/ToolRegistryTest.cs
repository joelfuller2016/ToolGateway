using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Exercises <see cref="ToolRegistry"/> catalog building, naming, caching, argument checks,
/// timeouts, error isolation, and truncation against in-memory tool sources.
/// </summary>
public sealed class ToolRegistryTest : IPluginTest<ToolAgentPlugin>
{
    public string TestName => "tool-registry";
    public string Description => "Builds catalogs from multiple sources and invokes tools with validation, timeouts, and truncation";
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

        var broken = new FakeToolSource("broken", [], listFailure: new InvalidOperationException("server exited"));
        var throwing = new FakeToolSource("boom",
            [new SourceTool("explode", "Throws", default)],
            call: (_, _, _) => throw new InvalidOperationException("kaboom"));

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
        Check(!brokenStatus.Healthy && brokenStatus.Error == "server exited", "Failing source not reported unhealthy with its error");
        Check(catalog.Sources.Single(s => s.Name == "weather").ToolCount == 3, "Weather source tool count wrong");

        var dotted = catalog.Tools.Single(t => t.OriginalName == "get.weather");
        Check(dotted.Description == "get.weather", "Missing description did not fall back to the tool name");
        Check(dotted.InputSchema.GetProperty("type").GetString() == "object", "Schema without type was not normalized to object");
        var slow = catalog.Tools.Single(t => t.OriginalName == "slow");
        Check(slow.InputSchema.ValueKind == JsonValueKind.Object && slow.InputSchema.GetProperty("type").GetString() == "object",
            "Undefined schema was not replaced with an empty object schema");

        // --- Caching ----------------------------------------------------------
        var listsBefore = weather.ListCount;
        await registry.GetCatalogAsync(false, ct);
        Check(weather.ListCount == listsBefore, "Cached catalog re-listed sources before expiry");
        clock.Advance(TimeSpan.FromSeconds(31)); // a failed source caps the TTL at 30s
        await registry.GetCatalogAsync(false, ct);
        Check(weather.ListCount == listsBefore + 1, "Catalog was not refreshed after the failed-source retry window");
        await registry.GetCatalogAsync(true, ct);
        Check(weather.ListCount == listsBefore + 2, "forceRefresh did not re-list sources");

        // --- Invocation -------------------------------------------------------
        var ok = await registry.InvokeAsync("weather__get_weather", Json("""{"city":"Oslo"}"""), ct);
        Check(!ok.IsError && ok.Content == "Sunny in Oslo" && !ok.Truncated, $"Successful call returned '{ok.Content}' (error={ok.IsError})");
        Check(weather.Calls.Last().Tool == "get_weather", "Source received the gateway name instead of its original tool name");

        await ExpectThrows<ToolArgumentException>(() => registry.InvokeAsync("weather__get_weather", Json("{}"), ct),
            "Missing required argument", errors);
        await ExpectThrows<ToolArgumentException>(() => registry.InvokeAsync("weather__get_weather", Json("[1,2]"), ct),
            "Non-object arguments", errors);
        await ExpectThrows<UnknownToolException>(() => registry.InvokeAsync("weather__nope", Json("{}"), ct),
            "Unknown tool", errors);

        var truncated = await registry.InvokeAsync(dotted.Name, default, ct);
        Check(truncated.IsError, "Tool-reported error flag was lost");
        Check(truncated.Truncated && truncated.Content.StartsWith(new string('x', 500), StringComparison.Ordinal) &&
              truncated.Content.Contains("truncated 400 characters", StringComparison.Ordinal),
            "Long output was not truncated to MaxResultChars with a marker");

        var timedOut = await registry.InvokeAsync("weather__slow", Json("{}"), ct);
        Check(timedOut.IsError && timedOut.Content.Contains("timed out", StringComparison.Ordinal),
            $"Slow tool did not time out cleanly: '{timedOut.Content}'");

        var thrown = await registry.InvokeAsync("boom__explode", Json("{}"), ct);
        Check(thrown.IsError && thrown.Content == "Tool call failed: kaboom", $"Source exception not returned as error result: '{thrown.Content}'");

        // A tool that appears after the last listing is found via a one-time refresh.
        weather.Tools = [.. weather.Tools, new SourceTool("new_tool", "Added later", default)];
        var added = await registry.InvokeAsync("weather__new_tool", Json("{}"), ct);
        Check(!added.IsError, "Newly added tool was not resolved by refreshing the catalog");

        // --- Helpers ----------------------------------------------------------
        var (small, smallTruncated) = ToolRegistry.Truncate("abc", 500);
        Check(small == "abc" && !smallTruncated, "Short text was altered by Truncate");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Registry catalog, caching, and invocation behave correctly" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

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
