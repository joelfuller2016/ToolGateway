using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Sends proxied requests through the running gateway and verifies that (1) an authorized request
/// carrying credential headers is logged with those values redacted, and (2) a request rejected by
/// authentication is not captured in proxy logs at all.
/// </summary>
public sealed class ProxyLogRedactionEndpointTest : IPluginTest<ProxyGatewayMarker>
{
    private static readonly TimeSpan LogWaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LogPollInterval = TimeSpan.FromMilliseconds(50);

    private readonly ProxyLogService _logService;
    private readonly ProxyApiRegistry _registry;
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<GatewayAuthOptions> _authOptions;

    // IOptionsMonitor, like the authorization handlers: IOptions would keep the value from the first run after a reload.
    public ProxyLogRedactionEndpointTest(
        ProxyLogService logService,
        ProxyApiRegistry registry,
        IConfiguration configuration,
        IOptionsMonitor<GatewayAuthOptions> authOptions)
    {
        _logService = logService;
        _registry = registry;
        _configuration = configuration;
        _authOptions = authOptions;
    }

    public string TestName => "auth-proxy-log-redaction-endpoint";
    public string Description => "Redacts credential headers in stored proxy logs and never logs requests rejected by authentication";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "gateway";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var options = _authOptions.CurrentValue;
        if (options.Enabled && !options.TrustLoopbackForInternal)
        {
            // A hardened host (the recommended exposed configuration) is not a defect. Header redaction is
            // still covered by the auth-proxy-log-redaction unit test on every configuration.
            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                "Skipped: requires Auth:TrustLoopbackForInternal=true (or Auth:Enabled=false) to reach /proxy without a key",
                sw.Elapsed, null);
        }

        var errors = new List<string>();
        var baseUrl = (_configuration["urls"] ?? "http://localhost:5234").Split(';').First().Trim().TrimEnd('/');
        var apiName = $"__redaction-{Guid.NewGuid():N}__";
        const string cookieSecret = "redaction-cookie-secret";
        const string tokenSecret = "redaction-auth-token-secret";
        const string proxyAuthSecret = "Basic cmVkYWN0aW9uOnNlY3JldA==";
        var authorizedTrace = $"authorized-{Guid.NewGuid():N}";
        var rejectedTrace = $"rejected-{Guid.NewGuid():N}";

        await _registry.AddOrUpdateAsync(new ProxyApiConfig
        {
            Name = apiName,
            BaseUrl = baseUrl,
            Description = "Temporary API for proxy log redaction test",
            Enabled = true,
            TimeoutSeconds = 5
        });

        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            // 1. Authorized (direct local) request carrying credential-bearing headers that do not
            //    affect gateway authentication.
            using (var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/proxy/{apiName}/health/live"))
            {
                request.Headers.TryAddWithoutValidation("Cookie", $"session={cookieSecret}");
                request.Headers.TryAddWithoutValidation("X-Auth-Token", tokenSecret);
                request.Headers.TryAddWithoutValidation("Proxy-Authorization", proxyAuthSecret);
                request.Headers.TryAddWithoutValidation("X-Trace-Id", authorizedTrace);
                using var response = await client.SendAsync(request, ct);
                if (options.Enabled && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    errors.Add($"Direct local proxy request was rejected with {(int)response.StatusCode}");
            }

            // The client can finish reading the response before the middleware stores the entry.
            var entry = await WaitForEntryAsync(apiName, authorizedTrace, ct);
            if (entry is null)
            {
                errors.Add($"No proxy log entry recorded within {LogWaitTimeout.TotalSeconds:0}s for the authorized request to {apiName}");
            }
            else
            {
                foreach (var header in new[] { "Cookie", "X-Auth-Token", "Proxy-Authorization" })
                {
                    if (entry.RequestHeaders.GetValueOrDefault(header) != ProxyLoggingMiddleware.RedactedValue)
                        errors.Add($"{header} was not redacted in the stored log entry");
                }

                var serialized = JsonSerializer.Serialize(entry);
                foreach (var secret in new[] { cookieSecret, tokenSecret, proxyAuthSecret })
                {
                    if (serialized.Contains(secret, StringComparison.Ordinal))
                        errors.Add("A raw credential value appears in the serialized proxy log entry");
                }
            }

            // 2. Request rejected by authentication (invalid key) must not be captured at all. Authentication and
            //    authorization short-circuit before ProxyLoggingMiddleware, so an immediate check is sufficient.
            if (options.Enabled)
            {
                using var rejected = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/proxy/{apiName}/health/live");
                rejected.Headers.TryAddWithoutValidation(ApiKeyAuthenticationHandler.HeaderName, ApiKeyHasher.GenerateKey());
                rejected.Headers.TryAddWithoutValidation("X-Trace-Id", rejectedTrace);
                using var rejectedResponse = await client.SendAsync(rejected, ct);

                if (rejectedResponse.StatusCode != HttpStatusCode.Unauthorized)
                    errors.Add($"Proxy request with an unknown key returned {(int)rejectedResponse.StatusCode} (expected 401)");

                if (_logService.GetByApi(apiName).Any(e => e.RequestHeaders.GetValueOrDefault("X-Trace-Id") == rejectedTrace))
                    errors.Add("A request rejected by authentication was captured in proxy logs");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Redaction endpoint test failed: {ex.Message}");
        }
        finally
        {
            try { await _registry.RemoveAsync(apiName); } catch { /* best effort cleanup */ }
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Credential headers are redacted and rejected requests are not logged" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private async Task<ProxyLogEntry?> WaitForEntryAsync(string apiName, string traceId, CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var entry = _logService.GetByApi(apiName)
                .FirstOrDefault(e => e.RequestHeaders.GetValueOrDefault("X-Trace-Id") == traceId);
            if (entry is not null)
                return entry;

            var remaining = LogWaitTimeout - deadline.Elapsed;
            if (remaining <= TimeSpan.Zero)
                return null;

            await Task.Delay(remaining < LogPollInterval ? remaining : LogPollInterval, ct);
        }
    }
}
