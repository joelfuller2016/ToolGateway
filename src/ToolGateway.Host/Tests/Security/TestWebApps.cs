using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>Small in-process web apps on random loopback ports, for the tests of the gateway's own calls.</summary>
internal static class TestWebApps
{
    /// <summary>Starts an app with only in-memory configuration, with or without gateway authentication.</summary>
    /// <param name="accountMode">An account worker whose key gateway authentication accepts, as in account mode.</param>
    /// <param name="accountMiddleware">Also run that worker's own middleware, first, as Program.cs does.</param>
    public static async Task<WebApplication> StartAsync(Dictionary<string, string?> settings, bool withGatewayAuth,
        Action<WebApplication> map, CancellationToken ct, Action<IServiceCollection>? configureServices = null,
        AccountMode? accountMode = null, bool accountMiddleware = false)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "SelfCallTest" });
        builder.Logging.ClearProviders();

        // Isolate from the host machine: inherited Auth values must not change what a test exercises.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        if (withGatewayAuth)
            builder.Services.AddGatewayAuth(builder.Configuration, accountMode);
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        try
        {
            if (accountMiddleware)
                accountMode?.Use(app);

            if (withGatewayAuth)
            {
                app.UseAuthentication();
                app.UseAuthorization();
            }

            map(app);
            await app.StartAsync(ct);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    /// <summary>The address <paramref name="app"/> listens on, without a trailing slash.</summary>
    public static string Address(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');

    /// <summary>
    /// The running gateway's own loopback address, from the addresses its server is actually bound to (the base
    /// address of the self client), for requests that must not go through the self client.
    /// </summary>
    public static Uri GatewayAddress(IServer server) =>
        GatewaySelfCallHandler.LoopbackBaseAddress(GatewaySelfCallHandler.ListeningAddresses(server))
        ?? throw new InvalidOperationException("The gateway is not listening on a loopback or wildcard address.");

    /// <summary>Maps an anonymous GET endpoint that reports which credential headers reached it, never their values.</summary>
    public static void MapCredentialEcho(this WebApplication app, string path) =>
        app.MapGet(path, (HttpRequest request) => new CredentialEcho(
            request.Headers.ContainsKey("Authorization"),
            request.Headers.ContainsKey(ApiKeyAuthenticationHandler.HeaderName))).AllowAnonymous();

    /// <summary>Stops and disposes the apps that were started.</summary>
    public static async Task StopAsync(params WebApplication?[] apps)
    {
        foreach (var app in apps)
        {
            if (app is null)
                continue;
            await app.StopAsync(CancellationToken.None);
            await app.DisposeAsync();
        }
    }
}

/// <summary>Which credential headers a request carried.</summary>
internal sealed record CredentialEcho(bool Authorization, bool ApiKey);
