using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// Binds <c>Plugins:ToolAgent</c> from real configuration sources (in-memory and JSON) through
/// <see cref="ToolAgentConfigRegistration.AddToolAgentConfig"/>, as the host does, and verifies with a table of
/// malformed shapes that anything the binder would drop, empty, misread, or ignore becomes a plugin configuration
/// error, while valid settings bind as configured.
/// </summary>
public sealed class ToolAgentConfigBindingTest : IPluginTest<ToolAgentPlugin>
{
    private const string Section = "Plugins:ToolAgent";
    private const string SecretValue = "secret-value";

    public string TestName => "tool-agent-config-binding";
    public string Description => "Reports every Tool Agent setting whose shape configuration binding would drop, empty, misread, or ignore";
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

        // --- Malformed shapes: each is reported and fails the plugin, and resolving the options never throws ----
        var cases = MalformedShapes().Select(c => (c.Description, Resolve: (Func<ToolAgentConfig>)(() => Bind(c.Values)), c.Expected))
            .Concat(MalformedJson().Select(c => (c.Description, Resolve: (Func<ToolAgentConfig>)(() => BindJson(c.Json)), c.Expected)));
        foreach (var (description, resolve, expected) in cases)
        {
            ToolAgentConfig config;
            try
            {
                config = resolve();
            }
            catch (Exception ex)
            {
                errors.Add($"{description}: resolving the options threw {ex.GetType().Name}: {ex.Message}");
                continue;
            }

            var found = ToolAgentConfigValidator.Validate(config);
            Check(Has(found, expected), $"{description}: expected an error containing \"{expected}\", got [{string.Join("; ", found)}]");
            Check(!Has(found, SecretValue), $"{description}: an error echoed a value that may be a secret");
            var plugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
            await plugin.InitializeAsync(config, ct);
            Check(plugin.Status == PluginStatus.Error, $"{description}: the plugin was left {plugin.Status}");
        }

        // --- Valid settings bind as configured and pass -------------------------------------------------------
        var valid = Bind(new()
        {
            [Key(0, "Name")] = "time",
            [Key(0, "Transport")] = "stdio",
            [Key(0, "Command")] = "mcp-server-time",
            [Key(0, "Arguments:0")] = "--local-timezone=UTC",
            [Key(0, "includetools:0")] = "get_current_time", // keys are case-insensitive, as for the binder
            [Key(1, "Name")] = "remote",
            [Key(1, "Transport")] = "http",
            [Key(1, "Url")] = "https://mcp.example.com/mcp",
            [Key(1, "Headers:Authorization")] = "Bearer token",
            [Key(2, "Name")] = "draft", // switched off, so only its Enabled flag is checked
            [Key(2, "Enabled")] = "false",
            [Key(2, "Transport")] = "StreamableHttp",
            [Key(2, "Unknown:0")] = "anything",
            [$"{Section}:Agent:InferenceBaseUrl"] = "http://localhost:5256/v1",
            [$"{Section}:Agent:Models:0:Id"] = "local-agent",
            [$"{Section}:Agent:Models:0:InferenceModel"] = "ollama/gpt-oss:20b",
            [$"{Section}:Agent:Models:0:MaxToolRounds"] = "3",
            [$"{Section}:Agent:DefaultModelId"] = "local-agent",
            [$"{Section}:Agent:AlwaysIncludeTools:0"] = "time__get_current_time",
            [$"{Section}:Agent:StreamKeepAliveInterval"] = "00:00:10",
            [$"{Section}:Agent:ToolRoundTemperature"] = "0.5",
            [$"{Section}:Agent:MaxModelCalls"] = "4",
            [$"{Section}:Agent:RequestTimeoutSeconds"] = "120"
        });
        var validErrors = ToolAgentConfigValidator.Validate(valid);
        Check(validErrors.Count == 0, $"Valid in-memory settings reported errors: [{string.Join("; ", validErrors)}]");
        Check(valid.McpServers.Count >= 2 && valid.McpServers[0].IncludeTools.SequenceEqual(["get_current_time"]) &&
              valid.McpServers[1].Transport == McpTransportKind.Http && valid.McpServers[1].Headers["Authorization"] == "Bearer token",
            "Valid in-memory settings did not bind as configured");
        Check(valid.Agent is { StreamKeepAliveInterval.TotalSeconds: 10, ToolRoundTemperature: 0.5, DefaultModelId: "local-agent", MaxModelCalls: 4, RequestTimeoutSeconds: 120 } &&
              valid.Agent.Models is [{ Id: "local-agent", MaxToolRounds: 3 }] && valid.Agent.AlwaysIncludeTools.SequenceEqual(["time__get_current_time"]),
            "Valid agent settings did not bind as configured");

        var validJson = BindJson("""
            {"Plugins":{"ToolAgent":{"enabled":true,"ToolCallTimeoutSeconds":30,"McpServers":[
              {"name":"time","command":"mcp-server-time","arguments":[],"includeTools":["get_current_time"]},
              {"Name":"remote","Transport":"Http","Url":"https://mcp.example.com/mcp","Headers":{"Authorization":"Bearer token"}},
              {"Name":"draft","Enabled":false,"Transport":"StreamableHttp","Unknown":1}
            ],"Agent":{"Models":[{"Id":"local-agent","InferenceModel":"ollama/gpt-oss:20b","MaxToolRounds":3}],
              "DefaultModelId":"local-agent","StreamKeepAliveInterval":"00:00:10","ToolRoundTemperature":0.5,
              "MaxModelCalls":4,"RequestTimeoutSeconds":120}}}}
            """);
        var validJsonErrors = ToolAgentConfigValidator.Validate(validJson);
        Check(validJsonErrors.Count == 0, $"Valid JSON settings reported errors: [{string.Join("; ", validJsonErrors)}]");
        Check(validJson.ToolCallTimeoutSeconds == 30 && validJson.McpServers.Count == 2 &&
              validJson.McpServers[0].IncludeTools.SequenceEqual(["get_current_time"]) && validJson.McpServers[0].Arguments.Count == 0,
            "Valid JSON settings did not bind as configured");
        Check(validJson.Agent is { StreamKeepAliveInterval.TotalSeconds: 10, ToolRoundTemperature: 0.5, MaxModelCalls: 4, RequestTimeoutSeconds: 120 } &&
              validJson.Agent.Models is [{ Id: "local-agent", MaxToolRounds: 3 }],
            "Valid JSON agent settings did not bind as configured");
        var validPlugin = new ToolAgentPlugin(NullLogger<ToolAgentPlugin>.Instance);
        await validPlugin.InitializeAsync(validJson, ct);
        Check(validPlugin.Status == PluginStatus.Ready, $"Valid settings left the plugin {validPlugin.Status}");

        // --- A disabled plugin with a value the binder cannot convert stays disabled --------------------------
        // The host resolves these options before plugins initialize, so a throw here would stop the whole gateway.
        ToolAgentConfig? disabledMalformed = null;
        try
        {
            disabledMalformed = Bind(new() { [$"{Section}:Enabled"] = "false", [$"{Section}:HealthCheckTimeoutSeconds"] = "3s" });
        }
        catch (Exception ex)
        {
            errors.Add($"Resolving the options threw {ex.GetType().Name} for a disabled plugin's malformed value: {ex.Message}");
        }

        if (disabledMalformed is not null)
        {
            Check(!disabledMalformed.Enabled, "A disabled plugin with a malformed setting was enabled");
            Check(Has(ToolAgentConfigValidator.Validate(disabledMalformed), "HealthCheckTimeoutSeconds"),
                "The disabled plugin's malformed HealthCheckTimeoutSeconds was not recorded");
        }

        // --- A disabled agent with a value the binder cannot convert ------------------------------------------
        // Its settings are never read, so the host starts, the plugin and the tools API keep working, and the
        // problem is logged as a warning.
        ToolAgentConfig? disabledAgent = null;
        try
        {
            disabledAgent = BindJson("""
                {"Plugins":{"ToolAgent":{"McpServers":[{"Name":"time","Command":"mcp-server-time"}],
                  "Agent":{"Enabled":false,"StreamKeepAliveInterval":"10s"}}}}
                """);
        }
        catch (Exception ex)
        {
            errors.Add($"Resolving the options threw {ex.GetType().Name} for a disabled agent's malformed value: {ex.Message}");
        }

        if (disabledAgent is not null)
        {
            var disabledAgentErrors = ToolAgentConfigValidator.Validate(disabledAgent);
            Check(disabledAgentErrors.Count == 0, $"A disabled agent's malformed value failed the configuration: [{string.Join("; ", disabledAgentErrors)}]");
            Check(!disabledAgent.Agent.Enabled && disabledAgent.McpServers is [{ Name: "time" }],
                "With a disabled agent's malformed value, the agent was on or the MCP servers did not bind");
            var logger = new ListLogger<ToolAgentPlugin>();
            var agentOffPlugin = new ToolAgentPlugin(logger);
            await agentOffPlugin.InitializeAsync(disabledAgent, ct);
            Check(agentOffPlugin.Status == PluginStatus.Ready,
                $"A disabled agent's malformed value left the plugin {agentOffPlugin.Status}, so the tools API would answer 503");
            Check(logger.Entries.Any(e => e.Level == LogLevel.Warning &&
                                          e.Message.Contains("Agent.StreamKeepAliveInterval: '10s' must be a time span", StringComparison.Ordinal)),
                $"The disabled agent's malformed value was not reported as a warning: [{string.Join(" | ", logger.Entries.Select(e => $"{e.Level}: {e.Message}"))}]");
        }

        // --- Backstop: entries that did not survive binding are caught by the counts --------------------------
        var raw = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [Key(0, "Name")] = "a",
            [Key(0, "Command")] = "x",
            [Key(0, "IncludeTools:0")] = "read",
            [Key(0, "IncludeTools:1")] = "write",
            [Key(1, "Name")] = "b",
            [Key(1, "Command")] = "y"
        }).Build().GetSection(Section);
        var oneServer = new ToolAgentConfig { McpServers = [new McpServerConfig { Name = "a", Command = "x", IncludeTools = ["read", "write"] }] };
        Check(Has(ToolAgentConfigValidator.ValidateBinding(raw, oneServer), "2 enabled server entries are configured but 1 could be read"),
            "A server entry missing after binding was not reported");
        var lostFilter = new ToolAgentConfig
        {
            McpServers = [new McpServerConfig { Name = "a", Command = "x", IncludeTools = ["read"] }, new McpServerConfig { Name = "b", Command = "y" }]
        };
        Check(Has(ToolAgentConfigValidator.ValidateBinding(raw, lostFilter), "McpServers['a']: IncludeTools has 2 entries configured but 1 could be read"),
            "An include filter entry missing after binding was not reported");

        var rawAgent = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{Section}:Agent:Models:0:Id"] = "small",
            [$"{Section}:Agent:Models:0:InferenceModel"] = "a",
            [$"{Section}:Agent:Models:1:Id"] = "large",
            [$"{Section}:Agent:Models:1:InferenceModel"] = "b",
            [$"{Section}:Agent:AlwaysIncludeTools:0"] = "time__get_current_time"
        }).Build().GetSection(Section);
        var lostModel = new ToolAgentConfig
        {
            Agent = new() { Models = [new() { Id = "small", InferenceModel = "a" }], AlwaysIncludeTools = ["time__get_current_time"] }
        };
        Check(Has(ToolAgentConfigValidator.ValidateBinding(rawAgent, lostModel), "Agent.Models: 2 entries are configured but 1 could be read"),
            "A model entry missing after binding was not reported");
        var lostTool = new ToolAgentConfig { Agent = new() { Models = [new() { Id = "small", InferenceModel = "a" }, new() { Id = "large", InferenceModel = "b" }] } };
        Check(Has(ToolAgentConfigValidator.ValidateBinding(rawAgent, lostTool), "Agent.AlwaysIncludeTools: 1 entries are configured but 0 could be read"),
            "An always-included tool missing after binding was not reported");
        var switchedOff = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{Section}:Agent:Enabled"] = "false",
            [$"{Section}:Agent:Models:0:Id"] = "small",
            [$"{Section}:Agent:Models:1:Id"] = "large"
        }).Build().GetSection(Section);
        Check(ToolAgentConfigValidator.ValidateBinding(switchedOff, new ToolAgentConfig { Agent = new() { Enabled = false } }).Count == 0,
            "A switched-off agent, which is not bound, was compared with its configured models");

        sw.Stop();
        return new TestResult(errors.Count == 0, TestName, PluginName, Category,
            errors.Count == 0 ? "Every malformed shape is a configuration error, and valid settings bind as configured" : $"{errors.Count} check(s) failed",
            sw.Elapsed, errors.Count == 0 ? null : string.Join("\n", errors));
    }

    // One malformed setting per case, on top of an otherwise valid stdio or http server where one is needed.
    private static IEnumerable<(string Description, Dictionary<string, string?> Values, string Expected)> MalformedShapes()
    {
        static Dictionary<string, string?> Plugin(params (string Key, string? Value)[] values) =>
            values.ToDictionary(v => $"{Section}:{v.Key}", v => v.Value);

        static Dictionary<string, string?> Stdio(params (string Property, string? Value)[] values) =>
            With(new() { [Key(0, "Name")] = "time", [Key(0, "Command")] = "mcp-server-time" }, values);

        static Dictionary<string, string?> Http(params (string Property, string? Value)[] values) =>
            With(new() { [Key(0, "Name")] = "remote", [Key(0, "Transport")] = "Http", [Key(0, "Url")] = "https://mcp.example.com/mcp" }, values);

        static Dictionary<string, string?> With(Dictionary<string, string?> values, (string Property, string? Value)[] extra)
        {
            foreach (var (property, value) in extra)
                values[Key(0, property)] = value;
            return values;
        }

        yield return ("the section as a single value", new Dictionary<string, string?> { [Section] = "on" }, $"{Section}: must be an object of Tool Agent settings");
        yield return ("plugin Enabled as a list", Plugin(("Enabled:0", "false")), "Enabled: must be a single value");
        yield return ("plugin timeout as a list", Plugin(("ToolCallTimeoutSeconds:0", "5")), "ToolCallTimeoutSeconds: must be a single value");
        yield return ("plugin timeout not a number", Plugin(("HealthCheckTimeoutSeconds", "3s")), "HealthCheckTimeoutSeconds: '3s' must be a whole number");
        yield return ("unknown plugin setting", Plugin(("ToolCallTimeout", "5")), "ToolCallTimeout: unknown setting");
        yield return ("McpServers as a single value", Plugin(("McpServers", "time")), "McpServers: must be a list, not a single value");
        yield return ("McpServers as an object keyed by name", Plugin(("McpServers:time:Command", "mcp-server-time")), "McpServers: must be a list (keys 0, 1, 2, ...)");
        yield return ("server entry as a single value", Plugin(("McpServers:0", "time")), "McpServers[0]: must be an object, not a single value");
        yield return ("server Enabled as a list", Stdio(("Enabled:0", "false")), "McpServers['time'].Enabled: must be a single value");
        yield return ("server Enabled not a boolean", Stdio(("Enabled", "yes")), "McpServers['time'].Enabled: 'yes' must be true or false");
        yield return ("Transport as an object",
            Plugin(("McpServers:0:Name", "remote"), ("McpServers:0:Url", "https://mcp.example.com/mcp"), ("McpServers:0:Transport:Kind", "Http")),
            "McpServers['remote'].Transport: must be a single value");
        yield return ("unknown Transport", Http(("Transport", "StreamableHttp")), "McpServers['remote'].Transport: 'StreamableHttp' must be one of Stdio, Http");
        yield return ("IncludeTools as a single value", Stdio(("IncludeTools", "get_current_time")), "McpServers['time'].IncludeTools: must be a list, not a single value");
        yield return ("ExcludeTools as an object", Stdio(("ExcludeTools:delete_file", "true")), "McpServers['time'].ExcludeTools: must be a list (keys 0, 1, 2, ...)");
        yield return ("IncludeTools with a gap in its indexes", Stdio(("IncludeTools:0", "read"), ("IncludeTools:2", "write")), "McpServers['time'].IncludeTools: must be a list (keys 0, 1, 2, ...)");
        yield return ("IncludeTools element as an object", Stdio(("IncludeTools:0:Name", "get_current_time")), "McpServers['time'].IncludeTools[0]: must be a single value");
        yield return ("Arguments as an object", Stdio(("Arguments:root", "C:/data")), "McpServers['time'].Arguments: must be a list (keys 0, 1, 2, ...)");
        yield return ("Environment as a single value", Stdio(("Environment", "TOKEN=" + SecretValue)), "McpServers['time'].Environment: must be an object of names and values, not a single value");
        yield return ("Environment value as a list", Stdio(("Environment:TOKEN:0", SecretValue)), "McpServers['time'].Environment.TOKEN: must be a single value");
        yield return ("Headers as a list", Http(("Headers:0", "Authorization: Bearer " + SecretValue)), "McpServers['remote'].Headers: must be an object of names and values, not a list");
        yield return ("Headers value as an object", Http(("Headers:Authorization:Scheme", "Bearer")), "McpServers['remote'].Headers.Authorization: must be a single value");
        yield return ("unknown server setting", Stdio(("IncludeTool:0", "get_current_time")), "McpServers['time'].IncludeTool: unknown setting");

        // The agent's settings are part of the section's shape while the agent is enabled (the default).
        yield return ("agent keep-alive not a time span", Plugin(("Agent:StreamKeepAliveInterval", "10s")), "Agent.StreamKeepAliveInterval: '10s' must be a time span such as 00:00:10");
        yield return ("agent temperature not a number", Plugin(("Agent:ToolRoundTemperature", "warm")), "Agent.ToolRoundTemperature: 'warm' must be a number");
        // These convert, so the shape check passes them; the agent validator must not.
        yield return ("agent temperature NaN", Plugin(("Agent:ToolRoundTemperature", "NaN")), "must be a finite number between 0 and 2");
        yield return ("agent temperature infinite", Plugin(("Agent:ToolRoundTemperature", "Infinity")), "must be a finite number between 0 and 2");
        // The total call budget and request deadline are agent settings like the others: their shape is checked, and a
        // value that converts but is out of range fails the agent validator.
        yield return ("agent MaxModelCalls not a number", Plugin(("Agent:MaxModelCalls", "six")), "Agent.MaxModelCalls: 'six' must be a whole number");
        yield return ("agent RequestTimeoutSeconds as a list", Plugin(("Agent:RequestTimeoutSeconds:0", "600")), "Agent.RequestTimeoutSeconds: must be a single value");
        yield return ("agent MaxModelCalls above its ceiling", Plugin(("Agent:MaxModelCalls", "22")), "Agent.MaxModelCalls 22 must be between 1 and 21");
        yield return ("agent RequestTimeoutSeconds zero", Plugin(("Agent:RequestTimeoutSeconds", "0")), "Agent.RequestTimeoutSeconds 0 must be between 1 and 1800");
        yield return ("unknown agent setting", Plugin(("Agent:MaxTools", "4")), "Agent.MaxTools: unknown setting");
        yield return ("agent Models as a single value", Plugin(("Agent:Models", "local-agent")), "Agent.Models: must be a list, not a single value");
        yield return ("unknown model setting", Plugin(("Agent:Models:0:Id", "m"), ("Agent:Models:0:InferenceModel", "x"), ("Agent:Models:0:Rounds", "2")),
            "Agent.Models['m'].Rounds: unknown setting");
        // The binder would drop this model entry without an error.
        yield return ("model MaxToolRounds not a number",
            Plugin(("Agent:Models:0:Id", "m"), ("Agent:Models:0:InferenceModel", "x"), ("Agent:Models:0:MaxToolRounds", "two")),
            "Agent.Models['m'].MaxToolRounds: 'two' must be a whole number");
        yield return ("model entry as a single value", Plugin(("Agent:Models:0", "local-agent")), "Agent.Models[0]: must be an object, not a single value");
    }

    // The same misreadings as JSON produces them, as in appsettings.json.
    private static IEnumerable<(string Description, string Json, string Expected)> MalformedJson()
    {
        static string Server(string settings) =>
            "{\"Plugins\":{\"ToolAgent\":{\"McpServers\":[{\"Name\":\"time\",\"Command\":\"mcp-server-time\"," + settings + "}]}}}";

        yield return ("JSON ExcludeTools as an object", Server("""  "ExcludeTools":{"delete_file":true}  """), "McpServers['time'].ExcludeTools: must be a list (keys 0, 1, 2, ...)");
        yield return ("JSON server Enabled as an array", Server("""  "Enabled":[false]  """), "McpServers['time'].Enabled: must be a single value");
        yield return ("JSON IncludeTools of objects", Server("""  "IncludeTools":[{"Name":"get_current_time"}]  """), "McpServers['time'].IncludeTools[0]: must be a single value");
        yield return ("JSON IncludeTools as a string", Server("""  "IncludeTools":"get_current_time"  """), "McpServers['time'].IncludeTools: must be a list, not a single value");
        yield return ("JSON agent MaxModelCalls as an object", """{"Plugins":{"ToolAgent":{"Agent":{"MaxModelCalls":{"Value":4}}}}}""",
            "Agent.MaxModelCalls: must be a single value");
        yield return ("JSON plugin Enabled as an array", """{"Plugins":{"ToolAgent":{"Enabled":[false]}}}""", "Enabled: must be a single value");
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

    /// <summary>Logger that keeps what was logged, so the test can check what the plugin reports.</summary>
    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
