using System.Diagnostics;
using System.Text;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Runs a table of malformed <c>Auth</c> shapes through startup (<see cref="GatewayAuthExtensions.AddGatewayAuth"/>)
/// and reload (the options validator with the live section). Explicit nulls for flags, lists or objects where a single
/// value belongs, objects or lists given as one string, and values the binder cannot convert must all be rejected,
/// including in an API key entry whose count matches, without repeating the configured value. Shapes that mean "not
/// set" (null JWT settings, an empty key list, a null ExpiresAt) must still pass.
/// </summary>
public sealed class AuthConfigurationShapeTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-config-shape";
    public string Description => "Rejects malformed Auth shapes (nulls for flags, lists or objects for values, objects given as one string) at startup and on reload";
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

        var hash = ApiKeyHasher.Hash(ApiKeyHasher.GenerateKey());
        string Key(string extra) => "{\"Name\":\"client-a\",\"KeyHash\":\"" + hash + "\",\"Scopes\":[\"chat\"]" + extra + "}";
        IConfiguration Json(string json) => new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();
        IConfiguration Settings(string key, string value) =>
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

        var malformed = new (string Label, IConfiguration Configuration, string Expected, string? Hidden)[]
        {
            ("Enabled: null", Json("""{"Auth":{"Enabled":null}}"""), "Enabled is empty", null),
            ("Enabled: [false]", Json("""{"Auth":{"Enabled":[false]}}"""), "Enabled must be a single value", null),
            ("Enabled: an object", Json("""{"Auth":{"Enabled":{"value":false}}}"""), "Enabled must be a single value", null),
            ("Enabled: not true or false", Json("""{"Auth":{"Enabled":"sometimes"}}"""), "Enabled must be true or false", "sometimes"),
            ("TrustLoopbackForInternal: null", Json("""{"Auth":{"TrustLoopbackForInternal":null}}"""), "TrustLoopbackForInternal is empty", null),
            ("Jwt:RequireHttpsMetadata: null",
                Json("""{"Auth":{"Jwt":{"Authority":"https://idp.example/","Audience":"toolgateway","RequireHttpsMetadata":null}}}"""),
                "Jwt:RequireHttpsMetadata is empty", null),
            ("Jwt:Authority: a list", Json("""{"Auth":{"Jwt":{"Authority":["https://idp.example/"],"Audience":"toolgateway"}}}"""),
                "Jwt:Authority must be a single value", "idp.example"),
            ("Jwt as one string (an Auth__Jwt environment variable)",
                Settings("Auth:Jwt", """{"Authority":"https://idp.example/","Audience":"toolgateway"}"""), "Jwt is a single value rather than an object", "idp.example"),
            ("the Auth section as one string", Settings("Auth", """{"Enabled":false}"""), "Auth is a single value rather than an object", null),
            ("an entry's Enabled: [false], with matching counts", Json($$$"""{"Auth":{"ApiKeys":[{{{Key(",\"Enabled\":[false]")}}}]}}"""),
                "ApiKeys[0] ('client-a'): Enabled must be a single value", hash),
            ("an entry's Enabled: null", Json($$$"""{"Auth":{"ApiKeys":[{{{Key(",\"Enabled\":null")}}}]}}"""),
                "ApiKeys[0] ('client-a'): Enabled is empty", hash),
            ("an entry's Scopes as one string", Json($$$"""{"Auth":{"ApiKeys":[{"Name":"client-a","KeyHash":"{{{hash}}}","Scopes":"chat"}]}}"""),
                "ApiKeys[0] ('client-a'): Scopes is a single value rather than a list", hash),
            ("an entry's scope as an object", Json($$$"""{"Auth":{"ApiKeys":[{"Name":"client-a","KeyHash":"{{{hash}}}","Scopes":[{"name":"chat"}]}]}}"""),
                "ApiKeys[0] ('client-a'): Scopes[0] must be a single value", hash),
            ("an entry's ExpiresAt: a list", Json($$$"""{"Auth":{"ApiKeys":[{{{Key(",\"ExpiresAt\":[\"2030-01-01T00:00:00Z\"]")}}}]}}"""),
                "ApiKeys[0] ('client-a'): ExpiresAt must be a single value", hash)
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

        // Shapes that mean "not set" still pass both checks: the shipped Jwt nulls and empty key list, a null Jwt,
        // and an entry with a null ExpiresAt.
        var accepted = new (string Label, IConfiguration Configuration)[]
        {
            ("the shipped defaults", Json("""{"Auth":{"Enabled":true,"TrustLoopbackForInternal":true,"ApiKeys":[],"Jwt":{"Authority":null,"Audience":null,"RequireHttpsMetadata":true}}}""")),
            ("Jwt: null", Json("""{"Auth":{"Jwt":null}}""")),
            ("an entry with ExpiresAt: null", Json($$$"""{"Auth":{"ApiKeys":[{{{Key(",\"Enabled\":false,\"ExpiresAt\":null")}}}]}}"""))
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
            errors.Count == 0 ? "Malformed Auth shapes are rejected at startup and on reload, and unset values still pass" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }

    private static string? Redact(string? message, string? hidden) =>
        hidden is null ? message : message?.Replace(hidden, "<configured value>", StringComparison.Ordinal);
}
