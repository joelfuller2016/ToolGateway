using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Builds the services as Program.cs does (Razor components with interactive server rendering, then gateway
/// authentication) and opens dashboard circuits on them as the Blazor host does: a scope per circuit, its circuit
/// handlers' inbound activity pipeline, then the circuit's user set on its authentication state provider. When
/// <c>Auth:Tailnet</c> is reloaded without a circuit's login, turned off, or made invalid, that circuit's next activity
/// (an event, interop call, navigation or render acknowledgement) must be refused before any page code runs, which ends
/// the circuit, and its auth state must drop; other users' circuits keep working.
/// </summary>
public sealed class TailnetCircuitTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-tailnet-circuits";
    public string Description => "Ends an open dashboard circuit's tailnet sign-in at its next activity, and drops its auth state, when Auth:Tailnet no longer allows the login";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    private const string ServeHost = "gateway.example-tailnet.ts.net:8449";

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        try
        {
            var source = new ReloadableSource(Settings("alice@example.com", "bob@example.com", "carol@example.com"));
            var configuration = new ConfigurationBuilder().Add(source).Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddRazorComponents().AddInteractiveServerComponents();
            services.AddGatewayAuth(configuration);
            await using var provider = services.BuildServiceProvider();

            var alice = DashboardCircuit.Open(provider, "alice", Tailnet("alice@example.com"));
            var bob = DashboardCircuit.Open(provider, "bob", Tailnet("bob@example.com"));
            var carol = DashboardCircuit.Open(provider, "carol", Tailnet("carol@example.com"));
            var others = new[]
            {
                DashboardCircuit.Open(provider, "a direct local caller", new ClaimsPrincipal(new ClaimsIdentity())),
                DashboardCircuit.Open(provider, "an API key user", new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.Name, "dashboard-key"), new Claim(GatewayScopes.ScopeClaimType, GatewayScopes.Admin)],
                    ApiKeyHandlerScheme)))
            };

            async Task OthersKeepWorking(string when)
            {
                foreach (var other in others)
                {
                    Check(await other.ActAsync(), $"{other.Label}: an activity was refused {when}");
                    Check(await other.IsSignedInAsAsync(other.Label == "an API key user" ? "dashboard-key" : null), $"{other.Label}: the auth state changed {when}");
                }
            }

            foreach (var circuit in new[] { alice, bob, carol })
                Check(await circuit.ActAsync(), $"{circuit.Label}: an activity was refused while the login was allowed");
            await OthersKeepWorking("while every sign-in was allowed");

            // A login removed from the list: the auth state drops at the change, and the next activity is refused.
            source.Replace(Settings("bob@example.com", "carol@example.com"));
            Check(await alice.IsSignedInAsAsync(null), "alice: the auth state kept the removed login");
            Check(!await alice.ActAsync(), "alice: an activity ran after the login was removed");
            Check(!await alice.ActAsync(), "alice: a later activity ran after the login was removed");
            Check(await bob.ActAsync() && await bob.IsSignedInAsAsync("bob@example.com"), "bob: still listed, but the circuit stopped working");
            await OthersKeepWorking("after a login was removed");

            // Listing the login again does not reopen an ended circuit; a new page load signs in again.
            source.Replace(Settings("alice@example.com", "bob@example.com", "carol@example.com"));
            Check(!await alice.ActAsync(), "alice: an ended circuit ran an activity once the login was listed again");

            // Tailnet sign-in turned off.
            source.Replace(Settings());
            Check(await bob.IsSignedInAsAsync(null), "bob: the auth state kept the login after tailnet sign-in was turned off");
            Check(!await bob.ActAsync(), "bob: an activity ran after tailnet sign-in was turned off");
            await OthersKeepWorking("after tailnet sign-in was turned off");

            // An Auth configuration that cannot be read (logins without hosts) ends the circuit too: fail closed.
            var dave = DashboardCircuit.Open(provider, "dave", Tailnet("dave@example.com"));
            source.Replace(Settings("dave@example.com"));
            Check(await dave.ActAsync(), "dave: an activity was refused while the login was allowed");
            var invalid = Settings("dave@example.com");
            invalid.Remove("Auth:Tailnet:Hosts:0");
            source.Replace(invalid);
            Check(!await dave.ActAsync(), "dave: an activity ran while the Auth configuration was invalid");
            Check(!await carol.ActAsync(), "carol: an activity ran after tailnet sign-in was turned off and the configuration became invalid");

            foreach (var circuit in new[] { alice, bob, carol, dave }.Concat(others))
                await circuit.DisposeAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors.Add($"Circuit test failed: {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Removing a login or turning tailnet sign-in off ends its open circuits at the next activity" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private const string ApiKeyHandlerScheme = ApiKeyAuthenticationHandler.SchemeName;

    private static ClaimsPrincipal Tailnet(string login) => TailnetIdentity.Ticket(login, ApiKeyHandlerScheme).Principal;

    // Auth settings with tailnet sign-in for the given logins at the Serve host, or off when there are none.
    private static Dictionary<string, string?> Settings(params string[] logins)
    {
        var settings = new Dictionary<string, string?> { ["Auth:Enabled"] = "true", ["Auth:TrustLoopbackForInternal"] = "true" };
        if (logins.Length > 0)
            settings["Auth:Tailnet:Hosts:0"] = ServeHost;
        for (var i = 0; i < logins.Length; i++)
            settings[$"Auth:Tailnet:AllowedLogins:{i}"] = logins[i];
        return settings;
    }

    /// <summary>
    /// A circuit set up as the Blazor host sets one up: its own scope; its circuit handlers, ordered and chained into the
    /// inbound activity pipeline; then its user set on the scope's authentication state provider.
    /// </summary>
    private sealed class DashboardCircuit : IAsyncDisposable
    {
        private readonly AsyncServiceScope _scope;
        private readonly Func<CircuitInboundActivityContext, Task> _pipeline;
        private int _ran;

        private DashboardCircuit(string label, AsyncServiceScope scope, Func<CircuitInboundActivityContext, Task> pipeline)
        {
            Label = label;
            _scope = scope;
            _pipeline = pipeline;
        }

        public string Label { get; }

        public static DashboardCircuit Open(IServiceProvider services, string label, ClaimsPrincipal user)
        {
            var scope = services.CreateAsyncScope();
            var handlers = scope.ServiceProvider.GetServices<CircuitHandler>().OrderBy(h => h.Order).ToArray();
            DashboardCircuit? circuit = null;
            Func<CircuitInboundActivityContext, Task> pipeline = _ =>
            {
                circuit!._ran++; // stands in for the page code the activity runs
                return Task.CompletedTask;
            };
            for (var i = handlers.Length - 1; i >= 0; i--)
                pipeline = handlers[i].CreateInboundActivityHandler(pipeline);

            if (scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>() is IHostEnvironmentAuthenticationStateProvider host)
                host.SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));
            circuit = new DashboardCircuit(label, scope, pipeline);
            return circuit;
        }

        /// <summary>Runs one inbound activity; false when the pipeline refused it and the page code did not run.</summary>
        public async Task<bool> ActAsync()
        {
            var before = _ran;
            try
            {
                // The handlers here never read the context, which the framework builds for each activity.
                await _pipeline(null!);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return false;
            }

            return _ran == before + 1;
        }

        /// <summary>True when the circuit's auth state is signed in as <paramref name="name"/>, or anonymous when it is null.</summary>
        public async Task<bool> IsSignedInAsAsync(string? name)
        {
            var user = (await _scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User;
            return name is null ? user.Identity?.IsAuthenticated != true : user.Identity?.IsAuthenticated == true && user.Identity.Name == name;
        }

        public ValueTask DisposeAsync() => _scope.DisposeAsync();
    }

    /// <summary>A configuration source whose settings the test replaces, raising a reload as a changed settings file does.</summary>
    private sealed class ReloadableSource : ConfigurationProvider, IConfigurationSource
    {
        public ReloadableSource(Dictionary<string, string?> settings) =>
            Data = new Dictionary<string, string?>(settings, StringComparer.OrdinalIgnoreCase);

        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public void Replace(Dictionary<string, string?> settings)
        {
            Data = new Dictionary<string, string?>(settings, StringComparer.OrdinalIgnoreCase);
            try
            {
                OnReload();
            }
            catch (Exception ex) when (IsRejectedReload(ex))
            {
                // The options monitor rebinds at once, and the validator rejects an invalid change: expected.
            }
        }

        private static bool IsRejectedReload(Exception ex) => ex switch
        {
            OptionsValidationException => true,
            InvalidOperationException => true,
            AggregateException aggregate => aggregate.Flatten().InnerExceptions.All(IsRejectedReload),
            { InnerException: { } inner } => IsRejectedReload(inner),
            _ => false
        };
    }
}
