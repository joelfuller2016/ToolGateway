using System.IO.Pipelines;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// The SDK's own MCP server, run in-process over a pair of pipes and connected to a real <see cref="McpClient"/>,
/// so tests can end a session from the server side (as a server process exiting does) without launching anything.
/// </summary>
internal sealed class InProcessMcpServer : IAsyncDisposable
{
    private readonly Pipe _clientToServer = new();
    private readonly Pipe _serverToClient = new();
    private readonly CancellationTokenSource _stop = new();
    private McpServer? _server;
    private Task _run = Task.CompletedTask;

    private InProcessMcpServer()
    {
    }

    /// <summary>The connected client. Whoever uses it owns its disposal (here, the <see cref="McpToolSource"/>).</summary>
    public McpClient Client { get; private set; } = null!;

    /// <summary>Starts a server exposing <c>echo(text)</c> and connects a client to it.</summary>
    public static async Task<InProcessMcpServer> StartAsync(ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var instance = new InProcessMcpServer();
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "in-process", Version = "1.0.0" },
            ToolCollection =
            [
                McpServerTool.Create((string text) => text, new McpServerToolCreateOptions { Name = "echo", Description = "Returns its text" })
            ]
        };

        instance._server = McpServer.Create(
            new StreamServerTransport(instance._clientToServer.Reader.AsStream(), instance._serverToClient.Writer.AsStream(), "in-process", loggerFactory),
            options, loggerFactory, null);
        instance._run = instance._server.RunAsync(instance._stop.Token);
        instance.Client = await McpClient.CreateAsync(
            new StreamClientTransport(instance._clientToServer.Writer.AsStream(), instance._serverToClient.Reader.AsStream(), loggerFactory),
            loggerFactory: loggerFactory, cancellationToken: ct);
        return instance;
    }

    /// <summary>Closes the server's output, which is what the client sees when a server process exits.</summary>
    public ValueTask EndSessionAsync() => _serverToClient.Writer.CompleteAsync();

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await IgnoreFailureAsync(() => _serverToClient.Writer.CompleteAsync());
        await IgnoreFailureAsync(() => _clientToServer.Writer.CompleteAsync());
        if (_server is not null)
            await IgnoreFailureAsync(() => _server.DisposeAsync());
        await IgnoreFailureAsync(() => new ValueTask(_run));
        _stop.Dispose();
    }

    // Teardown of a session that already ended may throw; it must not hide the test's own result.
    private static async ValueTask IgnoreFailureAsync(Func<ValueTask> action)
    {
        try
        {
            await action();
        }
        catch (Exception)
        {
            // ignored: teardown only
        }
    }
}
