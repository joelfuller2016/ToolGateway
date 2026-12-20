using System.Diagnostics;
using System.Net;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Starts an isolated gateway with <c>Auth:TrustLoopbackForInternal=false</c> and checks that the gateway's own calls
/// still work through its <see cref="GatewayHttpClients.Self"/> client while a plain client is refused:
/// <see cref="PluginListEndpointTest"/> passes against it, and a dashboard call to <c>/api/self-improver/plans</c>
/// succeeds with a path relative to the self client, as the pages send it. The running gateway's configuration is
/// never changed.
/// </summary>
public sealed class LoopbackTrustOffSelfCallTest : IPluginTest<ProxyGatewayMarker>
{
    private readonly IPluginManager _pluginManager;

    public LoopbackTrustOffSelfCallTest(IPluginManager pluginManager) => _pluginManager = pluginManager;

    public string TestName => "auth-self-calls-loopback-trust-off";
    public string Description => "On an isolated gateway with loopback trust off, the plugin-list self-test and a dashboard call succeed through the self client";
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

        WebApplication? gateway = null;
        try
        {
            // The isolated gateway serves the running gateway's plugin list and a stand-in for the plans endpoint the
            // dashboard loads; both sit behind the internal policy, like every /api route.
            gateway = await TestWebApps.StartAsync(new Dictionary<string, string?>
            {
                ["Auth:Enabled"] = "true",
                ["Auth:TrustLoopbackForInternal"] = "false"
            }, withGatewayAuth: true, app =>
            {
                app.MapGet("/api/plugins", (IPluginManager plugins) => Results.Ok(plugins.GetRegisteredPlugins()));
                app.MapGet("/api/self-improver/plans", () => Results.Ok(Array.Empty<object>()));
            }, ct, services => services.AddSingleton(_pluginManager));
            var factory = gateway.Services.GetRequiredService<IHttpClientFactory>();

            // A plain client is refused: loopback trust is off.
            using (var plain = new HttpClient { BaseAddress = new Uri(TestWebApps.Address(gateway)), Timeout = TimeSpan.FromSeconds(10) })
            using (var response = await plain.GetAsync("/api/plugins", ct))
            {
                Check(response.StatusCode == HttpStatusCode.Unauthorized,
                    $"A plain HttpClient call to /api/plugins returned {(int)response.StatusCode}, expected 401 with loopback trust off");
            }

            // The plugin-list self-test, run against the isolated gateway through that gateway's self client.
            var pluginList = await new PluginListEndpointTest(_pluginManager, factory).RunAsync(ct);
            Check(pluginList.Passed, $"plugin-list-endpoint failed with loopback trust off: {pluginList.Message}");

            // A dashboard call, sent as the pages send it: a path relative to the self client's base address.
            using var self = factory.CreateClient(GatewayHttpClients.Self);
            self.Timeout = TimeSpan.FromSeconds(10);
            using (var response = await self.GetAsync("/api/self-improver/plans", ct))
            {
                Check(response.IsSuccessStatusCode,
                    $"The dashboard call to /api/self-improver/plans returned {(int)response.StatusCode} with loopback trust off");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Loopback-trust-off self-call test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            await TestWebApps.StopAsync(gateway);
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "With loopback trust off, the gateway's own calls succeed through the self client" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }
}
