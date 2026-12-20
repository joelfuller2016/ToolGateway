using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Sends direct local requests through the running gateway's <c>/proxy</c> route, as local tools and the API Tester
/// do, to a temporary API that points at an echo service. An <c>Authorization</c> header meant for the backend (Basic,
/// or a bearer token the gateway does not read) is not a gateway credential, so with loopback trust on the request is
/// allowed and the header reaches the backend. A gateway credential attempt (an unknown <c>X-API-Key</c> or bearer
/// gateway key) is judged on its own and refused. The self client reaches the backend without any credential.
/// </summary>
public sealed class ProxyLocalRequestsTest : IPluginTest<ProxyGatewayMarker>
{
    // A credential for the backend (user "upstream"), never read by the gateway.
    private const string BackendBasic = "Basic dXBzdHJlYW06c2VjcmV0";

    private readonly IServer _server;
    private readonly IOptionsMonitor<GatewayAuthOptions> _authOptions;
    private readonly GatewayCredentialFilter _credentials;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ProxyApiRegistry _registry;

    public ProxyLocalRequestsTest(
        IServer server,
        IOptionsMonitor<GatewayAuthOptions> authOptions,
        GatewayCredentialFilter credentials,
        IHttpClientFactory httpClientFactory,
        ProxyApiRegistry registry)
    {
        _server = server;
        _authOptions = authOptions;
        _credentials = credentials;
        _httpClientFactory = httpClientFactory;
        _registry = registry;
    }

    public string TestName => "auth-proxy-local-requests";
    public string Description => "Local /proxy requests keep backend Authorization headers, refuse unknown gateway credentials, and the self client reaches the backend without one";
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

        var options = _authOptions.CurrentValue;
        WebApplication? backend = null;
        string? apiName = null;
        try
        {
            backend = await TestWebApps.StartAsync(new Dictionary<string, string?>(), withGatewayAuth: false,
                app => app.MapCredentialEcho("/echo"), ct);
            apiName = $"__local-proxy-{Guid.NewGuid():N}__";
            await _registry.AddOrUpdateAsync(new ProxyApiConfig
            {
                Name = apiName,
                BaseUrl = TestWebApps.Address(backend),
                Description = "Temporary API for the local proxy request test",
                Enabled = true,
                TimeoutSeconds = 5
            });
            var path = $"/proxy/{apiName}/echo";

            using var plain = new HttpClient { BaseAddress = TestWebApps.GatewayAddress(_server), Timeout = TimeSpan.FromSeconds(10) };

            async Task<(HttpStatusCode Status, CredentialEcho? Echo)> SendAsync(HttpClient client, params (string Name, string Value)[] headers)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                foreach (var (name, value) in headers)
                    request.Headers.TryAddWithoutValidation(name, value);
                using var response = await client.SendAsync(request, ct);
                var echo = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<CredentialEcho>(ct) : null;
                return (response.StatusCode, echo);
            }

            // 1. A backend's own Authorization is not a gateway credential. With loopback trust on (or auth off) the
            //    direct local request is allowed and the header is forwarded; with trust off it has no credential.
            //    With JWT enabled a bearer token is a gateway credential, so only the Basic case applies then.
            var backendCredentials = new List<(string Label, string Value)> { ("Basic", BackendBasic) };
            if (!_credentials.JwtEnabled)
                backendCredentials.Add(("opaque bearer", "Bearer upstream-token"));
            var openToLocal = !options.Enabled || options.TrustLoopbackForInternal;
            foreach (var (label, value) in backendCredentials)
            {
                var (status, echo) = await SendAsync(plain, ("Authorization", value));
                if (openToLocal)
                {
                    Check(status == HttpStatusCode.OK && echo is { Authorization: true, ApiKey: false },
                        $"A direct local /proxy request with a backend {label} credential returned {(int)status} ({echo}); expected 200 with the header forwarded");
                }
                else
                {
                    Check(status == HttpStatusCode.Unauthorized,
                        $"A direct local /proxy request with only a backend {label} credential returned {(int)status}; expected 401 with loopback trust off");
                }
            }

            // 2. Gateway credential attempts are judged on their own, even from loopback.
            if (options.Enabled)
            {
                var (keyStatus, _) = await SendAsync(plain, (ApiKeyAuthenticationHandler.HeaderName, ApiKeyHasher.GenerateKey()));
                Check(keyStatus == HttpStatusCode.Unauthorized, $"A direct local /proxy request with an unknown X-API-Key returned {(int)keyStatus}, expected 401");
                var (bearerStatus, _) = await SendAsync(plain, ("Authorization", $"Bearer {ApiKeyHasher.GenerateKey()}"));
                Check(bearerStatus == HttpStatusCode.Unauthorized, $"A direct local /proxy request with an unknown bearer gateway key returned {(int)bearerStatus}, expected 401");
            }

            // 3. The self client, as the API Tester sends a request without its own Authorization, reaches the
            //    backend, which receives no credential.
            using var self = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
            self.Timeout = TimeSpan.FromSeconds(10);
            var (selfStatus, selfEcho) = await SendAsync(self);
            Check(selfStatus == HttpStatusCode.OK && selfEcho is { Authorization: false, ApiKey: false },
                $"The self client's /proxy request returned {(int)selfStatus} ({selfEcho}); expected 200 with no credential at the backend");

            // 4. The API Tester with a custom backend Authorization: the self client authenticates the gateway hop with
            //    X-API-Key, which the proxy strips, and the backend receives only its own header.
            var (testerStatus, testerEcho) = await SendAsync(self, ("Authorization", BackendBasic));
            Check(testerStatus == HttpStatusCode.OK && testerEcho is { Authorization: true, ApiKey: false },
                $"The self client's /proxy request with a backend Basic credential returned {(int)testerStatus} ({testerEcho}); " +
                "expected 200 with only the backend's Authorization at the backend");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Local proxy request test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (apiName is not null)
            {
                try { await _registry.RemoveAsync(apiName); } catch { /* best effort cleanup */ }
            }

            await TestWebApps.StopAsync(backend);
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Local /proxy requests keep backend credentials, refuse unknown gateway credentials, and self calls carry none upstream" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }
}
