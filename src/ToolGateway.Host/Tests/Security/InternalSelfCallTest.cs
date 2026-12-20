using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Boots an isolated gateway with <c>Auth:TrustLoopbackForInternal=false</c> next to a second local service, and checks
/// that only the <see cref="GatewayHttpClients.Self"/> client carries the gateway's internal credential, and only to the
/// gateway's own address and port: the default factory client, another named client, and a plain
/// <see cref="HttpClient"/> never carry it, even to the gateway itself, and the self client never sends it to the
/// other service and follows no redirect. A request carrying a backend's own Authorization (the API Tester's custom
/// header) is authenticated with X-API-Key instead, and a gateway credential the caller set is never replaced.
/// </summary>
public sealed class InternalSelfCallTest : IPluginTest<ProxyGatewayMarker>
{
    // A credential for a proxied backend (user "upstream"), never read by the gateway.
    private const string BackendBasic = "Basic dXBzdHJlYW06c2VjcmV0";

    public string TestName => "auth-internal-self-call";
    public string Description => "Only the gateway's self client carries the internal credential, and only to the gateway's own address and port";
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
            other = await TestWebApps.StartAsync(new Dictionary<string, string?>(), withGatewayAuth: false,
                app => app.MapCredentialEcho("/echo"), ct);
            var otherAddress = TestWebApps.Address(other);

            gateway = await TestWebApps.StartAsync(new Dictionary<string, string?>
            {
                ["Auth:Enabled"] = "true",
                ["Auth:TrustLoopbackForInternal"] = "false"
            }, withGatewayAuth: true, app =>
            {
                app.MapGet("/internal", (HttpContext context) => context.User.Identity?.Name ?? string.Empty); // fallback policy
                app.MapCredentialEcho("/echo");
                app.MapGet("/to-other", () => Results.Redirect($"{otherAddress}/echo")).AllowAnonymous();
            }, ct);
            var gatewayAddress = TestWebApps.Address(gateway);
            var factory = gateway.Services.GetRequiredService<IHttpClientFactory>();

            // 1. No other client carries the credential, even to the gateway's own address and port.
            foreach (var (label, client) in new[]
                     {
                         ("the default factory client", factory.CreateClient()),
                         ("the 'ToolGateway' named client", factory.CreateClient("ToolGateway")),
                         ("a plain HttpClient", new HttpClient())
                     })
            {
                using (client)
                {
                    client.Timeout = TimeSpan.FromSeconds(10);
                    using var response = await client.GetAsync($"{gatewayAddress}/internal", ct);
                    Check(response.StatusCode == HttpStatusCode.Unauthorized,
                        $"A call to /internal through {label} returned {(int)response.StatusCode}, expected 401 with loopback trust off");
                    var echo = await client.GetFromJsonAsync<CredentialEcho>($"{gatewayAddress}/echo", ct);
                    Check(echo is { Authorization: false, ApiKey: false }, $"{label} sent a credential to the gateway's own address ({echo})");
                }
            }

            // 2. The self client carries it to the gateway's own address: with an absolute URL, as the dashboard pages
            //    build it, and relative to the client's base address, as the plugin self-tests send it.
            using var self = factory.CreateClient(GatewayHttpClients.Self);
            self.Timeout = TimeSpan.FromSeconds(10);
            Check(self.BaseAddress is not null && self.BaseAddress.GetLeftPart(UriPartial.Authority) == gatewayAddress,
                $"The self client's base address was '{self.BaseAddress}', expected {gatewayAddress}");
            foreach (var target in new[] { $"{gatewayAddress}/internal", "/internal" })
            {
                using var response = await self.GetAsync(target, ct);
                var principal = await response.Content.ReadAsStringAsync(ct);
                Check(response.StatusCode == HttpStatusCode.OK && principal == GatewayInternalCredential.PrincipalName,
                    $"A self-call to {target} through the self client returned {(int)response.StatusCode} as '{principal}', " +
                    $"expected 200 as {GatewayInternalCredential.PrincipalName}");
            }

            var own = await self.GetFromJsonAsync<CredentialEcho>($"{gatewayAddress}/echo", ct);
            Check(own is { Authorization: true, ApiKey: false }, $"The self client did not send the credential to the gateway's own address ({own})");

            // 3. ...and only there: never to another port, and the self client follows no redirect at all, so nothing is
            //    sent on to the redirect's target, with or without a backend Authorization header.
            var direct = await self.GetFromJsonAsync<CredentialEcho>($"{otherAddress}/echo", ct);
            Check(direct is { Authorization: false, ApiKey: false }, $"The self client sent a credential to another local port ({direct})");
            foreach (var backendAuthorization in new[] { null, BackendBasic })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/to-other");
                if (backendAuthorization is not null)
                    request.Headers.TryAddWithoutValidation("Authorization", backendAuthorization);
                using var redirected = await self.SendAsync(request, ct);
                Check(redirected.StatusCode == HttpStatusCode.Redirect && redirected.Headers.Location?.ToString() == $"{otherAddress}/echo",
                    $"The self client followed a redirect from the gateway or did not return it ({(int)redirected.StatusCode}, " +
                    $"{(backendAuthorization is null ? "no" : "a backend")} Authorization)");
            }

            // 4. With a backend's own Authorization (the API Tester's custom header), the gateway hop is authenticated
            //    with X-API-Key instead, and the backend header stays as it is.
            using (var request = new HttpRequestMessage(HttpMethod.Get, "/internal"))
            {
                request.Headers.TryAddWithoutValidation("Authorization", BackendBasic);
                using var response = await self.SendAsync(request, ct);
                var principal = await response.Content.ReadAsStringAsync(ct);
                Check(response.StatusCode == HttpStatusCode.OK && principal == GatewayInternalCredential.PrincipalName,
                    $"A self-call carrying a backend's Basic credential returned {(int)response.StatusCode} as '{principal}', " +
                    $"expected 200 as {GatewayInternalCredential.PrincipalName} with loopback trust off");
            }

            using (var request = new HttpRequestMessage(HttpMethod.Get, "/echo"))
            {
                request.Headers.TryAddWithoutValidation("Authorization", BackendBasic);
                using var response = await self.SendAsync(request, ct);
                var echo = await response.Content.ReadFromJsonAsync<CredentialEcho>(ct);
                Check(echo is { Authorization: true, ApiKey: true },
                    $"A self-call carrying a backend's Basic credential did not keep it and add X-API-Key ({echo})");
            }

            // 5. A gateway credential the caller set is never replaced: an unknown key, in X-API-Key or as a bearer
            //    gateway key, is still rejected.
            foreach (var (header, value) in new[]
                     {
                         (ApiKeyAuthenticationHandler.HeaderName, ApiKeyHasher.GenerateKey()),
                         ("Authorization", $"Bearer {ApiKeyHasher.GenerateKey()}")
                     })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/internal");
                request.Headers.TryAddWithoutValidation(header, value);
                using var response = await self.SendAsync(request, ct);
                Check(response.StatusCode == HttpStatusCode.Unauthorized,
                    $"A self-call with the caller's own unknown gateway credential in {header} returned {(int)response.StatusCode}, expected 401");
            }

            // Which Authorization values count as a gateway credential, so the self client leaves them alone.
            var apiKeysOnly = new GatewayCredentialFilter(jwtEnabled: false);
            var withJwt = new GatewayCredentialFilter(jwtEnabled: true);
            Check(apiKeysOnly.IsGatewayAuthorization($"Bearer {ApiKeyHasher.GenerateKey()}") && withJwt.IsGatewayAuthorization($"Bearer {ApiKeyHasher.GenerateKey()}"),
                "A bearer gateway key was not treated as a gateway credential");
            Check(!apiKeysOnly.IsGatewayAuthorization("Bearer upstream-token") && withJwt.IsGatewayAuthorization("Bearer upstream-token"),
                "A bearer token was not judged by whether JWT is enabled");
            Check(!apiKeysOnly.IsGatewayAuthorization(BackendBasic) && !withJwt.IsGatewayAuthorization(BackendBasic) && !withJwt.IsGatewayAuthorization(null),
                "A Basic or missing Authorization was treated as a gateway credential");

            // 6. Which targets count as this gateway, and the base address, for the addresses Kestrel reports.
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

            foreach (var (addresses, expected) in new (string[] Addresses, string? Expected)[]
                     {
                         (ipv4, $"http://127.0.0.1:{port}/"),
                         ([$"http://localhost:{port}"], $"http://localhost:{port}/"),
                         ([$"http://[::]:{port}"], $"http://127.0.0.1:{port}/"),
                         ([$"http://0.0.0.0:{port}"], $"http://127.0.0.1:{port}/"),
                         ([$"http://192.168.1.20:{port}", $"http://127.0.0.1:{port}"], $"http://127.0.0.1:{port}/"),
                         ([$"http://192.168.1.20:{port}"], null),
                         (["http://127.0.0.1:0"], null),
                         ([], null),
                         // HTTPS on a wildcard address comes last: an HTTP loopback or HTTP wildcard listener is
                         // preferred even when listed later, and an explicitly bound loopback listener is preferred to
                         // a wildcard one, HTTP before HTTPS.
                         ([$"https://[::]:{port}", $"http://127.0.0.1:{port + 1}"], $"http://127.0.0.1:{port + 1}/"),
                         ([$"https://[::]:{port}", $"http://[::]:{port + 1}"], $"http://127.0.0.1:{port + 1}/"),
                         ([$"http://[::]:{port}", $"https://localhost:{port + 1}"], $"https://localhost:{port + 1}/"),
                         ([$"https://localhost:{port}", $"http://127.0.0.1:{port + 1}"], $"http://127.0.0.1:{port + 1}/"),
                         // Alone, an HTTPS wildcard listener is reached as localhost, the name development certificates cover.
                         ([$"https://[::]:{port}"], $"https://localhost:{port}/"),
                         ([$"https://0.0.0.0:{port}"], $"https://localhost:{port}/")
                     })
            {
                var actual = GatewaySelfCallHandler.LoopbackBaseAddress(addresses)?.ToString();
                Check(actual == expected,
                    $"LoopbackBaseAddress([{string.Join(", ", addresses)}]) was '{actual}', expected '{expected}'");
            }

            // 7. A configured Auth:SelfCallBaseAddress replaces the automatic choice: here the localhost name for the
            //    gateway's 127.0.0.1 listener. The self client takes it from the current options and still
            //    authenticates there.
            ((IConfigurationBuilder)gateway.Configuration).AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:SelfCallBaseAddress"] = $"http://localhost:{port}"
            });
            using (var configured = factory.CreateClient(GatewayHttpClients.Self))
            {
                configured.Timeout = TimeSpan.FromSeconds(10);
                Check(configured.BaseAddress?.ToString() == $"http://localhost:{port}/",
                    $"The self client's base address was '{configured.BaseAddress}' with Auth:SelfCallBaseAddress set, expected http://localhost:{port}/");
                using var response = await configured.GetAsync("/internal", ct);
                var principal = await response.Content.ReadAsStringAsync(ct);
                Check(response.StatusCode == HttpStatusCode.OK && principal == GatewayInternalCredential.PrincipalName,
                    $"A self-call through the configured base address returned {(int)response.StatusCode} as '{principal}', expected 200 as {GatewayInternalCredential.PrincipalName}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Internal self-call test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            await TestWebApps.StopAsync(gateway, other);
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Only the self client carries the internal credential, and only to the gateway's own address" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }
}
