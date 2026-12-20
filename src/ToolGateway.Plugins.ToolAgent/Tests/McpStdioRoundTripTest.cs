using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Launches the reference <c>mcp-server-time</c> MCP server over stdio and performs a real
/// list-tools and call-tool round trip through <see cref="McpToolSource"/> and <see cref="ToolRegistry"/>.
/// </summary>
/// <remarks>
/// Requires <c>mcp-server-time</c> on PATH or in <c>~/.local/bin</c>
/// (install with <c>uv tool install mcp-server-time</c>). When it is absent the test reports a skip,
/// because <c>/api/tests/run</c> executes every category and a missing optional dependency is not a defect.
/// </remarks>
public sealed class McpStdioRoundTripTest : IPluginTest<ToolAgentPlugin>
{
    private readonly ILoggerFactory _loggerFactory;

    public McpStdioRoundTripTest(ILoggerFactory loggerFactory) => _loggerFactory = loggerFactory;

    public string TestName => "mcp-stdio-round-trip";
    public string Description => "Connects to mcp-server-time over stdio, lists tools, and calls get_current_time";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var command = FindExecutable("mcp-server-time");
        if (command is null)
        {
            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                "Skipped: mcp-server-time not found on PATH or in ~/.local/bin (install: uv tool install mcp-server-time)",
                sw.Elapsed, null);
        }

        var errors = new List<string>();
        var config = new ToolAgentConfig
        {
            ToolCallTimeoutSeconds = 60,
            McpServers = [new McpServerConfig { Name = "time", Command = command, Arguments = ["--local-timezone=UTC"] }]
        };

        try
        {
            await using var registry = new ToolRegistry(
                config.McpServers.Select(s => (IToolSource)new McpToolSource(s, _loggerFactory)).ToList(),
                config, _loggerFactory.CreateLogger<ToolRegistry>(), TimeProvider.System);

            var catalog = await registry.GetCatalogAsync(false, ct);
            var status = catalog.Sources.Single();
            if (!status.Healthy)
                errors.Add($"time server failed to list tools: {status.Error}");

            var tool = catalog.Tools.FirstOrDefault(t => t.OriginalName == "get_current_time");
            if (tool is null)
            {
                errors.Add($"get_current_time not listed; got [{string.Join(", ", catalog.Tools.Select(t => t.OriginalName))}]");
            }
            else
            {
                if (tool.Name != "time__get_current_time")
                    errors.Add($"Unexpected gateway name '{tool.Name}'");
                if (!tool.InputSchema.TryGetProperty("properties", out var props) || !props.TryGetProperty("timezone", out _))
                    errors.Add("get_current_time schema lacks the 'timezone' property");

                var result = await registry.InvokeAsync(tool.Name, Json("""{"timezone":"UTC"}"""), ct);
                if (result.IsError)
                    errors.Add($"get_current_time returned an error: {result.Content}");
                else if (!result.Content.Contains("UTC", StringComparison.Ordinal) ||
                         !result.Content.Contains(DateTime.UtcNow.Year.ToString(), StringComparison.Ordinal))
                    errors.Add($"get_current_time output lacks timezone or current year: {result.Content}");

                var invalid = await registry.InvokeAsync(tool.Name, Json("""{"timezone":"Not/AZone"}"""), ct);
                if (!invalid.IsError)
                    errors.Add("Invalid timezone was not reported as a tool error");

                // Concurrent calls share one leased MCP client; none may fail or observe a disposed client.
                var concurrent = await Task.WhenAll(Enumerable.Range(0, 5)
                    .Select(_ => registry.InvokeAsync(tool.Name, Json("""{"timezone":"UTC"}"""), ct)));
                var failedConcurrent = concurrent.Where(r => r.IsError).Select(r => r.Content).ToList();
                if (failedConcurrent.Count > 0)
                    errors.Add($"{failedConcurrent.Count} of 5 concurrent calls failed: {string.Join(" | ", failedConcurrent)}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Round trip failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Listed and called get_current_time over stdio" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string? FindExecutable(string name)
    {
        var extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", "" } : new[] { "" };
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));

        foreach (var directory in directories)
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory.Trim(), name + extension);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }
}
