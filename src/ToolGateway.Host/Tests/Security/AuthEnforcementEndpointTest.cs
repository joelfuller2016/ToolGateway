using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Calls the running gateway over HTTP to confirm authentication is enforced end to end:
/// liveness stays anonymous, internal APIs admit direct local callers, and proxied or
/// invalid-credential requests are rejected.
/// </summary>
public sealed class AuthEnforcementEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IServer _server;
    private readonly IOptionsMonitor<GatewayAuthOptions> _authOptions;

    // IOptionsMonitor, like the authorization handlers: IOptions would keep the value from the first run after a reload.
    public AuthEnforcementEndpointTest(IServer server, IOptionsMonitor<GatewayAuthOptions> authOptions)
    {
        _server = server;
        _authOptions = authOptions;
    }

    public string TestName => "auth-enforcement-endpoints";
    public string Description => "Verifies anonymous liveness, local access to /api, and 401s for forwarded or invalid-key requests";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var options = _authOptions.CurrentValue;

        // A plain client, never the self client: these checks must be anonymous. It targets the address the server
        // is actually bound to.
        using var client = new HttpClient { BaseAddress = TestWebApps.GatewayAddress(_server), Timeout = TimeSpan.FromSeconds(10) };

        async Task<HttpStatusCode> GetAsync(string path, params (string Name, string Value)[] headers)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            foreach (var (name, value) in headers)
                request.Headers.TryAddWithoutValidation(name, value);
            using var response = await client.SendAsync(request, ct);
            return response.StatusCode;
        }

        try
        {
            var live = await GetAsync("/health/live", ("X-Forwarded-For", "203.0.113.7"));
            if (live != HttpStatusCode.OK)
                errors.Add($"/health/live with a forwarded header returned {(int)live} (expected 200, anonymous)");

            if (!options.Enabled)
            {
                sw.Stop();
                return new TestResult(errors.Count == 0, TestName, PluginName, Category,
                    "Auth:Enabled is false — only anonymous liveness was verified", sw.Elapsed,
                    errors.Count == 0 ? null : string.Join("\n", errors));
            }

            var local = await GetAsync("/api/plugins");
            var expectedLocal = options.TrustLoopbackForInternal ? HttpStatusCode.OK : HttpStatusCode.Unauthorized;
            if (local != expectedLocal)
                errors.Add($"Direct local GET /api/plugins returned {(int)local} (expected {(int)expectedLocal})");

            var forwarded = await GetAsync("/api/plugins", ("X-Forwarded-For", "203.0.113.7"));
            if (forwarded != HttpStatusCode.Unauthorized)
                errors.Add($"Forwarded GET /api/plugins returned {(int)forwarded} (expected 401)");

            var invalidKey = await GetAsync("/api/plugins", (ApiKeyAuthenticationHandler.HeaderName, ApiKeyHasher.GenerateKey()));
            if (invalidKey != HttpStatusCode.Unauthorized)
                errors.Add($"GET /api/plugins with an unknown API key returned {(int)invalidKey} (expected 401)");

            var forwardedProxy = await GetAsync("/proxy/zerorouter/health", ("X-Forwarded-For", "203.0.113.7"));
            if (forwardedProxy != HttpStatusCode.Unauthorized)
                errors.Add($"Forwarded GET /proxy/zerorouter/health returned {(int)forwardedProxy} (expected 401)");

            // The dashboard still renders and its Blazor connection still negotiates for a direct local caller: server
            // rendering sets the request's user on the gateway's authentication state provider.
            using (var dashboard = await client.GetAsync("/", ct))
            {
                var page = await dashboard.Content.ReadAsStringAsync(ct);
                if (dashboard.StatusCode != expectedLocal || (expectedLocal == HttpStatusCode.OK && !page.Contains("_framework/blazor.web.js", StringComparison.Ordinal)))
                    errors.Add($"Direct local GET / returned {(int)dashboard.StatusCode} (expected {(int)expectedLocal} with the rendered dashboard)");
            }

            using (var negotiate = await client.PostAsync("/_blazor/negotiate?negotiateVersion=1", null, ct))
            {
                if (negotiate.StatusCode != expectedLocal)
                    errors.Add($"Direct local POST /_blazor/negotiate returned {(int)negotiate.StatusCode} (expected {(int)expectedLocal})");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Request failed: {ex.Message}");
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Authentication is enforced on internal surfaces" : $"{errors.Count} enforcement check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }
}
