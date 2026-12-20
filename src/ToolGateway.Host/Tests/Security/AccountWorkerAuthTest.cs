using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Account mode and gateway authentication together. The account portal sends an account worker's key as
/// <c>Authorization: Bearer</c> on every request: it must pass both the worker's own middleware
/// (<see cref="AccountMode.Use"/>) and gateway authentication, gateway authentication must still refuse every other
/// caller on its own (a worker trusts no loopback caller), and outside account mode the key must be no credential at all.
/// Isolated apps on random loopback ports; the running gateway is not changed.
/// </summary>
public sealed class AccountWorkerAuthTest : IPluginTest<ProxyGatewayMarker>
{
    // The Auth settings of every account worker: AccountMode.Configure replaces all inherited configuration.
    private static readonly Dictionary<string, string?> WorkerAuthSettings = new()
    {
        ["Auth:Enabled"] = "true",
        ["Auth:TrustLoopbackForInternal"] = "false"
    };

    public string TestName => "auth-account-worker";
    public string Description => "An account worker's key passes the worker's middleware and gateway authentication, which refuses other callers on its own; outside account mode the key is no credential";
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

        // Keys shaped like the portal's: RFC 6750 bearer tokens that do not start with tgk_. The first also uses the
        // other bearer token characters.
        var key = "worker-" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)) + "+/~.==";
        var otherKey = "worker-" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var accountId = Guid.NewGuid().ToString();
        // The directory is only a name here: nothing in this test creates or opens it.
        var account = new AccountMode(accountId, Path.Combine(Path.GetTempPath(), accountId), key);

        // Scheme selection and the proxy's credential filter treat the worker key as a gateway credential.
        var incoming = new DefaultHttpContext().Request;
        incoming.Headers.Authorization = $"Bearer {key}";
        Check(GatewayAuthExtensions.SelectScheme(incoming, jwtEnabled: true, account) == ApiKeyAuthenticationHandler.SchemeName,
            "With JWT configured, the worker key was not routed to the API key scheme");
        Check(GatewayAuthExtensions.SelectScheme(incoming, jwtEnabled: true) == "Bearer",
            "Outside account mode the worker key was not routed to JWT validation like any other bearer token");
        var accountFilter = new GatewayCredentialFilter(jwtEnabled: false, account);
        Check(accountFilter.IsGatewayAuthorization($"Bearer {key}") && accountFilter.PresentsGatewayCredential(incoming),
            "The credential filter did not treat the worker key as a gateway credential");
        Check(!accountFilter.IsGatewayAuthorization($"Bearer {otherKey}") &&
              !new GatewayCredentialFilter(jwtEnabled: false).IsGatewayAuthorization($"Bearer {key}"),
            "The credential filter treated another key, or the worker key outside account mode, as a gateway credential");
        using (var outgoing = new HttpRequestMessage(HttpMethod.Get, "http://backend.test/"))
        {
            outgoing.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
            accountFilter.RemoveGatewayCredentials(incoming, outgoing);
            Check(!outgoing.Headers.NonValidated.Contains("Authorization"), "The proxy would forward the worker key to a backend");
        }

        WebApplication? worker = null, gatewayOnly = null, normal = null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            // 1. A worker as Program.cs builds it: the worker's middleware first, then gateway authentication.
            worker = await TestWebApps.StartAsync(WorkerAuthSettings, withGatewayAuth: true, MapRoutes, ct,
                accountMode: account, accountMiddleware: true);
            var address = TestWebApps.Address(worker);

            var (status, body) = await SendAsync(http, HttpMethod.Get, address + "/api/account-context", $"Bearer {key}", ct);
            Check(status == HttpStatusCode.OK, $"GET /api/account-context with the worker key returned {(int)status}, expected 200");
            if (status == HttpStatusCode.OK)
            {
                using var json = JsonDocument.Parse(body);
                Check(json.RootElement.GetProperty("accountId").GetString() == accountId,
                    "GET /api/account-context returned another account id");
            }

            (status, _) = await SendAsync(http, HttpMethod.Get, address + "/api/settings", $"bEaReR {key}", ct);
            Check(status == HttpStatusCode.OK,
                $"GET /api/settings with the worker key under a mixed-case scheme returned {(int)status}, expected 200");
            (status, _) = await SendAsync(http, HttpMethod.Post, address + "/api/tests/run", $"Bearer {key}", ct);
            Check(status == HttpStatusCode.Forbidden,
                $"POST /api/tests/run with the worker key returned {(int)status}, expected 403 from the worker's route filter");
            (status, _) = await SendAsync(http, HttpMethod.Get, address + "/api/settings", null, ct);
            Check(status == HttpStatusCode.Unauthorized, $"GET /api/settings without a key returned {(int)status}, expected 401");
            (status, _) = await SendAsync(http, HttpMethod.Get, address + "/api/settings", $"Bearer {otherKey}", ct);
            Check(status == HttpStatusCode.Unauthorized, $"GET /api/settings with another key returned {(int)status}, expected 401");

            // 2. Gateway authentication alone, without the worker's middleware: it accepts the worker key as the account
            // portal's principal and refuses everything else, loopback callers included.
            gatewayOnly = await TestWebApps.StartAsync(WorkerAuthSettings, withGatewayAuth: true, MapRoutes, ct,
                accountMode: account);
            address = TestWebApps.Address(gatewayOnly);

            (status, body) = await SendAsync(http, HttpMethod.Get, address + "/api/caller", $"Bearer {key}", ct);
            Check(status == HttpStatusCode.OK && body == $"account:{accountId}",
                $"Gateway authentication did not accept the worker key as the account portal ({(int)status})");
            (status, _) = await SendAsync(http, HttpMethod.Get, address + "/api/settings", $"bEaReR {key}", ct);
            Check(status == HttpStatusCode.OK,
                $"Gateway authentication refused the worker key under a mixed-case scheme ({(int)status}), unlike the worker's middleware");
            (status, _) = await SendAsync(http, HttpMethod.Get, address + "/api/settings", null, ct);
            Check(status == HttpStatusCode.Unauthorized,
                $"Gateway authentication let a loopback caller without a key through ({(int)status}), expected 401");
            (status, _) = await SendAsync(http, HttpMethod.Get, address + "/api/settings", $"Bearer {otherKey}", ct);
            Check(status == HttpStatusCode.Unauthorized,
                $"Gateway authentication accepted another key ({(int)status}), expected 401");
            (status, _) = await SendAsync(http, HttpMethod.Get, address + "/api/settings", null, ct, apiKey: key);
            Check(status == HttpStatusCode.Unauthorized,
                $"Gateway authentication accepted the worker key in X-API-Key ({(int)status}); like the worker's middleware it takes it only as a bearer token");

            // 3. Outside account mode the same key is just an unknown bearer token.
            normal = await TestWebApps.StartAsync(WorkerAuthSettings, withGatewayAuth: true, MapRoutes, ct);
            (status, _) = await SendAsync(http, HttpMethod.Get, TestWebApps.Address(normal) + "/api/settings", $"Bearer {key}", ct);
            Check(status == HttpStatusCode.Unauthorized,
                $"Outside account mode the worker key was accepted ({(int)status}), expected 401");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Account worker authentication test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            await TestWebApps.StopAsync(worker, gatewayOnly, normal);
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "The worker key passes the worker's middleware and gateway authentication, and only in account mode" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    // Stand-ins behind the internal policy, like every /api route: an account route, a host route the worker's route
    // filter refuses, and one that reports the caller's identifier.
    private static void MapRoutes(WebApplication app)
    {
        app.MapGet("/api/settings", () => Results.Ok(Array.Empty<object>()));
        app.MapPost("/api/tests/run", () => Results.Ok());
        app.MapGet("/api/caller", (HttpContext context) => context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "");
    }

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient http, HttpMethod method, string url,
        string? authorization, CancellationToken ct, string? apiKey = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (authorization is not null)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (apiKey is not null)
            request.Headers.TryAddWithoutValidation(ApiKeyAuthenticationHandler.HeaderName, apiKey);
        using var response = await http.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }
}
