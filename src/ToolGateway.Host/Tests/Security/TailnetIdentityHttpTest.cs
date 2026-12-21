using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Boots isolated Kestrel apps on random loopback ports with <see cref="GatewayAuthExtensions.AddGatewayAuth"/> and
/// sends requests shaped like Tailscale Serve's (a loopback peer, the browser's Host, and the identity and forwarding
/// headers Serve adds) through the complete authentication and authorization pipeline. A listed login at the configured
/// Host gets the dashboard and an admin API route as a gateway.admin principal named by the login; a request that differs
/// in one respect (the login, the Host, a Cloudflare header, the peer, a gateway credential, the setting, or a browser's
/// mark that a request comes from another site: any POST, PUT, PATCH or DELETE, and a GET or HEAD that is not a
/// top-level navigation) does not.
/// </summary>
public sealed class TailnetIdentityHttpTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-tailnet-identity-http";
    public string Description => "Signs in listed tailnet users from Tailscale Serve's identity header over HTTP, only at the Serve Host from loopback, without Cloudflare headers or a gateway credential, and not for a request another site makes in the background";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    private const string ServeHost = "gateway.example-tailnet.ts.net:8449";
    private const string Alice = "alice@example.com";
    private const string JwtIssuer = "https://idp.tailnet.test/";

    // Routes of the isolated app. "/" stands in for the dashboard and "/api/plugins" for an admin API route, ActionRoute
    // (every method) for an admin route that changes something, and NegotiateRoute for the dashboard's Blazor connection:
    // like them, they carry no authorization metadata, so the gateway's internal fallback policy applies.
    private static readonly string[] AdminRoutes = ["/", "/api/plugins"];
    private const string ActionRoute = "/api/tests/run";
    private const string NegotiateRoute = "/_blazor/negotiate";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();
        var adminKey = ApiKeyHasher.GenerateKey();
        var chatKey = ApiKeyHasher.GenerateKey();

        // As shipped, with loopback trust on: a request through Serve is never a direct local caller.
        Dictionary<string, string?> Settings(bool tailnet)
        {
            var settings = new Dictionary<string, string?>
            {
                ["Auth:Enabled"] = "true",
                ["Auth:TrustLoopbackForInternal"] = "true",
                ["Auth:ApiKeys:0:Name"] = "tailnet-test-admin",
                ["Auth:ApiKeys:0:KeyHash"] = ApiKeyHasher.Hash(adminKey),
                ["Auth:ApiKeys:0:Scopes:0"] = GatewayScopes.Admin,
                ["Auth:ApiKeys:1:Name"] = "tailnet-test-chat",
                ["Auth:ApiKeys:1:KeyHash"] = ApiKeyHasher.Hash(chatKey),
                ["Auth:ApiKeys:1:Scopes:0"] = GatewayScopes.Chat
            };
            if (tailnet)
            {
                settings["Auth:Tailnet:AllowedLogins:0"] = Alice;
                settings["Auth:Tailnet:AllowedLogins:1"] = "bob@example.com";
                settings["Auth:Tailnet:Hosts:0"] = ServeHost;
            }

            return settings;
        }

        async Task Expect(IsolatedApp app, string label, string path, string? host, (string Name, string Value)[] headers, HttpStatusCode expected,
            HttpMethod? method = null)
        {
            var (status, _) = await app.SendAsync(path, host, headers, ct, method);
            if (status != expected)
                errors.Add($"{label}: {method ?? HttpMethod.Get} {path} got {(int)status}, expected {(int)expected}");
        }

        async Task<Whoami?> WhoamiAsync(IsolatedApp app, string label, (string Name, string Value)[] headers)
        {
            var (status, body) = await app.SendAsync("/whoami", ServeHost, headers, ct);
            if (status != HttpStatusCode.OK)
            {
                errors.Add($"{label}: /whoami got {(int)status}, expected 200");
                return null;
            }

            return JsonSerializer.Deserialize<Whoami>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        try
        {
            await using (var on = await IsolatedApp.StartAsync(Settings(tailnet: true), ct))
            {
                // A listed login at the Serve Host, from loopback: the dashboard and an admin API route.
                foreach (var route in AdminRoutes)
                    await Expect(on, "listed login through Serve", route, ServeHost, Serve(Alice), HttpStatusCode.OK);
                await Expect(on, "second listed login", "/api/plugins", ServeHost, Serve("bob@example.com"), HttpStatusCode.OK);
                await Expect(on, "login and Host in other letter case", "/api/plugins", ServeHost.ToUpperInvariant(), Serve("ALICE@Example.COM"), HttpStatusCode.OK);

                // The principal: named by the login, signed in by the tailnet method, with the admin scope.
                if (await WhoamiAsync(on, "listed login through Serve", Serve(Alice)) is { } user)
                {
                    if (user.Name != Alice || user.Method != "tailnet" || user.Id != $"tailnet:{Alice}" || !user.Admin)
                        errors.Add($"Tailnet principal was name '{user.Name}', method '{user.Method}', id '{user.Id}', admin {user.Admin}; expected '{Alice}', 'tailnet', 'tailnet:{Alice}', True");
                }

                // Each of these differs from an admitted request above in one respect only.
                foreach (var route in AdminRoutes)
                {
                    await Expect(on, "unlisted login", route, ServeHost, Serve("mallory@example.com"), HttpStatusCode.Unauthorized);
                    await Expect(on, "no login (a tagged device or a Funnel request)", route, ServeHost, Serve(null), HttpStatusCode.Unauthorized);
                    await Expect(on, "Host without the port", route, "gateway.example-tailnet.ts.net", Serve(Alice), HttpStatusCode.Unauthorized);
                    await Expect(on, "Host with another port", route, "gateway.example-tailnet.ts.net:8443", Serve(Alice), HttpStatusCode.Unauthorized);
                    await Expect(on, "another name, such as a Cloudflare hostname", route, "gateway.example.com", Serve(Alice), HttpStatusCode.Unauthorized);
                    await Expect(on, "a loopback Host", route, $"localhost:{on.Port}", Serve(Alice), HttpStatusCode.Unauthorized);
                    foreach (var cloudflare in new[] { ("Cf-Connecting-IP", "203.0.113.7"), ("Cf-Ray", "8f0c1d2e3a4b5c6d-IAD"), ("Cf-Access-Jwt-Assertion", "eyJhbGciOiJSUzI1NiJ9.e30.sig") })
                        await Expect(on, $"Cloudflare header {cloudflare.Item1}", route, ServeHost, Serve(Alice, cloudflare), HttpStatusCode.Unauthorized);

                    // A gateway credential is judged alone: an invalid one is not rescued, a scoped one is not upgraded.
                    await Expect(on, "an invalid X-API-Key", route, ServeHost, Serve(Alice, ("X-API-Key", ApiKeyHasher.GenerateKey())), HttpStatusCode.Unauthorized);
                    await Expect(on, "an invalid bearer gateway key", route, ServeHost, Serve(Alice, ("Authorization", $"Bearer {ApiKeyHasher.GenerateKey()}")), HttpStatusCode.Unauthorized);
                    await Expect(on, "an empty X-API-Key", route, ServeHost, Serve(Alice, ("X-API-Key", "")), HttpStatusCode.Unauthorized);
                    await Expect(on, "a chat-only key", route, ServeHost, Serve(Alice, ("X-API-Key", chatKey)), HttpStatusCode.Forbidden);
                }

                // A valid admin key wins over the tailnet identity.
                if (await WhoamiAsync(on, "admin key through Serve", Serve(Alice, ("X-API-Key", adminKey))) is { } keyUser &&
                    (keyUser.Name != "tailnet-test-admin" || keyUser.Method is not null))
                {
                    errors.Add($"An admin key through Serve was signed in as '{keyUser.Name}' by '{keyUser.Method}', not as the key");
                }

                // Requests without the identity header are untouched: a direct local caller keeps loopback trust.
                await Expect(on, "direct local caller", "/api/plugins", null, [], HttpStatusCode.OK);

                // A request that changes something must come from the gateway's own pages. The dashboard's requests are
                // same-origin, marked as a browser marks a fetch from the page: its Blazor negotiate POST, and any POST.
                (string Name, string Value)[] sameOrigin = [("Origin", $"https://{ServeHost}"), ("Sec-Fetch-Site", "same-origin"), ("Sec-Fetch-Mode", "cors"), ("Sec-Fetch-Dest", "empty")];
                await Expect(on, "same-origin POST", ActionRoute, ServeHost, Serve(Alice, sameOrigin), HttpStatusCode.OK, HttpMethod.Post);
                await Expect(on, "the dashboard's Blazor negotiate POST", $"{NegotiateRoute}?negotiateVersion=1", ServeHost, Serve(Alice, sameOrigin), HttpStatusCode.OK, HttpMethod.Post);
                await Expect(on, "same-origin POST, Origin in other letter case", ActionRoute, ServeHost, Serve(Alice, ("Origin", $"https://{ServeHost.ToUpperInvariant()}")), HttpStatusCode.OK, HttpMethod.Post);
                await Expect(on, "POST from a script or tool (no browser marks)", ActionRoute, ServeHost, Serve(Alice), HttpStatusCode.OK, HttpMethod.Post);

                // Each refusal carries one browser mark of a request from elsewhere; it is not signed in, so it gets 401.
                foreach (var (label, mark) in new[]
                         {
                             ("cross-site POST", ("Sec-Fetch-Site", "cross-site")),
                             ("same-site POST (another address under the tailnet's domain)", ("Sec-Fetch-Site", "same-site")),
                             ("POST with a foreign Origin", ("Origin", "https://attacker.example")),
                             ("POST with the Origin of another port on the same machine", ("Origin", "https://gateway.example-tailnet.ts.net:8443")),
                             ("POST with an http Origin", ("Origin", $"http://{ServeHost}")),
                             ("POST with Origin: null", ("Origin", "null"))
                         })
                {
                    await Expect(on, label, ActionRoute, ServeHost, Serve(Alice, mark), HttpStatusCode.Unauthorized, HttpMethod.Post);
                }

                await Expect(on, "cross-site negotiate POST", $"{NegotiateRoute}?negotiateVersion=1", ServeHost,
                    Serve(Alice, ("Origin", "https://attacker.example"), ("Sec-Fetch-Site", "cross-site")), HttpStatusCode.Unauthorized, HttpMethod.Post);

                // Every method that changes something is checked.
                (string Name, string Value)[] elsewhere = [("Origin", "https://attacker.example"), ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "cors"), ("Sec-Fetch-Dest", "empty")];
                foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
                    await Expect(on, "cross-site request that changes something", ActionRoute, ServeHost, Serve(Alice, elsewhere), HttpStatusCode.Unauthorized, method);

                // A GET or HEAD from another site is signed in only when the user opens a page: an image, script, frame or
                // fetch that a page elsewhere makes is not.
                foreach (var (label, marks) in new (string, (string Name, string Value)[])[]
                         {
                             ("cross-site no-cors fetch", [("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "no-cors"), ("Sec-Fetch-Dest", "empty")]),
                             ("cross-site cors fetch", elsewhere),
                             ("cross-site image", [("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "no-cors"), ("Sec-Fetch-Dest", "image")]),
                             ("cross-site script", [("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "no-cors"), ("Sec-Fetch-Dest", "script")]),
                             ("cross-site iframe", [("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Dest", "iframe")]),
                             ("same-site image (another app on the tailnet)", [("Sec-Fetch-Site", "same-site"), ("Sec-Fetch-Mode", "no-cors"), ("Sec-Fetch-Dest", "image")])
                         })
                {
                    foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
                        await Expect(on, label, ActionRoute, ServeHost, Serve(Alice, marks), HttpStatusCode.Unauthorized, method);
                }

                // Still signed in: the user opening the dashboard from a link on another site or a typed address, the
                // dashboard's own requests, OPTIONS, and requests without Sec-Fetch headers (non-browser clients), as before.
                await Expect(on, "dashboard opened from a link on another site", "/", ServeHost,
                    Serve(Alice, ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-User", "?1")), HttpStatusCode.OK);
                await Expect(on, "dashboard opened from a typed address", "/", ServeHost,
                    Serve(Alice, ("Sec-Fetch-Site", "none"), ("Sec-Fetch-Mode", "navigate"), ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-User", "?1")), HttpStatusCode.OK);
                await Expect(on, "same-origin fetch GET", "/api/plugins", ServeHost, Serve(Alice, sameOrigin), HttpStatusCode.OK);
                await Expect(on, "the dashboard's own script", ActionRoute, ServeHost,
                    Serve(Alice, ("Sec-Fetch-Site", "same-origin"), ("Sec-Fetch-Mode", "no-cors"), ("Sec-Fetch-Dest", "script")), HttpStatusCode.OK);
                await Expect(on, "the dashboard's Blazor WebSocket handshake", ActionRoute, ServeHost,
                    Serve(Alice, ("Origin", $"https://{ServeHost}"), ("Sec-Fetch-Site", "same-origin"), ("Sec-Fetch-Mode", "websocket"), ("Sec-Fetch-Dest", "empty")), HttpStatusCode.OK);
                await Expect(on, "cross-site OPTIONS", ActionRoute, ServeHost, Serve(Alice, elsewhere), HttpStatusCode.OK, HttpMethod.Options);
                foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
                    await Expect(on, "request without Sec-Fetch headers (a non-browser client)", ActionRoute, ServeHost, Serve(Alice), HttpStatusCode.OK, method);

                // A gateway credential is still judged alone, wherever the request comes from.
                await Expect(on, "cross-site POST with an admin key", ActionRoute, ServeHost, Serve(Alice, [.. elsewhere, ("X-API-Key", adminKey)]), HttpStatusCode.OK, HttpMethod.Post);
            }

            // A peer that is not loopback never qualifies; an IPv4-mapped loopback peer (a dual-mode listener) does.
            await using (var remote = await IsolatedApp.StartAsync(Settings(tailnet: true), ct, peer: IPAddress.Parse("192.0.2.10")))
            {
                foreach (var route in AdminRoutes)
                    await Expect(remote, "non-loopback peer", route, ServeHost, Serve(Alice), HttpStatusCode.Unauthorized);
            }

            await using (var mapped = await IsolatedApp.StartAsync(Settings(tailnet: true), ct, peer: IPAddress.Loopback.MapToIPv6()))
                await Expect(mapped, "IPv4-mapped loopback peer", "/api/plugins", ServeHost, Serve(Alice), HttpStatusCode.OK);

            // Off unless logins are listed.
            await using (var off = await IsolatedApp.StartAsync(Settings(tailnet: false), ct))
            {
                foreach (var route in AdminRoutes)
                    await Expect(off, "tailnet sign-in off", route, ServeHost, Serve(Alice), HttpStatusCode.Unauthorized);
            }

            // With OAuth JWT on, a bearer token goes to JWT validation and is judged alone (static configuration, no network).
            var jwtSettings = Settings(tailnet: true);
            jwtSettings["Auth:Jwt:Authority"] = JwtIssuer;
            jwtSettings["Auth:Jwt:Audience"] = "toolgateway";
            await using (var jwt = await IsolatedApp.StartAsync(jwtSettings, ct, configureServices: services =>
                services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                    options.Configuration = new OpenIdConnectConfiguration { Issuer = JwtIssuer })))
            {
                await Expect(jwt, "JWT host, listed login through Serve", "/api/plugins", ServeHost, Serve(Alice), HttpStatusCode.OK);
                await Expect(jwt, "JWT host, an invalid bearer token", "/api/plugins", ServeHost,
                    Serve(Alice, ("Authorization", "Bearer eyJhbGciOiJSUzI1NiJ9.e30.sig")), HttpStatusCode.Unauthorized);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Tailnet identity test failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Listed tailnet users through Serve are admins; every other variant stays unauthenticated" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    /// <summary>
    /// The headers Tailscale Serve adds to a request: forwarding headers always, and the identity headers of the
    /// signed-in user, <paramref name="login"/>, unless it is null (a tagged device or a Funnel request, which get no
    /// identity). Serve replaces any identity header the client sent. Then <paramref name="extra"/>.
    /// </summary>
    private static (string Name, string Value)[] Serve(string? login, params (string Name, string Value)[] extra)
    {
        var headers = new List<(string Name, string Value)>
        {
            ("X-Forwarded-Host", ServeHost),
            ("X-Forwarded-Proto", "https"),
            ("X-Forwarded-For", "100.101.102.103")
        };
        if (login is not null)
        {
            headers.Add(("Tailscale-User-Login", login));
            headers.Add(("Tailscale-User-Name", "Example User"));
            headers.Add(("Tailscale-Headers-Info", "https://tailscale.com/s/serve-headers"));
        }

        headers.AddRange(extra);
        return [.. headers];
    }

    /// <summary>Who the gateway signed the request in as.</summary>
    private sealed record Whoami(string? Name, string? Method, string? Id, bool Admin);

    /// <summary>An isolated app with only in-memory configuration, gateway authentication and three probe routes.</summary>
    private sealed class IsolatedApp : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private IsolatedApp(WebApplication app, Uri address)
        {
            _app = app;
            Port = address.Port;
            // Straight to the loopback listener: no proxy, and no redirects.
            _client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = address,
                Timeout = TimeSpan.FromSeconds(10)
            };
        }

        public int Port { get; }

        /// <param name="peer">
        /// The peer address the app sees. Test connections all come from loopback, so this stands in for a peer
        /// elsewhere by setting the connection's remote address before authentication runs.
        /// </param>
        public static async Task<IsolatedApp> StartAsync(Dictionary<string, string?> settings, CancellationToken ct,
            IPAddress? peer = null, Action<IServiceCollection>? configureServices = null)
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "TailnetIdentityTest" });
            builder.Logging.ClearProviders();

            // Isolate from the host machine: inherited Auth values must not change what this test exercises.
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(settings);
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddGatewayAuth(builder.Configuration);
            configureServices?.Invoke(builder.Services);

            var app = builder.Build();
            try
            {
                if (peer is not null)
                {
                    app.Use((context, next) =>
                    {
                        context.Connection.RemoteIpAddress = peer;
                        return next(context);
                    });
                }

                app.UseAuthentication();
                app.UseAuthorization();
                foreach (var route in AdminRoutes)
                    app.MapGet(route, () => "ok");
                app.MapMethods(ActionRoute, ["GET", "HEAD", "OPTIONS", "POST", "PUT", "PATCH", "DELETE"], () => "ok");
                app.MapPost(NegotiateRoute, () => "ok");
                app.MapGet("/whoami", (ClaimsPrincipal user) => new Whoami(
                    user.Identity?.Name,
                    user.FindFirst(ClaimTypes.AuthenticationMethod)?.Value,
                    user.FindFirst(ClaimTypes.NameIdentifier)?.Value,
                    ScopeEvaluator.HasScope(user, GatewayScopes.Admin)));

                await app.StartAsync(ct);
                var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                return new IsolatedApp(app, new Uri(address));
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }

        /// <summary>
        /// Sends a request, a GET unless <paramref name="method"/> says otherwise, with <paramref name="host"/> as the
        /// Host header (the listener's own when null).
        /// </summary>
        public async Task<(HttpStatusCode Status, string Body)> SendAsync(string path, string? host,
            (string Name, string Value)[] headers, CancellationToken ct, HttpMethod? method = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
            if (host is not null)
                request.Headers.Host = host;
            foreach (var (name, value) in headers)
                request.Headers.TryAddWithoutValidation(name, value);
            using var response = await _client.SendAsync(request, ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync(CancellationToken.None);
            await _app.DisposeAsync();
        }
    }
}
