using System.Net.Http.Headers;
using ModelContextProtocol.Client;
using ToolGateway.Contracts;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Runs the production MCP wiring from <see cref="GatewayMcpEndpoint"/> in its own in-process web host on a random
/// 127.0.0.1 port, built as Program.cs builds it: an account worker's middleware first (in account mode), then the
/// MCP key check, then gateway authentication and authorization. It shares the running gateway's plugin registry and
/// instructions (read-only), starts no plugin, and reads no configuration file or environment variable: it sees only
/// the settings given.
/// </summary>
internal sealed class IsolatedMcpGateway : IAsyncDisposable
{
    private readonly WebApplication _app;

    private IsolatedMcpGateway(WebApplication app)
    {
        _app = app;
        BaseAddress = new Uri(app.Urls.First().TrimEnd('/') + "/");
        Endpoint = new Uri(BaseAddress, GatewayMcpEndpoint.Route.TrimStart('/'));
    }

    /// <summary>Address of the host, with a trailing slash.</summary>
    public Uri BaseAddress { get; }

    /// <summary>Absolute URL of the MCP endpoint.</summary>
    public Uri Endpoint { get; }

    /// <summary>Every route this host maps.</summary>
    public IEnumerable<RouteEndpoint> Routes =>
        ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>();

    /// <summary>
    /// Settings of a host published through a proxy: the MCP key, and gateway authentication on with no loopback
    /// trust, so a request passes authorization only with a gateway credential or through an exemption.
    /// </summary>
    public static Dictionary<string, string?> Settings(string mcpApiKey) => new()
    {
        [GatewayMcpEndpoint.ApiKeySetting] = mcpApiKey,
        ["Auth:Enabled"] = "true",
        ["Auth:TrustLoopbackForInternal"] = "false"
    };

    /// <summary>Reads the key from <paramref name="settings"/> as Program.cs does, then starts the host.</summary>
    /// <param name="accountMode">Run as this account worker: its middleware first, and its key a gateway credential.</param>
    /// <param name="mapRoutes">Maps other routes, which get the gateway's default authorization policy.</param>
    public static async Task<IsolatedMcpGateway> StartAsync(Dictionary<string, string?> settings, IPluginManager plugins,
        InstructionService instructions, CancellationToken ct, AccountMode? accountMode = null,
        Action<WebApplication>? mapRoutes = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "McpTest" });
        builder.Logging.ClearProviders();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var apiKey = GatewayMcpEndpoint.ReadApiKey(builder.Configuration)
            ?? throw new InvalidOperationException($"{GatewayMcpEndpoint.ApiKeySetting} is not set, so the MCP endpoint would be off.");
        builder.Services.AddGatewayMcp();
        builder.Services.AddGatewayAuth(builder.Configuration, accountMode);
        builder.Services.AddRouting();
        builder.Services.AddSingleton(plugins);
        builder.Services.AddSingleton(instructions);

        var app = builder.Build();
        try
        {
            accountMode?.Use(app);
            app.MapGatewayMcp(apiKey);
            app.UseAuthentication();
            app.UseAuthorization();
            mapRoutes?.Invoke(app);
            await app.StartAsync(ct);
            return new IsolatedMcpGateway(app);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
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
