using System.Diagnostics;
using System.Net;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Checks how Program.cs reads Mcp:ApiKey (through <see cref="GatewayMcpEndpoint.ReadApiKey"/>): unset keeps
/// /mcp off; surrounding whitespace, such as the trailing newline of a secret file, is trimmed, and the trimmed
/// key then authenticates; an empty or weak value stops startup with an error that names the setting and does
/// not echo the value.
/// </summary>
public sealed class McpApiKeyConfigTest : IPluginTest<ProxyGatewayMarker>
{
    // 32 characters, 16 different ones: the shortest value the rules accept.
    private const string ShortestAccepted = "0123456789abcdef0123456789abcdef";

    private readonly IPluginManager _pluginManager;
    private readonly InstructionService _instructions;

    public McpApiKeyConfigTest(IPluginManager pluginManager, InstructionService instructions)
    {
        _pluginManager = pluginManager;
        _instructions = instructions;
    }

    public string TestName => "mcp-api-key-config";
    public string Description => "Checks Mcp:ApiKey handling: unset keeps /mcp off, surrounding whitespace is trimmed and the key then authenticates, and an empty or weak value fails startup without echoing it";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var key = McpTestSupport.NewApiKey();

        if (GatewayMcpEndpoint.ReadApiKey(McpTestSupport.ConfigWithKey(null)) is not null)
            errors.Add("An unset key did not leave the endpoint off");

        foreach (var (label, value, expected) in new[]
                 {
                     ("a trailing newline", $"{key}\n", key),
                     ("surrounding spaces", $"  {key}  ", key),
                     ("a tab and CRLF", $"\t{key}\r\n", key),
                     ("the shortest accepted value", ShortestAccepted, ShortestAccepted)
                 })
        {
            try
            {
                if (GatewayMcpEndpoint.ReadApiKey(McpTestSupport.ConfigWithKey(value)) != expected)
                    errors.Add($"A key with {label} was not read as the key itself");
            }
            catch (InvalidOperationException ex)
            {
                errors.Add($"A key with {label} was refused: {ex.Message}");
            }
        }

        foreach (var (label, value) in new[]
                 {
                     ("an empty value", ""),
                     ("only whitespace", " \r\n"),
                     ("31 characters", ShortestAccepted[..31]),
                     ("one character 64 times", new string('a', 64)),
                     ("a space inside", ShortestAccepted[..16] + " " + ShortestAccepted[16..])
                 })
        {
            try
            {
                GatewayMcpEndpoint.ReadApiKey(McpTestSupport.ConfigWithKey(value));
                errors.Add($"{label} did not fail startup");
            }
            catch (InvalidOperationException ex)
            {
                if (!ex.Message.Contains(GatewayMcpEndpoint.ApiKeySetting, StringComparison.Ordinal))
                    errors.Add($"The error for {label} does not name {GatewayMcpEndpoint.ApiKeySetting}");
                if (value.Trim().Length > 0 && ex.Message.Contains(value.Trim(), StringComparison.Ordinal))
                    errors.Add($"The error for {label} echoes the configured value");
            }
        }

        // End to end: the endpoint enabled from a padded value accepts the key without the padding.
        try
        {
            await using var gateway = await IsolatedMcpGateway.StartAsync(
                McpTestSupport.ConfigWithKey($"{key}\n"), _pluginManager, _instructions, ct);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var response = await McpTestSupport.PostInitializeAsync(http, gateway.Endpoint, $"Bearer {key}", ct);
            if (response.StatusCode != HttpStatusCode.OK)
                errors.Add($"With the key configured as key + newline, POST /mcp with the key returned {(int)response.StatusCode}, expected 200");
        }
        catch (Exception ex)
        {
            errors.Add($"The padded-key endpoint check failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} MCP key error(s)", sw.Elapsed, string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "Mcp:ApiKey: unset is off, surrounding whitespace is trimmed and authenticates, empty and weak values fail without echoing the value",
            sw.Elapsed, null);
    }
}
