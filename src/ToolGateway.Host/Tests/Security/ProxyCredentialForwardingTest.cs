using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Runs <see cref="ProxyHttpTransformer"/> on in-memory requests and checks the headers of the outgoing proxy
/// request: the credential used to authenticate with the gateway is dropped, the backend's configured default
/// credential takes its place, and an <c>Authorization</c> header the client supplied for the backend is kept.
/// </summary>
public sealed class ProxyCredentialForwardingTest : IPluginTest<ProxyGatewayMarker>
{
    // Shaped like a JWT; only scheme selection matters here, not validation.
    private const string Jwt = "eyJhbGciOiJSUzI1NiJ9.e30.sig";

    public string TestName => "auth-proxy-credential-forwarding";
    public string Description => "Drops the gateway credential from proxied requests, applies the backend's default credential, and keeps a client-supplied upstream Authorization";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        var gatewayKey = ApiKeyHasher.GenerateKey();
        var apiKeysOnly = new GatewayCredentialFilter(jwtEnabled: false);
        var withJwt = new GatewayCredentialFilter(jwtEnabled: true);
        var none = new Dictionary<string, string>();
        var backendDefaults = new Dictionary<string, string>
        {
            ["X-API-Key"] = "backend-key",
            ["Authorization"] = "Bearer backend-default-token"
        };

        // 1. Gateway key in X-API-Key, plus an Authorization header the client sends for the backend.
        var outgoing = await TransformAsync(apiKeysOnly, backendDefaults, ct,
            ("X-API-Key", gatewayKey), ("Authorization", "Bearer client-upstream-token"), ("X-Trace-Id", "trace-1"));
        Check(Header(outgoing, "X-API-Key") == "backend-key",
            $"X-API-Key: the gateway key was not replaced by the backend default (got '{Describe(outgoing, "X-API-Key", gatewayKey)}')");
        Check(Header(outgoing, "Authorization") == "Bearer client-upstream-token",
            "Authorization the client supplied for the backend was not kept while it authenticated with X-API-Key");
        Check(Header(outgoing, "X-Trace-Id") == "trace-1", "An ordinary request header was not forwarded");

        // 2. Gateway key in Authorization: Bearer tgk_... is dropped; the backend's defaults apply.
        outgoing = await TransformAsync(apiKeysOnly, backendDefaults, ct, ("Authorization", $"Bearer {gatewayKey}"));
        Check(Header(outgoing, "Authorization") == "Bearer backend-default-token",
            $"Authorization: the bearer gateway key was not replaced by the backend default (got '{Describe(outgoing, "Authorization", gatewayKey)}')");
        Check(Header(outgoing, "X-API-Key") == "backend-key", "The backend's default X-API-Key was not applied");

        // 3. Without backend defaults nothing of the gateway credential remains.
        outgoing = await TransformAsync(apiKeysOnly, none, ct, ("X-API-Key", gatewayKey));
        Check(Header(outgoing, "X-API-Key") is null, "The gateway's X-API-Key was forwarded to a backend without defaults");
        outgoing = await TransformAsync(apiKeysOnly, none, ct, ("Authorization", $"Bearer {gatewayKey}"));
        Check(Header(outgoing, "Authorization") is null, "A bearer gateway key was forwarded to a backend without defaults");

        // 4. With JWT enabled, the OAuth token the gateway validated is dropped and the default applies.
        outgoing = await TransformAsync(withJwt, backendDefaults, ct, ("Authorization", $"Bearer {Jwt}"));
        Check(Header(outgoing, "Authorization") == "Bearer backend-default-token",
            "The OAuth token used for gateway authentication was forwarded instead of the backend default");
        outgoing = await TransformAsync(withJwt, none, ct, ("Authorization", $"Bearer {Jwt}"));
        Check(Header(outgoing, "Authorization") is null, "The OAuth token used for gateway authentication was forwarded");

        // 5. With JWT disabled, a non-gateway bearer token is not a gateway credential (a direct local caller
        //    passed by loopback trust), so it reaches the backend.
        outgoing = await TransformAsync(apiKeysOnly, backendDefaults, ct, ("Authorization", $"Bearer {Jwt}"));
        Check(Header(outgoing, "Authorization") == $"Bearer {Jwt}",
            "A bearer token for the backend was dropped although JWT authentication is disabled");

        // 6. A non-bearer Authorization header is never a gateway credential.
        outgoing = await TransformAsync(withJwt, backendDefaults, ct, ("Authorization", "Basic dXNlcjpwYXNz"));
        Check(Header(outgoing, "Authorization") == "Basic dXNlcjpwYXNz", "A Basic Authorization header for the backend was dropped");

        // 7. X-API-Key takes precedence, so Authorization is the client's upstream credential even with JWT enabled.
        outgoing = await TransformAsync(withJwt, backendDefaults, ct, ("X-API-Key", gatewayKey), ("Authorization", $"Bearer {Jwt}"));
        Check(Header(outgoing, "Authorization") == $"Bearer {Jwt}",
            "Authorization was dropped although the gateway authenticated with X-API-Key");
        Check(Header(outgoing, "X-API-Key") == "backend-key", "X-API-Key was not replaced by the backend default (JWT enabled)");

        // 8. The internal credential the gateway's own calls carry (GatewaySelfCallHandler) is dropped like any gateway key.
        var internalCredential = new GatewayInternalCredential();
        foreach (var filter in new[] { apiKeysOnly, withJwt })
        {
            outgoing = await TransformAsync(filter, none, ct, ("Authorization", $"Bearer {internalCredential.Key}"));
            Check(Header(outgoing, "Authorization") is null, $"The internal credential was forwarded (jwtEnabled={filter.JwtEnabled})");
        }

        // 9. The gateway key appears nowhere in any outgoing request header.
        foreach (var filter in new[] { apiKeysOnly, withJwt })
        {
            foreach (var headers in new[]
                     {
                         new[] { ("X-API-Key", gatewayKey) },
                         new[] { ("Authorization", $"Bearer {gatewayKey}") },
                         new[] { ("X-API-Key", gatewayKey), ("Authorization", "Bearer client-upstream-token") }
                     })
            {
                outgoing = await TransformAsync(filter, none, ct, headers);
                Check(!outgoing.Headers.SelectMany(h => h.Value).Any(v => v.Contains(gatewayKey, StringComparison.Ordinal)),
                    $"The gateway key reached the backend (jwtEnabled={filter.JwtEnabled}, headers: {string.Join(", ", headers.Select(h => h.Item1))})");
            }
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Proxied requests drop the gateway credential, apply backend defaults, and keep upstream credentials" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static async Task<HttpRequestMessage> TransformAsync(GatewayCredentialFilter filter, Dictionary<string, string> defaultHeaders,
        CancellationToken ct, params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/v1/models";
        foreach (var (name, value) in headers)
            context.Request.Headers[name] = value;

        var outgoing = new HttpRequestMessage();
        await new ProxyHttpTransformer("backend", defaultHeaders, filter).TransformRequestAsync(context, outgoing, "http://backend.test", ct);
        return outgoing;
    }

    private static string? Header(HttpRequestMessage message, string name) =>
        message.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null;

    // Names the gateway key instead of printing it when it leaked.
    private static string Describe(HttpRequestMessage message, string name, string gatewayKey) =>
        Header(message, name) is { } value ? value.Contains(gatewayKey, StringComparison.Ordinal) ? "<the gateway key>" : value : "<missing>";
}
