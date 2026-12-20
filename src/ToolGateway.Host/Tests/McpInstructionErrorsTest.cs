using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Calls gateway_instructions through an isolated MCP endpoint with a registered plugin name and with
/// unknown, blank and over-long names. The invalid ones must come back as error results whose text tells
/// the caller what to do, not the SDK's generic tool error.
/// </summary>
public sealed class McpInstructionErrorsTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IPluginManager _pluginManager;
    private readonly InstructionService _instructions;

    public McpInstructionErrorsTest(IPluginManager pluginManager, InstructionService instructions)
    {
        _pluginManager = pluginManager;
        _instructions = instructions;
    }

    public string TestName => "mcp-instructions-errors";
    public string Description => "Calls gateway_instructions over MCP: a registered name returns its instructions; unknown, blank and over-long names return an error that says to call gateway_plugins";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var apiKey = McpTestSupport.NewApiKey();
        var unknownName = $"no-such-plugin-{Guid.NewGuid():N}";

        try
        {
            await using var gateway = await IsolatedMcpGateway.StartAsync(
                McpTestSupport.ConfigWithKey(apiKey), _pluginManager, _instructions, ct);
            await using var client = await gateway.ConnectAsync(apiKey, ct);

            // A registered plugin: its instructions, as the instruction service has them.
            var known = _pluginManager.GetRegisteredPlugins().OrderBy(p => p.Name, StringComparer.Ordinal).FirstOrDefault();
            if (known is null)
            {
                errors.Add("No plugin is registered to ask for");
            }
            else
            {
                var result = await client.CallToolAsync("gateway_instructions",
                    new Dictionary<string, object?> { ["pluginName"] = known.Name }, cancellationToken: ct);
                using var json = McpTestSupport.ParseSuccess(result, $"gateway_instructions({known.Name})", errors);
                var expected = _instructions.GetPluginInstructions(known.Name).Count;
                if (json is not null && (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() != expected))
                    errors.Add($"gateway_instructions({known.Name}) did not return its {expected} instruction(s) as a JSON array");
            }

            // Invalid names: an error result naming the problem and the way out.
            foreach (var (label, name, detail) in new[]
                     {
                         ("an unknown name", unknownName, unknownName),
                         ("a blank name", "   ", "required"),
                         ("a name over 128 characters", new string('x', 129), "128")
                     })
            {
                var result = await client.CallToolAsync("gateway_instructions",
                    new Dictionary<string, object?> { ["pluginName"] = name }, cancellationToken: ct);
                var text = McpTestSupport.FirstText(result);
                if (result.IsError != true)
                    errors.Add($"gateway_instructions with {label} did not return an error result");
                else if (!text.Contains("gateway_plugins", StringComparison.Ordinal) || !text.Contains(detail, StringComparison.Ordinal))
                    errors.Add($"gateway_instructions with {label} returned '{text}', which does not mention '{detail}' and gateway_plugins");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"gateway_instructions check failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} instruction error(s)", sw.Elapsed, string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "gateway_instructions returns instructions for a registered plugin and an actionable error for unknown, blank and over-long names",
            sw.Elapsed, null);
    }
}
