using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Boots an isolated gateway with <c>Auth:TrustLoopbackForInternal=false</c> next to a second local service, and checks
/// that the gateway's own calls through <see cref="IHttpClientFactory"/> clients (as the dashboard pages make them)
/// authenticate with the per-process internal credential, while requests to the other service, directly or through a
/// redirect from the gateway, never carry a credential. Finally it calls the running gateway's <c>/proxy</c> route the
/// way the API Tester page does and checks that the backend receives no credential.
/// </summary>
public sealed class InternalSelfCallTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ProxyApiRegistry _registry;
    private readonly IConfiguration _configuration;

    public InternalSelfCallTest(IHttpClientFactory httpClientFactory, ProxyApiRegistry registry, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _registry = registry;
        _configuration = configuration;
    }

    public string TestName => "auth-internal-self-call";
    public string Description => "Authenticates the gateway's own HttpClientFactory calls with loopback trust off and never sends the internal credential to another host";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        WebApplication? other = null;
        WebApplication? gateway = null;
        try
        {
            // Another local service on its own port, reporting which credential headers reached it.
            other = await StartAsync(new Dictionary<string, string?>(), withGatewayAuth: false, app =>
                app.MapGet("/echo", (HttpRequest request) => new CredentialEcho(
                    request.Headers.ContainsKey("Authorization"),
                    request.Headers.ContainsKey(ApiKeyAuthenticationHandler.HeaderName))), ct);
            var otherAddress = Address(other);

            gateway = await StartAsync(new Dictionary<string, string?>
            {
                ["Auth:Enabled"] = "true",
                ["Auth:TrustLoopbackForInternal"] = "false"
            }, withGatewayAuth: true, app =>
            {
                app.MapGet("/internal", (HttpContext context) => context.User.Identity?.Name ?? string.Empty); // fallback policy
                app.MapGet("/to-other", () => Results.Redirect($"{otherAddress}/echo")).AllowAnonymous();
            }, ct);
            var gatewayAddress = Address(gateway);
            var factory = gateway.Services.GetRequiredService<IHttpClientFactory>();

            // Without the credential the internal surface is closed, because loopback trust is off.
            using (var plain = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            using (var response = await plain.GetAsync($"{gatewayAddress}/internal", ct))
            {
                Check(response.StatusCode == HttpStatusCode.Unauthorized,
                    $"A plain HttpClient call to /internal returned {(int)response.StatusCode}, expected 401 with loopback trust off");
            }

            // The default client, and a named client such as the plugins' "ToolGateway" client, authenticate as the
            // internal principal.
            foreach (var name in new[] { Options.DefaultName, "ToolGateway" })
            {
                using var client = factory.CreateClient(name);
                client.Timeout = TimeSpan.FromSeconds(10);
                using var response = await client.GetAsync($"{gatewayAddress}/internal", ct);
                var principal = await response.Content.ReadAsStringAsync(ct);
                Check(response.StatusCode == HttpStatusCode.OK && principal == GatewayInternalCredential.PrincipalName,
                    $"A self-call through the {(name.Length == 0 ? "default" : $"'{name}'")} client returned {(int)response.StatusCode} " +
                    $"as '{principal}', expected 200 as {GatewayInternalCredential.PrincipalName}");
            }

            using var selfClient = factory.CreateClient();
            selfClient.Timeout = TimeSpan.FromSeconds(10);

            // A credential the caller set is never replaced: an unknown key is still rejected.
            using (var request = new HttpRequestMessage(HttpMethod.Get, $"{gatewayAddress}/internal"))
            {
                request.Headers.TryAddWithoutValidation(ApiKeyAuthenticationHandler.HeaderName, ApiKeyHasher.GenerateKey());
                using var response = await selfClient.SendAsync(request, ct);
                Check(response.StatusCode == HttpStatusCode.Unauthorized,
                    $"A self-call with the caller's own unknown X-API-Key returned {(int)response.StatusCode}, expected 401");
            }

            // Another port never receives a credential, directly or through a redirect from the gateway.
            var direct = await selfClient.GetFromJsonAsync<CredentialEcho>($"{otherAddress}/echo", ct);
            Check(direct is { Authorization: false, ApiKey: false }, $"A request to another local port carried a credential ({direct})");
            using (var redirected = await selfClient.GetAsync($"{gatewayAddress}/to-other", ct))
            {
                var echo = redirected.IsSuccessStatusCode ? await redirected.Content.ReadFromJsonAsync<CredentialEcho>(ct) : null;
                Check(echo is { Authorization: false, ApiKey: false },
                    $"A redirect from the gateway to another port carried a credential or failed ({(int)redirected.StatusCode}, {echo})");
            }

            // Which targets count as this gateway, for the addresses Kestrel reports.
            var port = new Uri(gatewayAddress).Port;
            string[] ipv4 = [$"http://127.0.0.1:{port}"];
            foreach (var (target, addresses, expected) in new (string Target, string[] Addresses, bool Expected)[]
                     {
                         ($"http://127.0.0.1:{port}/api/plugins", ipv4, true),
                         ($"http://localhost:{port}/", ipv4, true),
                         ($"http://[::1]:{port}/", ipv4, false),
                         ($"http://127.0.0.1:{port + 1}/", ipv4, false),
                         ($"https://127.0.0.1:{port}/", ipv4, false),
                         ($"http://gateway.example.com:{port}/", ipv4, false),
                         ($"http://192.168.1.20:{port}/", ipv4, false),
                         ($"http://127.0.0.1:{port}/", [$"http://192.168.1.20:{port}"], false),
                         ($"http://[::1]:{port}/", [$"http://localhost:{port}"], true),
                         ($"http://127.0.0.1:{port}/", [$"http://[::]:{port}"], true),
                         ($"http://[::1]:{port}/", [$"http://[::]:{port}"], true),
                         ($"http://127.0.0.1:{port}/", [$"http://0.0.0.0:{port}"], true),
                         ($"http://[::1]:{port}/", [$"http://0.0.0.0:{port}"], false)
                     })
            {
                Check(GatewaySelfCallHandler.IsSelfTarget(new Uri(target), addresses) == expected,
                    $"IsSelfTarget({target}, [{string.Join(", ", addresses)}]) was {!expected}, expected {expected}");
            }

            Check(!GatewaySelfCallHandler.IsSelfTarget(null, ipv4), "A request without a URI was treated as a self-call");
            Check(!GatewaySelfCallHandler.IsSelfTarget(new Uri("/api/plugins", UriKind.Relative), ipv4), "A relative URI was treated as a self-call");

            // The running gateway: a self-call to /proxy/{api}, as the API Tester page sends it, reaches the backend
            // without the internal credential.
            var runningGateway = (_configuration["urls"] ?? "http://localhost:5234").Split(';').First().Trim().TrimEnd('/');
            var apiName = $"__self-call-{Guid.NewGuid():N}__";
            await _registry.AddOrUpdateAsync(new ProxyApiConfig
            {
                Name = apiName,
                BaseUrl = otherAddress,
                Description = "Temporary API for the internal self-call test",
                Enabled = true,
                TimeoutSeconds = 5
            });
            try
            {
                using var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                using var response = await client.GetAsync($"{runningGateway}/proxy/{apiName}/echo", ct);
                var echo = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<CredentialEcho>(ct) : null;
                Check(echo is { Authorization: false, ApiKey: false },
                    $"A self-call through the running gateway's /proxy route reached the backend with a credential or failed ({(int)response.StatusCode}, {echo})");
            }
            finally
            {
                try { await _registry.RemoveAsync(apiName); } catch { /* best effort cleanup */ }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Internal self-call test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            foreach (var app in new[] { gateway, other })
            {
                if (app is null)
                    continue;
                await app.StopAsync(CancellationToken.None);
                await app.DisposeAsync();
            }
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The gateway's own calls authenticate with loopback trust off, and no other host receives the credential" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static string Address(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');

    /// <summary>Starts an app on a random loopback port with only in-memory configuration.</summary>
    private static async Task<WebApplication> StartAsync(Dictionary<string, string?> settings, bool withGatewayAuth,
        Action<WebApplication> map, CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "InternalSelfCallTest" });
        builder.Logging.ClearProviders();

        // Isolate from the host machine: inherited Auth values must not change what this test exercises.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        if (withGatewayAuth)
            builder.Services.AddGatewayAuth(builder.Configuration);

        var app = builder.Build();
        try
        {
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

    private sealed record CredentialEcho(bool Authorization, bool ApiKey);
}
