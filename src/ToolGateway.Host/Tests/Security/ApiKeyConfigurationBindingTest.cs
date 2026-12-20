using System.Diagnostics;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Security;
using ToolGateway.Host.Services;

namespace ToolGateway.Host.Tests.Security;

/// <summary>
/// Checks that <c>Auth:ApiKeys</c> configuration the binder cannot read (a non-boolean <c>Enabled</c>, an invalid
/// <c>ExpiresAt</c>, an entry that is a single value, or the whole list given as one value) stops startup and is
/// rejected on reload, instead of being dropped without an error, and that the messages name the entry without
/// repeating its values.
/// </summary>
public sealed class ApiKeyConfigurationBindingTest : IPluginTest<ProxyGatewayMarker>
{
    public string TestName => "auth-api-key-config-binding";
    public string Description => "Rejects API key entries the configuration binder cannot read, and entries that share a KeyHash, at startup and on reload";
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
        var plaintextKey = ApiKeyHasher.GenerateKey();

        // Each entry gets its own key's hash, as independent clients do; a case can override KeyHash through extra.
        Dictionary<string, string?> Entry(int index, string name, params (string Key, string Value)[] extra)
        {
            var settings = new Dictionary<string, string?>
            {
                [$"Auth:ApiKeys:{index}:Name"] = name,
                [$"Auth:ApiKeys:{index}:KeyHash"] = ApiKeyHasher.Hash(ApiKeyHasher.GenerateKey()),
                [$"Auth:ApiKeys:{index}:Scopes:0"] = GatewayScopes.Chat
            };
            foreach (var (key, value) in extra)
                settings[$"Auth:ApiKeys:{index}:{key}"] = value;
            return settings;
        }

        Dictionary<string, string?> Merge(params Dictionary<string, string?>[] parts) =>
            parts.SelectMany(p => p).ToDictionary(p => p.Key, p => p.Value);

        // The whole list as one value, as a JSON array in a single Auth__ApiKeys environment variable gives it.
        var listAsOneValue = $$"""[{"Name":"env-client","KeyHash":"{{hash}}","Scopes":["chat"]}]""";

        var unreadable = new (string Label, Dictionary<string, string?> Settings, string Expected, string Hidden)[]
        {
            ("an invalid ExpiresAt", Entry(0, "client-a", ("ExpiresAt", "not-a-date")), "ApiKeys[0] ('client-a')", "not-a-date"),
            ("a non-boolean Enabled", Entry(0, "client-a", ("Enabled", "maybe")), "ApiKeys[0] ('client-a')", "maybe"),
            ("an unreadable second entry", Merge(Entry(0, "client-a"), Entry(1, "client-b", ("Enabled", "yes please"))), "ApiKeys[1] ('client-b')", "yes please"),
            ("a single value instead of an object", new() { ["Auth:ApiKeys:0"] = plaintextKey }, "ApiKeys[0]", plaintextKey),
            ("the whole list as one value", new() { ["Auth:ApiKeys"] = listAsOneValue }, "ApiKeys is a single value", hash)
        };

        foreach (var (label, settings, expected, hidden) in unreadable)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

            // Startup: AddGatewayAuth refuses the configuration and names the entry.
            try
            {
                new ServiceCollection().AddGatewayAuth(configuration);
                errors.Add($"Startup accepted {label}");
            }
            catch (InvalidOperationException ex)
            {
                Check(ex.Message.Contains(expected, StringComparison.Ordinal),
                    $"Startup error for {label} does not name {expected}: {Redact(ex.Message, hidden)}");
                Check(!ex.Message.Contains(hidden, StringComparison.Ordinal), $"Startup error for {label} repeats the configured value");
            }

            // Reload: the validator reads the live section and rejects options that lost the entry while binding.
            var section = configuration.GetSection(GatewayAuthOptions.SectionName);
            var bound = section.Get<GatewayAuthOptions>() ?? new GatewayAuthOptions();
            var apiKeys = section.GetSection(nameof(GatewayAuthOptions.ApiKeys));
            var configured = apiKeys.GetChildren().Count() + (string.IsNullOrWhiteSpace(apiKeys.Value) ? 0 : 1);
            Check(bound.ApiKeys.Count < configured, $"The binder kept every entry for {label}; the case no longer exercises a dropped entry");

            var reload = new GatewayAuthOptionsValidator(true, null, section).Validate(null, bound);
            Check(reload.Failed && reload.FailureMessage?.Contains(expected, StringComparison.Ordinal) == true,
                $"Reload with {label} was not rejected naming {expected}: {Redact(reload.FailureMessage, hidden)}");
            Check(reload.FailureMessage?.Contains(hidden, StringComparison.Ordinal) != true, $"Reload error for {label} repeats the configured value");
        }

        // Two entries with the same KeyHash are one key: only the first would ever match, so the second entry's
        // name, scopes, enabled flag, and expiry would never apply. Startup and reload reject it.
        var sharedHash = ApiKeyHasher.Hash(ApiKeyHasher.GenerateKey());
        var duplicate = new ConfigurationBuilder().AddInMemoryCollection(Merge(
            Entry(0, "client-a", ("KeyHash", sharedHash), ("Enabled", "false")),
            Entry(1, "client-b", ("KeyHash", sharedHash)))).Build();
        const string duplicateError = "ApiKeys['client-b']: KeyHash is the same as another entry's";
        try
        {
            new ServiceCollection().AddGatewayAuth(duplicate);
            errors.Add("Startup accepted two entries with the same KeyHash");
        }
        catch (InvalidOperationException ex)
        {
            Check(ex.Message.Contains(duplicateError, StringComparison.Ordinal), $"Startup error for a shared KeyHash does not name the second entry: {Redact(ex.Message, sharedHash)}");
            Check(!ex.Message.Contains(sharedHash, StringComparison.Ordinal), "Startup error for a shared KeyHash repeats the hash");
        }

        var duplicateSection = duplicate.GetSection(GatewayAuthOptions.SectionName);
        var duplicateReload = new GatewayAuthOptionsValidator(true, null, duplicateSection)
            .Validate(null, duplicateSection.Get<GatewayAuthOptions>() ?? new GatewayAuthOptions());
        Check(duplicateReload.Failed && duplicateReload.FailureMessage?.Contains(duplicateError, StringComparison.Ordinal) == true,
            $"Reload with a shared KeyHash was not rejected naming the second entry: {Redact(duplicateReload.FailureMessage, sharedHash)}");

        // Valid typed values still bind and pass both checks.
        var valid = new ConfigurationBuilder().AddInMemoryCollection(Merge(
            Entry(0, "client-a", ("Enabled", "false"), ("ExpiresAt", "2030-01-01T00:00:00Z")),
            Entry(1, "client-b", ("Enabled", "True")))).Build();
        try
        {
            new ServiceCollection().AddGatewayAuth(valid);
        }
        catch (InvalidOperationException ex)
        {
            errors.Add($"Startup rejected valid typed values: {ex.Message}");
        }

        var validSection = valid.GetSection(GatewayAuthOptions.SectionName);
        var validBound = validSection.Get<GatewayAuthOptions>() ?? new GatewayAuthOptions();
        Check(validBound.ApiKeys.Count == 2, $"Valid entries bound {validBound.ApiKeys.Count} of 2");
        Check(new GatewayAuthOptionsValidator(true, null, validSection).Validate(null, validBound).Succeeded,
            "Reload validation rejected valid typed values");

        sw.Stop();
        return Task.FromResult(new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Unreadable API key entries stop startup and are rejected on reload" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors)));
    }

    private static string? Redact(string? message, string hidden) =>
        message?.Replace(hidden, "<configured value>", StringComparison.Ordinal);
}
