using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
    /// Problems found in the raw configuration this instance was bound from (see
    /// <see cref="ToolAgentConfigValidator.ValidateBinding"/>); <see cref="ToolAgentConfigValidator.Validate"/> reports
    /// them. Internal, so the configuration binder never reads or writes it.
    /// </summary>
    internal IReadOnlyList<string> BindingErrors { get; set; } = [];
}

/// <summary>Registers <see cref="ToolAgentConfig"/> with dependency injection.</summary>
public static class ToolAgentConfigRegistration
{
    /// <summary>
    /// Binds <see cref="ToolAgentConfig"/> from <paramref name="section"/> (<c>Plugins:ToolAgent</c>) and keeps the
    /// problems the configuration binder hides, so the plugin reports them as configuration errors.
    /// </summary>
    public static IServiceCollection AddToolAgentConfig(this IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(section);
        services.Configure<ToolAgentConfig>(section);
        services.PostConfigure<ToolAgentConfig>(config => config.BindingErrors = ToolAgentConfigValidator.ValidateBinding(section, config));
        return services;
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

        var expected = 0;
        var entries = servers.GetChildren().ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var name = entry[nameof(McpServerConfig.Name)];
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

            expected++;
            if (enabled is not null && !bool.TryParse(enabled, out _))
                errors.Add($"{label}: Enabled '{enabled}' must be true or false");

            var transport = entry[nameof(McpServerConfig.Transport)];
            if (transport is not null && !Enum.GetNames<McpTransportKind>().Contains(transport, StringComparer.OrdinalIgnoreCase))
                errors.Add($"{label}: Transport '{transport}' must be one of {string.Join(", ", Enum.GetNames<McpTransportKind>())}");

            foreach (var list in new[] { nameof(McpServerConfig.Arguments), nameof(McpServerConfig.IncludeTools), nameof(McpServerConfig.ExcludeTools) })
            {
                if (IsSingleValue(entry.GetSection(list)))
                    errors.Add($"{label}: {list} must be a list, not a single value");
            }

            foreach (var map in new[] { nameof(McpServerConfig.Environment), nameof(McpServerConfig.Headers) })
            {
                if (IsSingleValue(entry.GetSection(map)))
                    errors.Add($"{label}: {map} must be an object of names and values, not a single value");
            }
        }

        // Anything else the binder dropped: every enabled entry must have been bound.
        var boundCount = bound.McpServers.Count(s => s is not { Enabled: false });
        if (errors.Count == 0 && boundCount != expected)
            errors.Add($"McpServers: {expected} enabled server entries are configured but {boundCount} could be read; check each entry's values");

        return errors;
    }

    // A single value where a list or object belongs. An empty JSON array arrives as "" and binds as an empty list.
    private static bool IsSingleValue(IConfigurationSection section) => !string.IsNullOrEmpty(section.Value);
}
