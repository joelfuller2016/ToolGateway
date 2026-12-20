using System.Net;
using System.Net.Http.Headers;
using ModelContextProtocol.Client;
using ToolGateway.Contracts;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Runs the production MCP wiring from <see cref="GatewayMcpEndpoint"/> in its own in-process web host
/// on a random 127.0.0.1 port, so a test can enable the endpoint with a key of its choosing. It shares the
/// running gateway's plugin registry and instructions (read-only), maps nothing but the MCP endpoint, starts
/// no plugin, and reads no configuration file or environment variable: it sees only the configuration given.
/// </summary>
internal sealed class IsolatedMcpGateway : IAsyncDisposable
{
    private readonly WebApplication _app;

    private IsolatedMcpGateway(WebApplication app, Uri endpoint)
    {
        _app = app;
        Endpoint = endpoint;
    }

    /// <summary>Absolute URL of the MCP endpoint.</summary>
    public Uri Endpoint { get; }

    /// <summary>Reads the key from <paramref name="configuration"/> as Program.cs does, then starts the endpoint.</summary>
    public static async Task<IsolatedMcpGateway> StartAsync(
        IConfiguration configuration, IPluginManager plugins, InstructionService instructions, CancellationToken ct)
    {
        var apiKey = GatewayMcpEndpoint.ReadApiKey(configuration)
            ?? throw new InvalidOperationException($"{GatewayMcpEndpoint.ApiKeySetting} is not set, so the MCP endpoint would be off.");

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddLogging();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(plugins);
        builder.Services.AddSingleton(instructions);
        builder.Services.AddGatewayMcp();

        var app = builder.Build();
        app.MapGatewayMcp(apiKey);
        try
        {
            await app.StartAsync(ct);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        return new IsolatedMcpGateway(app, new Uri(app.Urls.First().TrimEnd('/') + GatewayMcpEndpoint.Route));
    }

    /// <summary>Connects an MCP client, initialize handshake included, that sends <paramref name="bearerToken"/>.</summary>
    public Task<McpClient> ConnectAsync(string bearerToken, CancellationToken ct)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = Endpoint, TransportMode = HttpTransportMode.StreamableHttp },
            http, ownsHttpClient: true);
        return McpClient.CreateAsync(transport, cancellationToken: ct);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _app.StopAsync();
        }
        finally
        {
            await _app.DisposeAsync();
        }
    }
}
