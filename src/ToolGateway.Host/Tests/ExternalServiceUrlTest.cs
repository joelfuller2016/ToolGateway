using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Checks <see cref="ExternalServiceUrl"/>, which the dashboard uses for its ZeroRouter health, model, and connection
/// checks. They now go through an ordinary HTTP client, so only absolute http or https URLs may pass; a relative
/// setting such as "/" must be refused rather than resolve against the gateway's own address.
/// </summary>
public sealed class ExternalServiceUrlTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "dashboard-external-service-urls";
    public string Description => "Builds ZeroRouter check URLs only from absolute http or https settings";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        foreach (var (baseUrl, path, expected) in new (string? BaseUrl, string Path, string Expected)[]
                 {
                     ("http://localhost:5256", "/health", "http://localhost:5256/health"),
                     ("http://localhost:5256/", "v1/models", "http://localhost:5256/v1/models"),
                     ("  https://router.example/base/  ", "/v1/models", "https://router.example/base/v1/models"),
                     ("http://127.0.0.1:5256?ignored=1", "/health", "http://127.0.0.1:5256/health")
                 })
        {
            if (!ExternalServiceUrl.TryCombine(baseUrl, path, out var url) || url.ToString() != expected)
                errors.Add($"TryCombine('{baseUrl}', '{path}') gave '{url}', expected '{expected}'");
        }

        foreach (var baseUrl in new[] { "/", "/health", "localhost:5256", "ftp://router.example/", "file:///C:/router", "", "   ", null })
        {
            if (ExternalServiceUrl.TryCombine(baseUrl, "/health", out var url))
                errors.Add($"TryCombine('{baseUrl}') accepted a setting that is not an absolute http or https URL and gave '{url}'");
        }

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "ZeroRouter check URLs are built only from absolute http or https settings" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }
}
