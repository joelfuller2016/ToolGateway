using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests;

/// <summary>
/// Tests connectivity to each configured proxy backend by sending a HEAD request.
/// </summary>
public sealed class ProxyBackendConnectivityTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly ProxyApiRegistry _registry;

    public ProxyBackendConnectivityTest(ProxyApiRegistry registry) => _registry = registry;

    public string TestName => "proxy-backend-connectivity";
    public string Description => "Checks each configured backend API is reachable";
    public TestCategory Category => TestCategory.Integration;
    public string PluginName => "proxy";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var apis = _registry.GetAll().Where(a => a.Enabled).ToList();
        var results = new List<string>();
        var failures = 0;

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        foreach (var api in apis)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, api.BaseUrl);
                var response = await client.SendAsync(request, ct);
                results.Add($"{api.Name} ({api.BaseUrl}): {(int)response.StatusCode}");
            }
            catch (HttpRequestException)
            {
                results.Add($"{api.Name} ({api.BaseUrl}): UNREACHABLE");
                failures++;
            }
            catch (TaskCanceledException)
            {
                results.Add($"{api.Name} ({api.BaseUrl}): TIMEOUT");
                failures++;
            }
        }

        sw.Stop();

        var reachable = apis.Count - failures;
        var message = $"{reachable}/{apis.Count} backends reachable";

        // Informational — backends being down doesn't mean the proxy gateway is broken.
        // Pass as long as at least one backend is reachable, or none are configured.
        var passed = apis.Count == 0 || reachable > 0;
        return new TestResult(passed, TestName, PluginName, Category,
            message, sw.Elapsed,
            failures > 0 ? string.Join("\n", results) : null);
    }
}
