using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;

namespace ToolGateway.Plugins.ToolAgent;

/// <summary>
/// Configuration for the Tool Agent plugin (<c>Plugins:ToolAgent</c>): the MCP servers whose tools
/// the gateway exposes, and limits applied to every tool call.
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

    /// <summary>
    /// Problems found when this instance was bound: a value the binder could not convert, or what
    /// <see cref="ToolAgentConfigValidator.ValidateBinding"/> finds in the raw configuration;
    /// <see cref="ToolAgentConfigValidator.Validate"/> reports them. Internal, so the binder never reads or writes it.
    /// </summary>
    internal IReadOnlyList<string> BindingErrors { get; set; } = [];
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
    /// Binds <paramref name="section"/> into <paramref name="config"/> and records what binding got wrong.
    /// </summary>
    /// <remarks>
    /// The binder throws for a top-level value it cannot convert, for example <c>"HealthCheckTimeoutSeconds": "3s"</c>.
    /// Program.cs resolves the options before plugins are initialized, so letting that escape would stop the whole
    /// gateway even with this plugin disabled. The failure becomes a configuration error instead, and
    /// <see cref="ToolAgentConfig.Enabled"/> is read on its own so a disabled plugin stays disabled.
    /// </remarks>
    internal static void Bind(IConfiguration section, ToolAgentConfig config)
    {
        try
        {
            section.Bind(config);
        }
        catch (InvalidOperationException ex)
        {
            config.Enabled = !bool.TryParse(section[nameof(ToolAgentConfig.Enabled)], out var enabled) || enabled;
            config.BindingErrors = [ex.Message];
            return;
        }

        config.BindingErrors = ToolAgentConfigValidator.ValidateBinding(section, config);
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

    private static readonly string[] ListSettings =
        [nameof(McpServerConfig.Arguments), nameof(McpServerConfig.IncludeTools), nameof(McpServerConfig.ExcludeTools)];

    private static readonly string[] MapSettings = [nameof(McpServerConfig.Environment), nameof(McpServerConfig.Headers)];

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

        return errors;
    }

    /// <summary>
    /// Returns problems in the raw configuration <paramref name="section"/> that binding it to
    /// <paramref name="bound"/> hides. The binder drops a server entry whose values fail to convert (an unknown
    /// <c>Transport</c> removes the whole server) and binds a single value given for a list as an empty list (a scalar
    /// <c>IncludeTools</c> would expose every tool instead of the subset), both without an error.
    /// </summary>
    public static IReadOnlyList<string> ValidateBinding(IConfiguration section, ToolAgentConfig bound)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(bound);
        var errors = new List<string>();

        var servers = section.GetSection(nameof(ToolAgentConfig.McpServers));
        if (IsSingleValue(servers))
        {
            errors.Add("McpServers must be a list of server entries, not a single value");
            return errors;
        }

        var enabledEntries = new List<(IConfigurationSection Entry, string Name, string Label)>();
        var entries = servers.GetChildren().ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var name = entry[nameof(McpServerConfig.Name)] ?? string.Empty;
            var label = string.IsNullOrWhiteSpace(name) ? $"McpServers[{i}]" : $"McpServers['{name}']";
            if (IsSingleValue(entry))
            {
                errors.Add($"{label}: must be an object with Name, Transport, and the transport's settings, not a single value");
                continue;
            }

            // Disabled servers are ignored entirely, as in Validate.
            var enabled = entry[nameof(McpServerConfig.Enabled)];
            if (enabled is not null && bool.TryParse(enabled, out var isEnabled) && !isEnabled)
                continue;

            enabledEntries.Add((entry, name, label));
            if (enabled is not null && !bool.TryParse(enabled, out _))
                errors.Add($"{label}: Enabled '{enabled}' must be true or false");

            var transport = entry[nameof(McpServerConfig.Transport)];
            if (transport is not null && !Enum.GetNames<McpTransportKind>().Contains(transport, StringComparer.OrdinalIgnoreCase))
                errors.Add($"{label}: Transport '{transport}' must be one of {string.Join(", ", Enum.GetNames<McpTransportKind>())}");

            // An element that is an object or a list binds as nothing, so ["a", {"Name":"b"}] would lose "b" and an
            // include filter made only of such elements would bind as empty, which exposes every tool.
            foreach (var list in ListSettings)
            {
                var setting = entry.GetSection(list);
                if (IsSingleValue(setting))
                    errors.Add($"{label}: {list} must be a list, not a single value");
                else if (setting.GetChildren().Any(HasChildren))
                    errors.Add($"{label}: {list} entries must be single values, not objects or lists");
            }

            foreach (var map in MapSettings)
            {
                var setting = entry.GetSection(map);
                if (IsSingleValue(setting))
                    errors.Add($"{label}: {map} must be an object of names and values, not a single value");
                else if (setting.GetChildren().Any(HasChildren))
                    errors.Add($"{label}: {map} values must be single values, not objects or lists");
            }
        }

        if (errors.Count > 0)
            return errors;

        // Anything else the binder dropped: every enabled entry, and every entry of its lists, must have been bound.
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

        return errors;
    }

    // A single value where a list or object belongs. An empty JSON array arrives as "" and binds as an empty list.
    private static bool IsSingleValue(IConfigurationSection section) => !string.IsNullOrEmpty(section.Value);

    private static bool HasChildren(IConfigurationSection section) => section.GetChildren().Any();
}
