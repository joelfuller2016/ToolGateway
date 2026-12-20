using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Drives <see cref="McpToolSource"/>'s real HTTP transport against an in-process Streamable HTTP server and verifies
/// that each session's transport and HttpClient are disposed after its client (also when initialization fails), that
/// the HttpClient has no timeout of its own, and that a replacement session still sends <c>Mcp-Param-*</c> headers.
/// </summary>
public sealed class McpHttpTransportTest : IPluginTest<ToolAgentPlugin>
{
    private readonly ILoggerFactory _loggerFactory;

    public McpHttpTransportTest(ILoggerFactory loggerFactory) => _loggerFactory = loggerFactory;

    public string TestName => "mcp-http-transport";
    public string Description => "Disposes HTTP transports with their sessions, leaves timing to the registry, and keeps Mcp-Param headers across reconnects";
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

        // --- The HttpClient leaves timing to the registry's deadline ------------------------------------------
        using (var client = McpToolSource.CreateHttpClient(null))
            Check(client.Timeout == Timeout.InfiniteTimeSpan, $"The MCP HttpClient times out on its own after {client.Timeout}");

        var server = new FakeMcpHttpServer();
        var source = new McpToolSource(new McpServerConfig { Name = "remote", Transport = McpTransportKind.Http, Url = "http://localhost/mcp" },
            _loggerFactory, connect: null, httpHandler: server.CreateHandler);
        try
        {
            // --- A failed initialization releases its transport -----------------------------------------------
            server.FailInitialize = true;
            try
            {
                await source.ListToolsAsync(ct);
                errors.Add("Listing succeeded although the server failed to initialize");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // expected
            }

            Check(server.Handlers.Count == 1 && server.Handlers[0].Disposed, "The HTTP transport of a failed initialization was not disposed");

            // --- Mcp-Param headers before and after a reconnect -----------------------------------------------
            server.FailInitialize = false;
            var tools = await source.ListToolsAsync(ct);
            Check(tools.Any(t => t.Name == "forecast"), "The HTTP server's tool was not listed");
            await source.CallToolAsync("forecast", City("Oslo"), ct);
            Check(server.ParamHeaders.LastOrDefault() == "Oslo", "The first session did not send Mcp-Param-City");

            // The connection breaks: the lease is retired, and its client and transport are disposed.
            server.FailNextCall = true;
            try
            {
                await source.CallToolAsync("forecast", City("Oslo"), ct);
                errors.Add("A call succeeded although its connection broke");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // expected
            }

            Check(server.Handlers.Count == 2 && server.Handlers[1].Disposed,
                "The HTTP transport of a retired session was not disposed after its client");

            var replaced = await source.CallToolAsync("forecast", City("Bergen"), ct);
            Check(server.Handlers.Count == 3 && replaced.Text == "Sunny in Bergen", "The call after the broken connection did not reconnect");
            Check(server.ParamHeaders.LastOrDefault() == "Bergen",
                $"The first call on the replacement session sent Mcp-Param-City '{server.ParamHeaders.LastOrDefault() ?? "(none)"}' instead of 'Bergen'");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"HTTP transport test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            await source.DisposeAsync();
        }

        Check(server.Handlers.Count > 0 && server.Handlers.All(h => h.Disposed), "An HTTP transport was still undisposed after the source was disposed");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "HTTP transports are disposed with their sessions and replacement sessions keep Mcp-Param headers" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static Dictionary<string, JsonElement> City(string city)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new { city }));
        return new Dictionary<string, JsonElement> { ["city"] = document.RootElement.GetProperty("city").Clone() };
    }
}
