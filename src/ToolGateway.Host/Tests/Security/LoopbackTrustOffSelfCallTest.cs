using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Runs the gateway's own calls against the running gateway with <c>Auth:TrustLoopbackForInternal</c> off. When the
/// host trusts loopback callers, the test turns that off for its own duration with an in-memory configuration override
/// and removes the override afterwards. A plain client is then refused, while the plugin-list self-test, a dashboard
/// call to <c>/api/self-improver/plans</c>, and an API Tester call through <c>/proxy</c> succeed through the
/// <see cref="GatewayHttpClients.Self"/> client, and the proxied backend receives no credential.
/// </summary>
/// <remarks>
/// While the override is in place, well under a second, the whole host refuses direct local requests that carry no
/// credential. Tests run one at a time, so no other test sees the change.
/// </remarks>
public sealed class LoopbackTrustOffSelfCallTest : IPluginTest<ProxyGatewayMarker>
{
    private const string TrustLoopbackKey = $"{GatewayAuthOptions.SectionName}:{nameof(GatewayAuthOptions.TrustLoopbackForInternal)}";

    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<GatewayAuthOptions> _authOptions;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IPluginManager _pluginManager;
    private readonly ProxyApiRegistry _registry;

    public LoopbackTrustOffSelfCallTest(
        IConfiguration configuration,
        IOptionsMonitor<GatewayAuthOptions> authOptions,
        IHttpClientFactory httpClientFactory,
        IPluginManager pluginManager,
        ProxyApiRegistry registry)
    {
        _configuration = configuration;
        _authOptions = authOptions;
        _httpClientFactory = httpClientFactory;
        _pluginManager = pluginManager;
        _registry = registry;
    }

    public string TestName => "auth-self-calls-loopback-trust-off";
    public string Description => "With loopback trust off, the plugin-list self-test, a dashboard call, and an API Tester proxy call succeed through the self client";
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
        if (!options.Enabled)
        {
            sw.Stop();
            return new TestResult(true, TestName, PluginName, Category,
                "Skipped: Auth:Enabled is false, so the gateway does not check credentials", sw.Elapsed, null);
        }

        var baseUrl = (_configuration["urls"] ?? "http://localhost:5234").Split(';').First().Trim().TrimEnd('/');
        var builder = _configuration as IConfigurationBuilder;
        MemoryConfigurationSource? trustOff = null;
        WebApplication? backend = null;
        string? apiName = null;
        try
        {
            if (options.TrustLoopbackForInternal)
            {
                if (builder is null)
                    throw new InvalidOperationException("The host configuration cannot take an override, so loopback trust could not be turned off");

                trustOff = new MemoryConfigurationSource { InitialData = [new KeyValuePair<string, string?>(TrustLoopbackKey, "false")] };
                builder.Add(trustOff);
            }

            Check(!_authOptions.CurrentValue.TrustLoopbackForInternal, "Loopback trust was still on after the override");

            // A plain client is refused now.
            using (var plain = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            using (var response = await plain.GetAsync($"{baseUrl}/api/plugins", ct))
            {
                Check(response.StatusCode == HttpStatusCode.Unauthorized,
                    $"A plain HttpClient call to /api/plugins returned {(int)response.StatusCode}, expected 401 with loopback trust off");
            }

            // The plugin-list self-test.
            var pluginList = await new PluginListEndpointTest(_configuration, _pluginManager, _httpClientFactory).RunAsync(ct);
            Check(pluginList.Passed, $"plugin-list-endpoint failed with loopback trust off: {pluginList.Message}");

            using var self = _httpClientFactory.CreateClient(GatewayHttpClients.Self);
            self.Timeout = TimeSpan.FromSeconds(10);

            // A dashboard call: the Self-Improver dashboard and plans pages load /api/self-improver/plans.
            using (var response = await self.GetAsync($"{baseUrl}/api/self-improver/plans", ct))
            {
                Check(response.IsSuccessStatusCode,
                    $"The dashboard call to /api/self-improver/plans returned {(int)response.StatusCode} with loopback trust off");
            }

            // An API Tester call through /proxy reaches the backend, which receives no credential.
            backend = await TestWebApps.StartAsync(new Dictionary<string, string?>(), withGatewayAuth: false,
                app => app.MapCredentialEcho("/echo"), ct);
            apiName = $"__trust-off-{Guid.NewGuid():N}__";
            await _registry.AddOrUpdateAsync(new ProxyApiConfig
            {
                Name = apiName,
                BaseUrl = TestWebApps.Address(backend),
                Description = "Temporary API for the loopback-trust-off self-call test",
                Enabled = true,
                TimeoutSeconds = 5
            });
            using (var response = await self.GetAsync($"{baseUrl}/proxy/{apiName}/echo", ct))
            {
                var echo = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<CredentialEcho>(ct) : null;
                Check(echo is { Authorization: false, ApiKey: false },
                    $"The API Tester call through /proxy failed or reached the backend with a credential ({(int)response.StatusCode}, {echo})");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Loopback-trust-off self-call test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (apiName is not null)
            {
                try { await _registry.RemoveAsync(apiName); } catch { /* best effort cleanup */ }
            }

            await TestWebApps.StopAsync(backend);
            if (trustOff is not null)
                builder!.Sources.Remove(trustOff);
        }

        if (trustOff is not null)
            Check(_authOptions.CurrentValue.TrustLoopbackForInternal, "Loopback trust was not restored after the override was removed");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "With loopback trust off, the gateway's own calls succeed through the self client" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }
}
