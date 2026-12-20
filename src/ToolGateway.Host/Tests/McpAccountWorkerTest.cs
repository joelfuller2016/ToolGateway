using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Runs /mcp in an isolated account worker, built as Program.cs builds one: the worker's own middleware first, the
/// MCP key check with Mcp:ApiKey set to the worker key (as <see cref="AccountMode.Configure"/> sets it), then gateway
/// authentication, which accepts that key and trusts no loopback caller. The worker key must open /mcp; no key or
/// another account's key must get 401.
/// </summary>
public sealed class McpAccountWorkerTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IPluginManager _pluginManager;
    private readonly InstructionService _instructions;

    public McpAccountWorkerTest(IPluginManager pluginManager, InstructionService instructions)
    {
        _pluginManager = pluginManager;
        _instructions = instructions;
    }

    public string TestName => "mcp-account-worker-key";
    public string Description => "In an isolated account worker, the worker key opens /mcp (initialize, tools/list, gateway_plugins); no key or another account's key get 401";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        // Shaped like the portal's keys: RFC 6750 bearer tokens that do not start with tgk_.
        var workerKey = "worker-" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)) + "+/~.==";
        var otherKey = "worker-" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var accountId = Guid.NewGuid().ToString();
        // The directory is only a name here: nothing in this test creates or opens it.
        var account = new AccountMode(accountId, Path.Combine(Path.GetTempPath(), accountId), workerKey);

        try
        {
            await using var worker = await IsolatedMcpGateway.StartAsync(IsolatedMcpGateway.Settings(workerKey),
                _pluginManager, _instructions, ct, accountMode: account);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            foreach (var (label, authorization, expected) in new (string, string?, HttpStatusCode)[]
                     {
                         ("the worker key", $"Bearer {workerKey}", HttpStatusCode.OK),
                         ("no Authorization header", null, HttpStatusCode.Unauthorized),
                         ("another account's key", $"Bearer {otherKey}", HttpStatusCode.Unauthorized)
                     })
            {
                using var response = await McpTestSupport.PostInitializeAsync(http, worker.Endpoint, authorization, ct);
                if (response.StatusCode != expected)
                    errors.Add($"POST /mcp with {label} returned {(int)response.StatusCode}, expected {(int)expected}");
            }

            await using var client = await worker.ConnectAsync(workerKey, ct);
            var tools = await client.ListToolsAsync(cancellationToken: ct);
            if (tools.Count != 3)
                errors.Add($"tools/list with the worker key returned {tools.Count} tool(s), expected 3");
            var plugins = await client.CallToolAsync("gateway_plugins", cancellationToken: ct);
            using var json = McpTestSupport.ParseSuccess(plugins, "gateway_plugins", errors);
        }
        catch (Exception ex)
        {
            errors.Add($"Account worker MCP check failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();

        if (errors.Count > 0)
        {
            return new TestResult(false, TestName, PluginName, Category,
                $"{errors.Count} account worker MCP error(s)", sw.Elapsed, string.Join("\n", errors));
        }

        return new TestResult(true, TestName, PluginName, Category,
            "In an account worker the worker key opens /mcp (initialize, tools/list, gateway_plugins); no key or another account's key get 401",
            sw.Elapsed, null);
    }
}
