using System.Diagnostics;
using System.Text.Json;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Unit test for credential redaction in <see cref="ProxyLoggingMiddleware.CaptureHeaders"/>.
/// </summary>
public sealed class ProxyLogRedactionTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-proxy-log-redaction";
    public string Description => "Redacts Authorization, X-API-Key, and cookie headers while keeping other headers";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        var key = ApiKeyHasher.GenerateKey();
        var headers = new HeaderDictionary
        {
            ["Authorization"] = $"Bearer {key}",
            ["x-api-key"] = key,
            ["Proxy-Authorization"] = "Basic dXNlcjpwYXNz",
            ["Cookie"] = "session=abc123",
            ["Set-Cookie"] = "session=abc123; HttpOnly",
            ["X-Auth-Token"] = "legacy-token",
            ["Tailscale-User-Login"] = "alice@example.com",
            ["Tailscale-User-Name"] = "Alice Example",
            ["Tailscale-User-Profile-Pic"] = "https://example.com/alice.png",
            ["tailscale-user-anything"] = "alice-other",
            ["Accept"] = "application/json",
            ["X-Trace-Id"] = "trace-42"
        };

        var captured = ProxyLoggingMiddleware.CaptureHeaders(headers);

        foreach (var name in new[] { "Authorization", "X-API-Key", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Auth-Token",
                     "Tailscale-User-Login", "Tailscale-User-Name", "Tailscale-User-Profile-Pic", "tailscale-user-anything" })
        {
            Check(captured.TryGetValue(name, out var value) && value == ProxyLoggingMiddleware.RedactedValue,
                $"{name} was not redacted (got '{(captured.TryGetValue(name, out var v) ? v : "<missing>")}')");
        }

        Check(captured.GetValueOrDefault("Accept") == "application/json", "Non-sensitive Accept header was altered");
        Check(captured.GetValueOrDefault("X-Trace-Id") == "trace-42", "Non-sensitive custom header was altered");
        Check(captured.Count == headers.Count, $"Captured {captured.Count} headers, expected {headers.Count}");

        var serialized = JsonSerializer.Serialize(captured);
        Check(!serialized.Contains(key, StringComparison.Ordinal), "Raw API key appears in captured headers");
        Check(!serialized.Contains("abc123", StringComparison.Ordinal), "Cookie value appears in captured headers");
        Check(!serialized.Contains("alice", StringComparison.OrdinalIgnoreCase), "A tailnet identity appears in captured headers");

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Credential headers are redacted in proxy logs" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
