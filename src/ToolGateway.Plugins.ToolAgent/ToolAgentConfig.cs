using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Plugins.ToolAgent.Agent;

namespace ToolGateway.Plugins.ToolAgent;

/// <summary>
/// Configuration for the Tool Agent plugin (<c>Plugins:ToolAgent</c>): the MCP servers whose tools
/// the gateway exposes, limits applied to every tool call, and the chat-completions agent.
/// </summary>
public sealed class ToolAgentConfig : IPluginConfig
{
    /// <inheritdoc />
    public bool Enabled { get; set; } = true;

    /// <inheritdoc />
    public string? RepositoryUrl { get; set; }

    /// <inheritdoc />
    public string? LocalPath { get; set; }

    /// <inheritdoc />
    public string? Version { get; set; }

    /// <inheritdoc />
    public string? PostInstallCommand { get; set; }

    /// <summary>MCP servers to connect to. Machine-specific paths belong in user secrets or environment config.</summary>
    public List<McpServerConfig> McpServers { get; set; } = [];

    /// <summary>Maximum time for a single tool call before it is reported as timed out.</summary>
    public int ToolCallTimeoutSeconds { get; set; } = 60;

    /// <summary>Maximum characters of tool output returned to callers; longer output is truncated.</summary>
    public int MaxResultChars { get; set; } = 8000;

    /// <summary>How long a successful tool listing is cached.</summary>
    public int ToolListCacheSeconds { get; set; } = 300;

    /// <summary>
    /// How long the MCP health check waits for the tool catalog before it reports, by name, the servers that have not
    /// answered. Keep it below the timeout of whatever polls the health endpoints; the listing itself carries on.
    /// </summary>
    public int HealthCheckTimeoutSeconds { get; set; } = 3;

    /// <summary>OpenAI-compatible chat-completions agent that runs tool loops server-side.</summary>
    public AgentOptions Agent { get; set; } = new();

    /// <summary>
    /// Problems found when this instance was bound: a value the binder could not convert, or what
    /// <see cref="ToolAgentConfigValidator.ValidateBinding"/> finds in the raw configuration;
    /// <see cref="ToolAgentConfigValidator.Validate"/> reports them. Internal, so the binder never reads or writes it.
    /// </summary>
    internal IReadOnlyList<string> BindingErrors { get; set; } = [];

    /// <summary>
    /// Problems in the settings of an agent switched off with <c>"Enabled": false</c>. Those settings are not bound
    /// or used, so the problems do not fail the plugin (and with it the tools API); the plugin logs them as warnings,
    /// to be fixed before the agent is switched on. Internal, so the binder never reads or writes it.
    /// </summary>
    internal IReadOnlyList<string> DisabledAgentProblems { get; set; } = [];
}

/// <summary>Registers <see cref="ToolAgentConfig"/> with dependency injection.</summary>
public static class ToolAgentConfigRegistration
{
    /// <summary>
    /// Binds <see cref="ToolAgentConfig"/> from <paramref name="section"/> (<c>Plugins:ToolAgent</c>) and keeps the
    /// problems the configuration binder hides or throws, so the plugin reports them as configuration errors.
    /// </summary>
    public static IServiceCollection AddToolAgentConfig(this IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        services.AddOptions<ToolAgentConfig>().Configure(config => Bind(section, config));

        // As Configure<T>(IConfiguration) does, so a reload of the section reaches IOptionsMonitor.
        services.AddSingleton<IOptionsChangeTokenSource<ToolAgentConfig>>(new ConfigurationChangeTokenSource<ToolAgentConfig>(section));
        return services;
    }

    /// <summary>
    /// Binds <paramref name="section"/> into <paramref name="config"/> and records what binding got wrong: first the
    /// shape of the raw section (<see cref="ToolAgentConfigValidator.ValidateShape"/>), then whether every entry
    /// survived binding (<see cref="ToolAgentConfigValidator.ValidateBinding"/>).
    /// </summary>
    /// <remarks>
    /// The binder throws for a top-level value it cannot convert, for example <c>"HealthCheckTimeoutSeconds": "3s"</c>.
    /// Program.cs resolves the options before plugins are initialized, so letting that escape would stop the whole
    /// gateway even with this plugin disabled. The failure becomes a configuration error instead (the shape check
    /// normally names it already), and <see cref="ToolAgentConfig.Enabled"/> is read on its own so a disabled plugin
    /// stays disabled. The agent is bound apart from the rest (see <see cref="BindAgent"/>), so a bad agent value can
    /// neither stop the binding of the MCP settings nor, while the agent is switched off, fail the plugin.
    /// </remarks>
    internal static void Bind(IConfiguration section, ToolAgentConfig config)
    {
        var errors = new List<string>(ToolAgentConfigValidator.ValidateShape(section));
        try
        {
            WithoutAgent(section).Bind(config);
        }
        catch (InvalidOperationException ex)
        {
            if (errors.Count == 0)
                errors.Add(ex.Message);
            config.Enabled = !bool.TryParse(section[nameof(ToolAgentConfig.Enabled)], out var enabled) || enabled;
        }

        BindAgent(section.GetSection(nameof(ToolAgentConfig.Agent)), config, errors);

        if (errors.Count == 0)
            errors.AddRange(ToolAgentConfigValidator.ValidateBinding(section, config));
        config.BindingErrors = errors;
    }

    /// <summary>
    /// Binds the agent's settings. An agent switched off with a valid <c>"Enabled": false</c> is not bound at all, as
    /// its settings are never read: what is wrong with them goes to <see cref="ToolAgentConfig.DisabledAgentProblems"/>
    /// instead of failing the plugin. An agent that is on gets the treatment of every other setting: a value the binder
    /// cannot convert is a configuration error.
    /// </summary>
    private static void BindAgent(IConfigurationSection agent, ToolAgentConfig config, List<string> errors)
    {
        if (ToolAgentConfigValidator.IsSwitchedOff(agent))
        {
            config.Agent = new AgentOptions { Enabled = false };
            config.DisabledAgentProblems = ToolAgentConfigValidator.ValidateDisabledAgentShape(agent);
            return;
        }

        try
        {
            agent.Bind(config.Agent);
        }
        catch (InvalidOperationException ex)
        {
            if (errors.Count == 0)
                errors.Add(ex.Message);
        }
    }

    // The section's keys and values without the Agent subtree, which the binder reads as it reads the section itself.
    private static IConfiguration WithoutAgent(IConfiguration section)
    {
        const string agent = nameof(ToolAgentConfig.Agent);
        return new ConfigurationBuilder()
            .AddInMemoryCollection(section.AsEnumerable(makePathsRelative: true).Where(entry =>
                !entry.Key.Equals(agent, StringComparison.OrdinalIgnoreCase) &&
                !entry.Key.StartsWith(agent + ConfigurationPath.KeyDelimiter, StringComparison.OrdinalIgnoreCase)))
            .Build();
    }
}

/// <summary>Transport used to reach an MCP server.</summary>
public enum McpTransportKind
{
    /// <summary>Launch a local process and speak MCP over stdin/stdout.</summary>
    Stdio,

    /// <summary>Connect to a remote server over Streamable HTTP (falls back to SSE).</summary>
    Http
}

/// <summary>A single MCP server definition.</summary>
public sealed class McpServerConfig
{
    /// <summary>Short identifier used to prefix tool names (letters, digits, hyphens; max 32).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>When false the server is ignored.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Transport kind.</summary>
    public McpTransportKind Transport { get; set; } = McpTransportKind.Stdio;

    /// <summary>Executable to launch (stdio).</summary>
    public string? Command { get; set; }

    /// <summary>Arguments for <see cref="Command"/> (stdio).</summary>
    public List<string> Arguments { get; set; } = [];

    /// <summary>Working directory for the process (stdio).</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Extra environment variables for the process (stdio). Values may be secrets and are never logged.</summary>
    public Dictionary<string, string> Environment { get; set; } = [];

    /// <summary>Server endpoint (http transport). Must use https unless the host is loopback.</summary>
    public string? Url { get; set; }

    /// <summary>Extra request headers such as Authorization (http). Values are never logged.</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>When non-empty, only these tool names (as reported by the server) are exposed.</summary>
    public List<string> IncludeTools { get; set; } = [];

    /// <summary>Tool names (as reported by the server) that are never exposed.</summary>
    public List<string> ExcludeTools { get; set; } = [];
}

/// <summary>Validates <see cref="ToolAgentConfig"/>.</summary>
public static partial class ToolAgentConfigValidator
{
    [GeneratedRegex("^[A-Za-z0-9-]{1,32}$")]
    private static partial Regex ServerNamePattern();

    /// <summary>
    /// Returns human-readable errors, including those <see cref="ValidateBinding"/> found when the configuration was
    /// registered with <see cref="ToolAgentConfigRegistration.AddToolAgentConfig"/>; an empty list means it is valid.
    /// </summary>
    public static IReadOnlyList<string> Validate(ToolAgentConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var errors = new List<string>(config.BindingErrors);

        if (config.ToolCallTimeoutSeconds is < 1 or > 600)
            errors.Add($"ToolCallTimeoutSeconds {config.ToolCallTimeoutSeconds} must be between 1 and 600");
        if (config.MaxResultChars is < 500 or > 200_000)
            errors.Add($"MaxResultChars {config.MaxResultChars} must be between 500 and 200000");
        if (config.ToolListCacheSeconds is < 0 or > 86_400)
            errors.Add($"ToolListCacheSeconds {config.ToolListCacheSeconds} must be between 0 and 86400");
        if (config.HealthCheckTimeoutSeconds is < 1 or > 30)
            errors.Add($"HealthCheckTimeoutSeconds {config.HealthCheckTimeoutSeconds} must be between 1 and 30");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < config.McpServers.Count; i++)
        {
            var server = config.McpServers[i];
            if (server is null)
            {
                // Configuration binding can produce null entries (e.g. an empty array element).
                errors.Add($"McpServers[{i}]: entry is empty");
                continue;
            }

            // Disabled servers are ignored entirely, so a malformed disabled entry must not fail the plugin.
            if (!server.Enabled)
                continue;

            var name = server.Name ?? string.Empty; // configuration binding can leave this null
            var label = string.IsNullOrWhiteSpace(name) ? $"McpServers[{i}]" : $"McpServers['{name}']";

            if (!ServerNamePattern().IsMatch(name))
                errors.Add($"{label}: Name must be 1-32 letters, digits, or hyphens");
            else if (!names.Add(name))
                errors.Add($"{label}: duplicate server name");

            switch (server.Transport)
            {
                case var transport when !Enum.IsDefined(transport):
                    errors.Add($"{label}: unsupported transport value {(int)transport}");
                    break;
                case McpTransportKind.Stdio when string.IsNullOrWhiteSpace(server.Command):
                    errors.Add($"{label}: Command is required for stdio transport");
                    break;
                case McpTransportKind.Http when !Uri.TryCreate(server.Url, UriKind.Absolute, out var uri) ||
                                                (uri.Scheme != Uri.UriSchemeHttps &&
                                                 !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)):
                    // Headers may carry credentials, so plain http is only acceptable on the local machine.
                    errors.Add($"{label}: Url must be an absolute https URL (http is allowed only for loopback hosts) for http transport");
                    break;
            }

            if (server.IncludeTools.Count > 0 && server.ExcludeTools.Count > 0)
                errors.Add($"{label}: specify IncludeTools or ExcludeTools, not both");
        }

        // Configuration binding can set Agent to null ("Agent": null); endpoints require it, so fail validation.
        // A disabled agent's settings are never used, so, like a disabled server's, they cannot fail the plugin and
        // with it the tools API.
        if (config.Agent is null)
            errors.Add("Agent is required");
        else if (config.Agent.Enabled)
            errors.AddRange(AgentOptionsValidator.Validate(config.Agent));
        return errors;
    }

    /// <summary>
    /// Checks the raw <c>Plugins:ToolAgent</c> section against the shape of <see cref="ToolAgentConfig"/>,
    /// <see cref="McpServerConfig"/>, <see cref="AgentOptions"/> and <see cref="AgentModelConfig"/>, so nothing the
    /// configuration binder would drop, empty, misread, or ignore goes unreported. Every key must name a setting. A
    /// single-valued setting must be a single value that converts to its type (an enum takes one of its names, a
    /// <see cref="TimeSpan"/> a value such as <c>00:00:10</c>). A list must be a true array, with keys 0, 1, 2, ... and valid elements. A
    /// map must be an object of valid values, and an object, such as a server entry, is checked the same way. An
    /// object switched off with a valid <c>"Enabled": false</c> is ignored apart from that flag, as
    /// <see cref="Validate"/> ignores disabled servers. Values of string settings are never echoed, since some are
    /// secrets.
    /// </summary>
    public static IReadOnlyList<string> ValidateShape(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var errors = new List<string>();

        // A single value for the whole section (for example Plugins__ToolAgent=on) binds as all defaults.
        if (section is IConfigurationSection { Value.Length: > 0 } root)
        {
            errors.Add($"{root.Path}: must be an object of Tool Agent settings, not a single value");
            return errors;
        }

        CheckObject(section, typeof(ToolAgentConfig), null, errors);
        return errors;
    }

    /// <summary>
    /// Returns problems that binding <paramref name="section"/> into <paramref name="bound"/> caused without an error,
    /// once <see cref="ValidateShape"/> has passed: every enabled server entry, every entry of its lists, and every
    /// entry of an enabled agent's lists (its models and always-included tools) must have been bound.
    /// </summary>
    public static IReadOnlyList<string> ValidateBinding(IConfiguration section, ToolAgentConfig bound)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(bound);
        var errors = new List<string>();

        var enabledEntries = new List<(IConfigurationSection Entry, string Name, string Label)>();
        var entries = section.GetSection(nameof(ToolAgentConfig.McpServers)).GetChildren().ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var name = entry[nameof(McpServerConfig.Name)] ?? string.Empty;
            if (!IsSwitchedOff(entry))
                enabledEntries.Add((entry, name, string.IsNullOrWhiteSpace(name) ? $"McpServers[{i}]" : $"McpServers['{name}']"));
        }

        var boundCount = bound.McpServers.Count(s => s is not { Enabled: false });
        if (boundCount != enabledEntries.Count)
        {
            errors.Add($"McpServers: {enabledEntries.Count} enabled server entries are configured but {boundCount} could be read; check each entry's values");
            return errors;
        }

        foreach (var (entry, name, label) in enabledEntries)
        {
            var server = bound.McpServers.FirstOrDefault(s => s is { Enabled: true } && string.Equals(s.Name, name, StringComparison.Ordinal));
            if (server is null)
                continue;

            foreach (var (list, boundEntries) in new[]
                     {
                         (nameof(McpServerConfig.Arguments), server.Arguments.Count),
                         (nameof(McpServerConfig.IncludeTools), server.IncludeTools.Count),
                         (nameof(McpServerConfig.ExcludeTools), server.ExcludeTools.Count)
                     })
            {
                var configured = entry.GetSection(list).GetChildren().Count();
                if (configured != boundEntries)
                    errors.Add($"{label}: {list} has {configured} entries configured but {boundEntries} could be read");
            }
        }

        // The binder drops a list entry it cannot read, for example a model whose MaxToolRounds is "two". A missing
        // model leaves its id unserved, or with AllowUnlistedModels forwards the id upstream as if it were a model name.
        // A switched-off agent is not bound, so there is nothing to compare.
        var agent = section.GetSection(nameof(ToolAgentConfig.Agent));
        if (!IsSwitchedOff(agent) && bound.Agent is { } agentOptions)
        {
            foreach (var (list, boundEntries) in new[]
                     {
                         (nameof(AgentOptions.Models), agentOptions.Models?.Count ?? 0),
                         (nameof(AgentOptions.AlwaysIncludeTools), agentOptions.AlwaysIncludeTools?.Count ?? 0)
                     })
            {
                var configured = agent.GetSection(list).GetChildren().Count();
                if (configured != boundEntries)
                    errors.Add($"Agent.{list}: {configured} entries are configured but {boundEntries} could be read; check each entry's values");
            }
        }

        return errors;
    }

    /// <summary>
    /// Checks the settings of an agent switched off with <c>"Enabled": false</c>, which <see cref="ValidateShape"/>
    /// skips, the way they would be checked with the agent on. The binder never reads them, so what this finds is
    /// reported without failing the plugin (see <see cref="ToolAgentConfig.DisabledAgentProblems"/>).
    /// </summary>
    internal static IReadOnlyList<string> ValidateDisabledAgentShape(IConfigurationSection agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var errors = new List<string>();
        CheckSettings(agent, typeof(AgentOptions), nameof(ToolAgentConfig.Agent), errors);
        return errors;
    }

    private const string EnabledKey = "Enabled";

    // The settings the binder reads from a section bound to type: public, readable instance properties, matched
    // case-insensitively as the binder matches keys.
    private static readonly ConcurrentDictionary<Type, Dictionary<string, PropertyInfo>> Settings = new();

    private static Dictionary<string, PropertyInfo> SettingsOf(Type type) => Settings.GetOrAdd(type, static t => t
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
        .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase));

    private static void CheckObject(IConfiguration node, Type type, string? path, List<string> errors)
    {
        if (SettingsOf(type).TryGetValue(EnabledKey, out var enabled) && enabled.PropertyType == typeof(bool) && IsSwitchedOff(node))
            return;

        CheckSettings(node, type, path, errors);
    }

    // Every key of node must name a setting of type, with a value of that setting's shape.
    private static void CheckSettings(IConfiguration node, Type type, string? path, List<string> errors)
    {
        var settings = SettingsOf(type);
        foreach (var child in node.GetChildren())
        {
            var childPath = path is null ? child.Key : $"{path}.{child.Key}";
            if (settings.TryGetValue(child.Key, out var property))
                CheckValue(child, property.PropertyType, childPath, errors);
            else
                errors.Add($"{childPath}: unknown setting");
        }
    }

    private static void CheckValue(IConfigurationSection section, Type type, string path, List<string> errors)
    {
        if (ListElementType(type) is { } elementType)
        {
            if (IsSingleValue(section))
            {
                errors.Add($"{path}: must be a list, not a single value");
                return;
            }

            // The binder takes any child keys as list elements, so an object such as {"delete_file": true} would
            // become the list ["True"]; only a true array is accepted.
            var items = section.GetChildren().ToList();
            if (!IsArray(items))
            {
                errors.Add($"{path}: must be a list (keys 0, 1, 2, ...), not an object");
                return;
            }

            foreach (var item in items)
            {
                // Entries are labelled by what identifies them: a server's Name, a model's Id.
                var name = IsSingleValuedType(elementType) ? null : item[nameof(McpServerConfig.Name)] ?? item[nameof(AgentModelConfig.Id)];
                CheckValue(item, elementType, string.IsNullOrWhiteSpace(name) ? $"{path}[{item.Key}]" : $"{path}['{name}']", errors);
            }

            return;
        }

        if (MapValueType(type) is { } valueType)
        {
            if (IsSingleValue(section))
            {
                errors.Add($"{path}: must be an object of names and values, not a single value");
                return;
            }

            var entries = section.GetChildren().ToList();
            if (entries.Count > 0 && IsArray(entries))
            {
                errors.Add($"{path}: must be an object of names and values, not a list");
                return;
            }

            foreach (var entry in entries)
                CheckValue(entry, valueType, $"{path}.{entry.Key}", errors);
            return;
        }

        if (IsSingleValuedType(type))
        {
            if (section.GetChildren().Any())
            {
                errors.Add($"{path}: must be a single value, not a list or object");
                return;
            }

            if (section.Value is not { } value || type == typeof(string))
                return;

            if (type.IsEnum)
            {
                if (!Enum.GetNames(type).Contains(value, StringComparer.OrdinalIgnoreCase))
                    errors.Add($"{path}: '{value}' must be one of {string.Join(", ", Enum.GetNames(type))}");
            }
            else if (!ConvertsFrom(type, value))
            {
                // An optional setting (int?, double?) converts as its underlying type and is named after it.
                var target = Nullable.GetUnderlyingType(type) ?? type;
                errors.Add(target == typeof(bool) ? $"{path}: '{value}' must be true or false"
                    : target == typeof(int) ? $"{path}: '{value}' must be a whole number"
                    : target == typeof(double) ? $"{path}: '{value}' must be a number"
                    : target == typeof(TimeSpan) ? $"{path}: '{value}' must be a time span such as 00:00:10"
                    : $"{path}: '{value}' is not a valid {target.Name}");
            }

            return;
        }

        if (IsSingleValue(section))
        {
            errors.Add($"{path}: must be an object, not a single value");
            return;
        }

        CheckObject(section, type, path, errors);
    }

    // True when the section holds a valid "Enabled": false.
    internal static bool IsSwitchedOff(IConfiguration node)
    {
        var enabled = node.GetSection(EnabledKey);
        return !enabled.GetChildren().Any() && bool.TryParse(enabled.Value, out var on) && !on;
    }

    // Keys 0, 1, 2, ... with none missing, as a JSON array produces.
    private static bool IsArray(List<IConfigurationSection> items)
    {
        var indexes = new HashSet<int>();
        foreach (var item in items)
        {
            if (!int.TryParse(item.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || !indexes.Add(index))
                return false;
        }

        return indexes.Count == 0 || (indexes.Min() == 0 && indexes.Max() == indexes.Count - 1);
    }

    // TimeSpan is a struct the binder converts from one string (Agent.StreamKeepAliveInterval), not an object.
    private static bool IsSingleValuedType(Type type) =>
        type == typeof(string) || type.IsPrimitive || type.IsEnum || type == typeof(decimal) || type == typeof(TimeSpan) ||
        Nullable.GetUnderlyingType(type) is not null;

    private static Type? ListElementType(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

    private static Type? MapValueType(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>) && type.GetGenericArguments()[0] == typeof(string)
            ? type.GetGenericArguments()[1]
            : null;

    // The same conversion the binder applies to a single value, failing on any exception as the binder does.
    private static bool ConvertsFrom(Type type, string value)
    {
        try
        {
            TypeDescriptor.GetConverter(type).ConvertFromInvariantString(value);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // A single value where a list or object belongs. An empty JSON array arrives as "" and binds as an empty list.
    private static bool IsSingleValue(IConfigurationSection section) => !string.IsNullOrEmpty(section.Value);
}
