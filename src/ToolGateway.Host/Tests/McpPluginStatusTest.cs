using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Calls gateway_plugins through an isolated MCP endpoint and checks every registered plugin's enabled flag
/// and status: a plugin disabled in configuration is never initialized, so it must read Disabled, not the
/// Unloaded of a plugin that has not started yet.
/// </summary>
public sealed class McpPluginStatusTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IPluginManager _pluginManager;
    private readonly InstructionService _instructions;

    public McpPluginStatusTest(IPluginManager pluginManager, InstructionService instructions)
    {
        _pluginManager = pluginManager;
        _instructions = instructions;
    }

    public string TestName => "mcp-plugins-disabled-status";
    public string Description => "Calls gateway_plugins over MCP: each plugin reports its configured enabled flag, and a plugin disabled in configuration reads Disabled, not Unloaded";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var registered = _pluginManager.GetRegisteredPlugins();
        var disabledCount = 0;
        var apiKey = McpTestSupport.NewApiKey();

        try
        {
            await using var gateway = await IsolatedMcpGateway.StartAsync(
                McpTestSupport.ConfigWithKey(apiKey), _pluginManager, _instructions, ct);
            await using var client = await gateway.ConnectAsync(apiKey, ct);

            var result = await client.CallToolAsync("gateway_plugins", cancellationToken: ct);
            using var json = McpTestSupport.ParseSuccess(result, "gateway_plugins", errors);
            if (json is not null && json.RootElement.ValueKind != JsonValueKind.Array)
                errors.Add("gateway_plugins did not return a JSON array");
            else if (json is not null)
            {
                var entries = json.RootElement.EnumerateArray().ToList();
                if (entries.Count != registered.Count)
                    errors.Add($"gateway_plugins listed {entries.Count} plugin(s), {registered.Count} are registered");

                foreach (var plugin in registered)
                {
                    var entry = entries.FirstOrDefault(e =>
                        McpTestSupport.TryGetProperty(e, "name", out var name)
                        && string.Equals(name.GetString(), plugin.Name, StringComparison.OrdinalIgnoreCase));
                    if (entry.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add($"{plugin.Name}: not listed");
                        continue;
                    }

                    var disabledInConfig = _pluginManager.GetPluginConfig(plugin.Name) is { Enabled: false };
                    if (disabledInConfig)
                        disabledCount++;
                    var expectedStatus = disabledInConfig
                        ? nameof(PluginStatus.Disabled)
                        : _pluginManager.GetPluginStatus(plugin.Name).ToString();

                    if (!McpTestSupport.TryGetProperty(entry, "enabled", out var enabled)
                        || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        errors.Add($"{plugin.Name}: no boolean 'enabled' field");
                    else if (enabled.GetBoolean() == disabledInConfig)
                        errors.Add($"{plugin.Name}: enabled = {enabled.GetBoolean()}, configuration says {!disabledInConfig}");

                    if (!McpTestSupport.TryGetProperty(entry, "status", out var status)
                        || status.ValueKind != JsonValueKind.String)
                        errors.Add($"{plugin.Name}: no 'status' field");
                    else if (status.GetString() != expectedStatus)
                        errors.Add($"{plugin.Name}: status = {status.GetString()}, expected {expectedStatus}");
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"gateway_plugins check failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} plugin status error(s)", sw.Elapsed, string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            $"gateway_plugins reported {registered.Count} plugin(s) with their enabled flag; the {disabledCount} disabled in configuration read Disabled",
            sw.Elapsed, null);
    }
}
