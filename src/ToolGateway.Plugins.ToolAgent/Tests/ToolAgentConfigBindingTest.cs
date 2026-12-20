using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Binds <c>Plugins:ToolAgent</c> from real configuration sources (in-memory and JSON) through
/// <see cref="ToolAgentConfigRegistration.AddToolAgentConfig"/>, as the host does, and verifies that settings the
/// binder would drop or empty without an error become plugin configuration errors.
/// </summary>
public sealed class ToolAgentConfigBindingTest : IPluginTest<ToolAgentPlugin>
{
    private const string Section = "Plugins:ToolAgent";

    public string TestName => "tool-agent-config-binding";
    public string Description => "Reports MCP server settings that configuration binding would silently drop or turn into empty lists";
    public TestCategory Category => TestCategory.Unit;
    public string PluginName => ToolAgentPlugin.PluginName;

    public async Task<TestResult> RunAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        void Check(bool condition, string failure)
        {
            if (!condition) errors.Add(failure);
        }

        static bool Has(IReadOnlyList<string> found, string text) => found.Any(e => e.Contains(text, StringComparison.Ordinal));

        // --- An unknown Transport would drop the whole server --------------------
        var unknownTransport = Bind(new()
        {
            [Key(0, "Name")] = "remote",
            [Key(0, "Transport")] = "StreamableHttp",
            [Key(0, "Url")] = "https://mcp.example.com/mcp"
        });
        var unknownErrors = ToolAgentConfigValidator.Validate(unknownTransport);
        Check(Has(unknownErrors, "McpServers['remote']: Transport 'StreamableHttp' must be one of Stdio, Http"),
            $"Unknown Transport not reported: [{string.Join("; ", unknownErrors)}]");
        var plugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
        await plugin.InitializeAsync(unknownTransport, ct);
        Check(plugin.Status == PluginStatus.Error, $"A server dropped for its Transport left the plugin {plugin.Status}");

        // --- Single values where lists or objects belong would bind as empty ----
        var scalars = Bind(new()
        {
            [Key(0, "Name")] = "time",
            [Key(0, "Command")] = "mcp-server-time",
            [Key(0, "IncludeTools")] = "get_current_time",
            [Key(1, "Name")] = "files",
            [Key(1, "Command")] = "mcp-server-files",
            [Key(1, "ExcludeTools")] = "delete_file",
            [Key(1, "Arguments")] = "--root=C:/data",
            [Key(1, "Environment")] = "FILES_TOKEN=secret-value"
        });
        var scalarErrors = ToolAgentConfigValidator.Validate(scalars);
        Check(Has(scalarErrors, "McpServers['time']: IncludeTools must be a list"),
            $"Scalar IncludeTools not reported (it would expose every tool): [{string.Join("; ", scalarErrors)}]");
        Check(Has(scalarErrors, "McpServers['files']: ExcludeTools must be a list"), "Scalar ExcludeTools not reported");
        Check(Has(scalarErrors, "McpServers['files']: Arguments must be a list"), "Scalar Arguments not reported");
        Check(Has(scalarErrors, "McpServers['files']: Environment must be an object"), "Scalar Environment not reported");
        Check(!Has(scalarErrors, "secret-value"), "An error message echoed a value that may be a secret");

        // --- List elements that are objects bind as nothing ------------------------
        var objectElements = Bind(new()
        {
            [Key(0, "Name")] = "time",
            [Key(0, "Command")] = "mcp-server-time",
            [Key(0, "IncludeTools:0:Name")] = "get_current_time",
            [Key(1, "Name")] = "files",
            [Key(1, "Command")] = "mcp-server-files",
            [Key(1, "ExcludeTools:0")] = "read_file",
            [Key(1, "ExcludeTools:1:Name")] = "delete_file",
            [Key(1, "Headers:Authorization:Scheme")] = "Bearer"
        });
        var objectErrors = ToolAgentConfigValidator.Validate(objectElements);
        Check(Has(objectErrors, "McpServers['time']: IncludeTools entries must be single values"),
            $"An include filter of objects (bound as empty, so unrestricted) was not reported: [{string.Join("; ", objectErrors)}]");
        Check(Has(objectErrors, "McpServers['files']: ExcludeTools entries must be single values"), "An object ExcludeTools entry was not reported");
        Check(Has(objectErrors, "McpServers['files']: Headers values must be single values"), "An object Headers value was not reported");
        var objectPlugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
        await objectPlugin.InitializeAsync(objectElements, ct);
        Check(objectPlugin.Status == PluginStatus.Error, $"An include filter of objects left the plugin {objectPlugin.Status}");

        var jsonObjects = BindJson("""
            {"Plugins":{"ToolAgent":{"McpServers":[{"Name":"time","Command":"mcp-server-time","IncludeTools":[{"Name":"get_current_time"}]}]}}}
            """);
        Check(Has(ToolAgentConfigValidator.Validate(jsonObjects), "McpServers['time']: IncludeTools entries must be single values"),
            "A JSON include filter of objects was not reported");

        var badEnabled = Bind(new() { [Key(0, "Name")] = "time", [Key(0, "Command")] = "x", [Key(0, "Enabled")] = "yes" });
        Check(Has(ToolAgentConfigValidator.Validate(badEnabled), "McpServers['time']: Enabled 'yes' must be true or false"),
            "A non-boolean Enabled (which drops the server) was not reported");

        // --- A top-level value the binder cannot convert ---------------------------
        // The host resolves these options before plugins initialize, so a throw here would stop the whole gateway.
        ToolAgentConfig? disabledMalformed = null;
        try
        {
            disabledMalformed = Bind(new() { [$"{Section}:Enabled"] = "false", [$"{Section}:HealthCheckTimeoutSeconds"] = "3s" });
        }
        catch (Exception ex)
        {
            errors.Add($"Resolving the options threw {ex.GetType().Name} for a malformed top-level value: {ex.Message}");
        }

        if (disabledMalformed is not null)
        {
            Check(!disabledMalformed.Enabled, "A disabled plugin with a malformed setting was enabled");
            Check(Has(ToolAgentConfigValidator.Validate(disabledMalformed), "HealthCheckTimeoutSeconds"),
                "The malformed HealthCheckTimeoutSeconds was not reported");
        }

        ToolAgentConfig? enabledMalformed = null;
        try
        {
            enabledMalformed = Bind(new() { [$"{Section}:ToolCallTimeoutSeconds"] = "sixty" });
        }
        catch (Exception ex)
        {
            errors.Add($"Resolving the options threw {ex.GetType().Name} for a malformed ToolCallTimeoutSeconds: {ex.Message}");
        }

        if (enabledMalformed is not null)
        {
            var malformedPlugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
            await malformedPlugin.InitializeAsync(enabledMalformed, ct);
            Check(malformedPlugin.Status == PluginStatus.Error && Has(ToolAgentConfigValidator.Validate(enabledMalformed), "ToolCallTimeoutSeconds"),
                $"A malformed ToolCallTimeoutSeconds left the plugin {malformedPlugin.Status} without naming the setting");
        }

        var scalarServers = Bind(new() { [$"{Section}:McpServers"] = "time" });
        Check(Has(ToolAgentConfigValidator.Validate(scalarServers), "McpServers must be a list"), "A scalar McpServers was not reported");

        // --- Valid settings bind as configured and pass ---------------------------
        var valid = Bind(new()
        {
            [Key(0, "Name")] = "time",
            [Key(0, "Transport")] = "stdio",
            [Key(0, "Command")] = "mcp-server-time",
            [Key(0, "Arguments:0")] = "--local-timezone=UTC",
            [Key(0, "IncludeTools:0")] = "get_current_time",
            [Key(1, "Name")] = "remote",
            [Key(1, "Transport")] = "http",
            [Key(1, "Url")] = "https://mcp.example.com/mcp",
            [Key(1, "Headers:Authorization")] = "Bearer token",
            [Key(2, "Name")] = "draft",
            [Key(2, "Enabled")] = "false",
            [Key(2, "Transport")] = "StreamableHttp" // disabled entries are ignored, like every other setting of theirs
        });
        var validErrors = ToolAgentConfigValidator.Validate(valid);
        Check(validErrors.Count == 0, $"Valid settings reported errors: [{string.Join("; ", validErrors)}]");
        Check(valid.McpServers.Count >= 2 && valid.McpServers[0].IncludeTools.SequenceEqual(["get_current_time"]) &&
              valid.McpServers[1].Transport == McpTransportKind.Http,
            "Valid settings did not bind as configured");

        // --- JSON, as appsettings.json produces it (an empty array arrives as "") --
        var json = BindJson("""
            {"Plugins":{"ToolAgent":{"McpServers":[
              {"Name":"time","Command":"mcp-server-time","Arguments":[],"IncludeTools":["get_current_time"]},
              {"Name":"scalar","Command":"mcp-server-time","IncludeTools":"get_current_time"}
            ]}}}
            """);
        var jsonErrors = ToolAgentConfigValidator.Validate(json);
        Check(jsonErrors.Count == 1 && Has(jsonErrors, "McpServers['scalar']: IncludeTools must be a list"),
            $"JSON binding errors were [{string.Join("; ", jsonErrors)}], expected only the scalar IncludeTools");

        // --- Any other entry the binder dropped is caught by the count ------------
        var raw = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [Key(0, "Name")] = "a",
            [Key(0, "Command")] = "x",
            [Key(1, "Name")] = "b",
            [Key(1, "Command")] = "y"
        }).Build().GetSection(Section);
        var oneBound = new ToolAgentConfig { McpServers = [new McpServerConfig { Name = "a", Command = "x" }] };
        Check(Has(ToolAgentConfigValidator.ValidateBinding(raw, oneBound), "2 enabled server entries are configured but 1 could be read"),
            "A server entry missing after binding was not reported");

        // ... and so are filter entries that did not survive binding.
        var rawFilters = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [Key(0, "Name")] = "a",
            [Key(0, "Command")] = "x",
            [Key(0, "IncludeTools:0")] = "read",
            [Key(0, "IncludeTools:1")] = "write"
        }).Build().GetSection(Section);
        var lostFilter = new ToolAgentConfig { McpServers = [new McpServerConfig { Name = "a", Command = "x", IncludeTools = ["read"] }] };
        Check(Has(ToolAgentConfigValidator.ValidateBinding(rawFilters, lostFilter), "McpServers['a']: IncludeTools has 2 entries configured but 1 could be read"),
            "An include filter entry missing after binding was not reported");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Settings that binding would drop or empty are reported as configuration errors" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    private static string Key(int server, string property) => $"{Section}:McpServers:{server}:{property}";

    private static ToolAgentConfig Bind(Dictionary<string, string?> values) =>
        Resolve(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    private static ToolAgentConfig BindJson(string json) =>
        Resolve(new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build());

    // The registration the host uses, so the test covers its wiring as well as the checks.
    private static ToolAgentConfig Resolve(IConfiguration configuration)
    {
        using var services = new ServiceCollection().AddToolAgentConfig(configuration.GetSection(Section)).BuildServiceProvider();
        return services.GetRequiredService<IOptions<ToolAgentConfig>>().Value;
    }
}
