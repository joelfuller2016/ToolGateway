using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Ends MCP sessions from the server side while they are idle (an in-process SDK server whose output closes, as when a
/// server process exits) and verifies the next call and listing reconnect instead of reusing the dead session; also
/// checks which failures count as transport failures.
/// </summary>
public sealed class McpSessionReconnectTest : IPluginTest<ToolAgentPlugin>
{
    private readonly ILoggerFactory _loggerFactory;

    public McpSessionReconnectTest(ILoggerFactory loggerFactory) => _loggerFactory = loggerFactory;

    public string TestName => "mcp-session-reconnect";
    public string Description => "Reconnects when an MCP server ended its session while idle, and classifies transport failures";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        // --- Transport failure classification ----------------------------------
        Check(McpToolSource.IsTransportFailure(new IOException("closed"), sessionEnded: false, CancellationToken.None),
            "IOException was not a transport failure");
        Check(McpToolSource.IsTransportFailure(new TaskCanceledException(), sessionEnded: true, CancellationToken.None),
            "A cancellation nobody requested on an ended session was not a transport failure");
        Check(!McpToolSource.IsTransportFailure(new TaskCanceledException(), sessionEnded: false, CancellationToken.None),
            "A cancellation on a live session was treated as a transport failure");
        using (var requested = new CancellationTokenSource())
        {
            await requested.CancelAsync();
            Check(!McpToolSource.IsTransportFailure(new OperationCanceledException(requested.Token), sessionEnded: true, requested.Token),
                "A cancellation the caller or deadline requested was treated as a transport failure");
        }
        Check(!McpToolSource.IsTransportFailure(new McpException("tool rejected the call"), sessionEnded: false, CancellationToken.None),
            "An MCP protocol error was treated as a transport failure");

        // --- Sessions that end while idle ---------------------------------------
        var servers = new List<InProcessMcpServer>();
        var source = new McpToolSource(new McpServerConfig { Name = "inproc", Command = "unused" }, _loggerFactory, async token =>
        {
            var server = await InProcessMcpServer.StartAsync(_loggerFactory, token);
            lock (servers)
                servers.Add(server);
            return new McpToolSource.McpConnection(server.Client, null);
        });

        try
        {
            await using var registry = new ToolRegistry([source], new ToolAgentConfig { ToolCallTimeoutSeconds = 10 },
                _loggerFactory.CreateLogger<ToolRegistry>(), TimeProvider.System);

            var catalog = await registry.GetCatalogAsync(false, ct);
            Check(catalog.Sources.Single().Healthy && catalog.Tools.Any(t => t.Name == "inproc__echo"),
                $"In-process server did not list echo: [{string.Join(", ", catalog.Tools.Select(t => t.Name))}]");

            var before = await registry.InvokeAsync("inproc__echo", Json("""{"text":"before"}"""), ct);
            Check(!before.IsError && before.Content == "before", $"Call on the first session returned '{before.Content}'");

            // The server goes away while nothing uses the session: the next call must reconnect, not fail on it.
            await EndIdleSessionAsync(servers[^1], ct);
            var after = await registry.InvokeAsync("inproc__echo", Json("""{"text":"after"}"""), ct);
            Check(!after.IsError && after.Content == "after",
                $"The first call after the server ended its idle session failed: '{after.Content}'");
            Check(servers.Count == 2, $"Expected one new session for the call, saw {servers.Count - 1}");

            // Listing reconnects the same way.
            await EndIdleSessionAsync(servers[^1], ct);
            var tools = await source.ListToolsAsync(ct);
            Check(tools.Any(t => t.Name == "echo"), "Listing after the server ended its idle session did not return echo");
            Check(servers.Count == 3, $"Expected one new session for the listing, saw {servers.Count - 2}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Session reconnect test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            foreach (var server in servers)
                await server.DisposeAsync();
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Idle sessions the server ended are replaced before the next call or listing" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static async Task EndIdleSessionAsync(InProcessMcpServer server, CancellationToken ct)
    {
        await server.EndSessionAsync();
        await server.Client.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
