using System.Diagnostics;
using System.Text;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Runs a table of malformed <c>Auth:Tailnet</c> settings through startup (<see cref="GatewayAuthExtensions.AddGatewayAuth"/>)
/// and reload (the options validator with the live section). <c>AllowedLogins</c> and <c>Hosts</c> must be lists of
/// non-empty strings, and <c>Hosts</c> is required with <c>AllowedLogins</c>; every violation is rejected without
/// repeating the configured value. Shapes that leave tailnet sign-in off or set it up correctly still pass.
/// </summary>
public sealed class TailnetConfigurationShapeTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-tailnet-config-shape";
    public string Description => "Rejects malformed Auth:Tailnet settings (lists given as one string, nested or blank entries, logins without hosts) at startup and on reload";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => "gateway";

    private const string Login = "alice@example.com";
    private const string Host = "gateway.example-tailnet.ts.net:8449";

    public Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        IConfiguration Json(string tailnet) => new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("{\"Auth\":{\"Tailnet\":" + tailnet + "}}"))).Build();
        IConfiguration Settings(params (string Key, string? Value)[] settings) => new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))).Build();

        // appsettings.json with a valid tailnet list, then a later provider over it, as environment variables are.
        var shipped = $$"""{"AllowedLogins":["{{Login}}"],"Hosts":["{{Host}}"]}""";
        IConfiguration Layered(params (string Key, string? Value)[] overrides) => new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("{\"Auth\":{\"Tailnet\":" + shipped + "}}")))
            .AddInMemoryCollection(overrides.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))).Build();

        var malformed = new (string Label, IConfiguration Configuration, string Expected, string? Hidden)[]
        {
            ("AllowedLogins as one string (an Auth__Tailnet__AllowedLogins environment variable)",
                Settings(("Auth:Tailnet:AllowedLogins", Login), ("Auth:Tailnet:Hosts:0", Host)),
                "Tailnet:AllowedLogins is a single value rather than a list", Login),
            ("Hosts as one string (a JSON array in Auth__Tailnet__Hosts)",
                Settings(("Auth:Tailnet:AllowedLogins:0", Login), ("Auth:Tailnet:Hosts", $"[\"{Host}\"]")),
                "Tailnet:Hosts is a single value rather than a list", Host),
            ("the Tailnet section as one string", Settings(("Auth:Tailnet", $"{{\"AllowedLogins\":[\"{Login}\"]}}")),
                "Tailnet is a single value rather than an object", Login),
            ("a login as an object", Json($$"""{"AllowedLogins":[{"login":"{{Login}}"}],"Hosts":["{{Host}}"]}"""),
                "Tailnet:AllowedLogins[0] must be a single value", Login),
            ("a host as a list", Json($$"""{"AllowedLogins":["{{Login}}"],"Hosts":[["{{Host}}"]]}"""),
                "Tailnet:Hosts[0] must be a single value", Host),
            ("an empty login", Json($$"""{"AllowedLogins":["{{Login}}",""],"Hosts":["{{Host}}"]}"""),
                "Tailnet:AllowedLogins[1] is empty", Login),
            ("a blank login", Json($$"""{"AllowedLogins":["  "],"Hosts":["{{Host}}"]}"""),
                "Tailnet:AllowedLogins[0] is empty", Host),
            ("a null login", Json($$"""{"AllowedLogins":[null],"Hosts":["{{Host}}"]}"""),
                "Tailnet:AllowedLogins[0] is empty", Host),
            ("an empty host", Json($$"""{"AllowedLogins":["{{Login}}"],"Hosts":[""]}"""),
                "Tailnet:Hosts[0] is empty", Login),
            ("a null host entry", Settings(("Auth:Tailnet:AllowedLogins:0", Login), ("Auth:Tailnet:Hosts:0", null)),
                "Tailnet:Hosts[0] is empty", Login),
            ("logins without Hosts", Json($$"""{"AllowedLogins":["{{Login}}"]}"""),
                "Tailnet:Hosts is required when Tailnet:AllowedLogins is set", Login),
            ("logins with an empty Hosts list", Json($$"""{"AllowedLogins":["{{Login}}"],"Hosts":[]}"""),
                "Tailnet:Hosts is required when Tailnet:AllowedLogins is set", Login),

            // Layered: the binder would keep the list from appsettings.json and ignore the single value set over it.
            ("a single AllowedLogins value over the list (an Auth__Tailnet__AllowedLogins environment variable)",
                Layered(("Auth:Tailnet:AllowedLogins", "mallory@example.com")),
                "Tailnet:AllowedLogins has both a single value and list entries", "mallory@example.com"),
            ("a single Hosts value over the list", Layered(("Auth:Tailnet:Hosts", "other.example-tailnet.ts.net:8449")),
                "Tailnet:Hosts has both a single value and list entries", "other.example-tailnet.ts.net"),
            ("a single Tailnet value over its settings", Layered(("Auth:Tailnet", "tailnet-sign-in-disabled")),
                "Tailnet has both a single value and settings", "tailnet-sign-in-disabled"),

            // The binder reads every child as an entry, so an object or a named entry would become a list.
            ("AllowedLogins as an object", Json($$"""{"AllowedLogins":{"login":"{{Login}}"},"Hosts":["{{Host}}"]}"""),
                "Tailnet:AllowedLogins has an entry that is not a list index", Login),
            ("a host under a name (Auth__Tailnet__Hosts__main)", Settings(("Auth:Tailnet:AllowedLogins:0", Login), ("Auth:Tailnet:Hosts:main", Host)),
                "Tailnet:Hosts has an entry that is not a list index", Host)
        };

        foreach (var (label, configuration, expected, hidden) in malformed)
        {
            // Startup refuses the configuration.
            try
            {
                new ServiceCollection().AddGatewayAuth(configuration);
                errors.Add($"Startup accepted {label}");
            }
            catch (InvalidOperationException ex)
            {
                Check(ex.Message.Contains(expected, StringComparison.Ordinal), $"Startup error for {label} does not say '{expected}': {Redact(ex.Message, hidden)}");
                Check(hidden is null || !ex.Message.Contains(hidden, StringComparison.Ordinal), $"Startup error for {label} repeats the configured value");
            }

            // Reload: binding either fails (the gateway then fails closed) or the validator rejects the result.
            var section = configuration.GetSection(GatewayAuthOptions.SectionName);
            GatewayAuthOptions bound;
            try
            {
                bound = section.Get<GatewayAuthOptions>() ?? new GatewayAuthOptions();
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            var reload = new GatewayAuthOptionsValidator(bound.Enabled, bound.Jwt, section).Validate(null, bound);
            Check(reload.Failed && reload.FailureMessage?.Contains(expected, StringComparison.Ordinal) == true,
                $"Reload with {label} was not rejected with '{expected}': {Redact(reload.FailureMessage, hidden)}");
            Check(hidden is null || reload.FailureMessage?.Contains(hidden, StringComparison.Ordinal) != true, $"Reload error for {label} repeats the configured value");
        }

        // Shapes that leave tailnet sign-in off, or set it up, pass both checks.
        var accepted = new (string Label, IConfiguration Configuration)[]
        {
            ("no Tailnet section", Settings(("Auth:Enabled", "true"))),
            ("Tailnet: null", Json("null")),
            ("empty lists", Json("""{"AllowedLogins":[],"Hosts":[]}""")),
            ("Hosts without logins (off)", Json($$"""{"Hosts":["{{Host}}"]}""")),
            ("two logins and two hosts", Json($$"""{"AllowedLogins":["{{Login}}","bob@example.com"],"Hosts":["{{Host}}","gateway.example-tailnet.ts.net"]}""")),
            ("environment-style keys, as the hub sets them", Settings(("Auth:Tailnet:AllowedLogins:0", Login), ("Auth:Tailnet:Hosts:0", Host))),
            ("an environment variable over one list entry", Layered(("Auth:Tailnet:AllowedLogins:0", "bob@example.com"))),
            ("list indexes with a gap", Settings(("Auth:Tailnet:AllowedLogins:0", Login), ("Auth:Tailnet:AllowedLogins:5", "bob@example.com"), ("Auth:Tailnet:Hosts:0", Host)))
        };
        foreach (var (label, configuration) in accepted)
        {
            try
            {
                new ServiceCollection().AddGatewayAuth(configuration);
            }
            catch (InvalidOperationException ex)
            {
                errors.Add($"Startup rejected {label}: {ex.Message}");
            }

            var section = configuration.GetSection(GatewayAuthOptions.SectionName);
            var bound = section.Get<GatewayAuthOptions>() ?? new GatewayAuthOptions();
            var reload = new GatewayAuthOptionsValidator(bound.Enabled, bound.Jwt, section).Validate(null, bound);
            Check(reload.Succeeded, $"Reload rejected {label}: {reload.FailureMessage}");
        }

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Malformed Auth:Tailnet settings are rejected at startup and on reload, and valid ones pass" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }

    private static string? Redact(string? message, string? hidden) =>
        hidden is null ? message : message?.Replace(hidden, "<configured value>", StringComparison.Ordinal);
}
