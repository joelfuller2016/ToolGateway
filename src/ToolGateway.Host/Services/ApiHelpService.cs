using ToolGateway.Contracts;
using ToolGateway.Plugins.OpenCli;

namespace ToolGateway.Host.Services;

/// <summary>
/// Builds a comprehensive API documentation JSON object that an AI agent can consume
/// to understand all available ToolGateway capabilities.
/// Static endpoint metadata is cached; dynamic data (proxy configs, opencli commands) is refreshed each call.
/// </summary>
public sealed class ApiHelpService
{
    private readonly ProxyApiRegistry _proxyRegistry;
    private readonly IPluginManager _pluginManager;
    private readonly SettingsService _settingsService;
    private readonly DaemonManager _daemonManager;
    private readonly OpenCliService _openCliService;
    private readonly IConfiguration _configuration;

    public ApiHelpService(
        ProxyApiRegistry proxyRegistry,
        IPluginManager pluginManager,
        SettingsService settingsService,
        DaemonManager daemonManager,
        OpenCliService openCliService,
        IConfiguration configuration)
    {
        _proxyRegistry = proxyRegistry;
        _pluginManager = pluginManager;
        _settingsService = settingsService;
        _daemonManager = daemonManager;
        _openCliService = openCliService;
        _configuration = configuration;
    }

    /// <summary>
    /// Returns the complete API documentation as a structured object for AI consumption.
    /// </summary>
    public async Task<object> GetHelpAsync(CancellationToken ct)
    {
        // Dynamic data: fetch in parallel
        var proxyApisTask = Task.FromResult(_proxyRegistry.GetAll());
        var openCliCommandsTask = SafeListCommandsAsync(ct);

        await Task.WhenAll(proxyApisTask, openCliCommandsTask);

        var proxyApis = proxyApisTask.Result;
        var openCliCommands = openCliCommandsTask.Result;

        var urls = _configuration["urls"] ?? "http://localhost:5234";
        var baseUrl = urls.Split(';').First().Trim().TrimEnd('/');

        var endpoints = BuildEndpoints(proxyApis, openCliCommands);
        var tools = BuildToolsList(proxyApis);

        return new
        {
            name = "ToolGateway",
            version = "1.0.0",
            description = "Modular API gateway with plugin architecture, YARP reverse proxy, and OpenCLI browser automation",
            baseUrl,
            endpoints,
            tools
        };
    }

    private object BuildEndpoints(
        IReadOnlyList<ProxyApiConfig> proxyApis,
        IReadOnlyList<object> openCliCommands)
    {
        return new
        {
            gateway = new
            {
                health = new object[]
                {
                    new { method = "GET", path = "/health", description = "Overall health status with all registered checks" },
                    new { method = "GET", path = "/health/live", description = "Liveness probe - returns healthy if the process is running" },
                    new { method = "GET", path = "/health/ready", description = "Readiness probe - returns healthy when all checks pass" },
                    new { method = "GET", path = "/health/plugins", description = "Plugin health checks only (opencli-node, opencli-daemon, opencli-extension)" }
                },
                plugins = new object[]
                {
                    new { method = "GET", path = "/api/plugins", description = "List all registered plugins with metadata", returns = "PluginMetadata[]" },
                    new { method = "GET", path = "/api/plugins/{name}", description = "Get plugin type and status by name", @params = new { name = "Plugin unique name (e.g. 'opencli')" } },
                    new { method = "GET", path = "/api/plugins/{name}/instructions", description = "Get plugin documentation/instructions", @params = new { name = "Plugin name, or 'proxy' for proxy instructions" } }
                },
                instructions = new object[]
                {
                    new { method = "GET", path = "/api/instructions", description = "List all instructions from all plugins and proxy gateway" },
                    new { method = "GET", path = "/api/instructions/{category}", description = "Filter instructions by category", @params = new { category = "One of: Setup, Usage, Configuration, Troubleshooting, Api" } }
                },
                tests = new object[]
                {
                    new { method = "GET", path = "/api/tests", description = "Discover all available plugin tests" },
                    new { method = "POST", path = "/api/tests/run", description = "Run all tests across all plugins", returns = "TestResult[]" },
                    new { method = "POST", path = "/api/tests/{plugin}/run", description = "Run all tests for a specific plugin", @params = new { plugin = "Plugin name (e.g. 'opencli')" } },
                    new { method = "POST", path = "/api/tests/{plugin}/{test}/run", description = "Run a single named test", @params = new { plugin = "Plugin name", test = "Test name" } }
                },
                admin = new object[]
                {
                    new { method = "POST", path = "/api/admin/update/{plugin}", description = "Git pull + npm install for a plugin's repository", @params = new { plugin = "Plugin name" } }
                },
                discovery = new object[]
                {
                    new { method = "GET", path = "/api/discovery", description = "Service discovery: lists all enabled proxy APIs with health probe results", returns = "{ gateway, apis[] }" }
                },
                help = new object[]
                {
                    new { method = "GET", path = "/api/help", description = "This endpoint - returns complete API documentation as JSON" }
                }
            },
            settings = new
            {
                description = "CRUD for application settings stored in SQLite",
                endpoints = new object[]
                {
                    new { method = "GET", path = "/api/settings", description = "List all settings", queryParams = new { category = "Optional category filter (e.g. 'Proxy', 'General')" } },
                    new { method = "GET", path = "/api/settings/categories", description = "List distinct setting categories", returns = "string[]" },
                    new { method = "GET", path = "/api/settings/{key}", description = "Get a single setting by key", @params = new { key = "Setting key (e.g. 'Proxy:MaxLogEntries')" } },
                    new {
                        method = "POST", path = "/api/settings", description = "Create or update a setting (upsert)",
                        body = new { key = "string (required)", value = "string (required)", category = "string (default: 'General')", description = "string (optional)" }
                    },
                    new { method = "DELETE", path = "/api/settings/{key}", description = "Delete a setting by key" }
                }
            },
            proxy = new
            {
                passthrough = new
                {
                    pattern = "/proxy/{apiName}/{**path}",
                    description = "Forward any HTTP request (GET, POST, PUT, DELETE, etc.) to a configured backend API. The gateway strips the /proxy/{apiName} prefix and forwards the remainder. Default headers are injected automatically.",
                    methods = "ALL (GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS)",
                    configuredApis = proxyApis.Select(a => new
                    {
                        name = a.Name,
                        baseUrl = a.BaseUrl,
                        description = a.Description ?? "",
                        enabled = a.Enabled,
                        timeoutSeconds = a.TimeoutSeconds,
                        proxyUrl = $"/proxy/{a.Name}/{{path}}"
                    }).ToArray(),
                    example = new
                    {
                        description = "If 'github' API is configured with baseUrl 'https://api.github.com', then GET /proxy/github/repos/owner/repo forwards to https://api.github.com/repos/owner/repo",
                        request = "GET /proxy/github/repos/owner/repo",
                        forwards_to = "GET https://api.github.com/repos/owner/repo"
                    }
                },
                config = new object[]
                {
                    new { method = "GET", path = "/api/proxy/apis", description = "List all proxy API configurations", returns = "ProxyApiConfig[]" },
                    new { method = "GET", path = "/api/proxy/apis/{name}", description = "Get proxy API config by name" },
                    new {
                        method = "POST", path = "/api/proxy/apis", description = "Create or update a proxy API configuration",
                        body = new { name = "string (required, unique identifier)", baseUrl = "string (required, http/https URL)", description = "string (optional)", enabled = "boolean (default: true)", defaultHeaders = "object (key-value pairs injected on every request)", timeoutSeconds = "integer (default: 30, range: 1-300)" },
                        example = new {
                            request = new { name = "jsonplaceholder", baseUrl = "https://jsonplaceholder.typicode.com", description = "Test REST API", enabled = true, defaultHeaders = new { Accept = "application/json" }, timeoutSeconds = 15 }
                        }
                    },
                    new { method = "DELETE", path = "/api/proxy/apis/{name}", description = "Remove a proxy API configuration" }
                },
                logs = new object[]
                {
                    new { method = "GET", path = "/api/proxy/logs", description = "Get proxy request/response logs", queryParams = new { apiName = "Optional filter by API name" } },
                    new { method = "DELETE", path = "/api/proxy/logs", description = "Clear all proxy logs" }
                }
            },
            opencli = new
            {
                description = "OpenCLI - AI-native browser automation that makes any website your CLI",
                status = new { method = "GET", path = "/api/opencli/status", description = "Get daemon status, extension connection state, and installation info" },
                commands = new { method = "GET", path = "/api/opencli/commands", description = "List all available OpenCLI site commands" },
                run = new
                {
                    method = "POST",
                    path = "/api/opencli/run",
                    description = "Execute an OpenCLI command against a target site. Requires the Chrome extension to be connected for browser-based commands.",
                    body = new
                    {
                        site = "string (required) - Target site name (e.g. 'hackernews', 'twitter', 'reddit', 'github')",
                        command = "string (required) - Command to execute (e.g. 'top', 'search', 'feed', 'trending')",
                        args = "string[] - Positional arguments for the command",
                        format = "string - Output format: json | yaml | table | csv | md (default: 'json')"
                    },
                    example = new
                    {
                        request = new { site = "hackernews", command = "top", args = Array.Empty<string>(), format = "json" },
                        description = "Fetches top Hacker News stories via browser automation"
                    }
                },
                explore = new
                {
                    method = "POST",
                    path = "/api/opencli/explore",
                    description = "Explore a website and generate an OpenCLI manifest describing its capabilities",
                    body = new
                    {
                        url = "string (required) - Full URL to explore (must be http or https)",
                        siteName = "string (required) - Short identifier for the discovered site"
                    },
                    example = new
                    {
                        request = new { url = "https://news.ycombinator.com", siteName = "hackernews" },
                        description = "Explores Hacker News and generates a command manifest"
                    }
                },
                update = new { method = "POST", path = "/api/opencli/update", description = "Update OpenCLI via git pull + npm install" },
                install = new { method = "POST", path = "/api/opencli/install", description = "Install or reinstall the OpenCLI npm package globally" },
                restart = new { method = "POST", path = "/api/opencli/restart", description = "Restart the OpenCLI daemon process" },
                logs = new { method = "GET", path = "/api/opencli/logs", description = "Retrieve OpenCLI daemon log output" },
                availableCommands = openCliCommands
            }
        };
    }

    private object[] BuildToolsList(IReadOnlyList<ProxyApiConfig> proxyApis)
    {
        var tools = new List<object>
        {
            // Health
            new { name = "health_check", method = "GET", path = "/health", description = "Check overall gateway health" },
            new { name = "health_live", method = "GET", path = "/health/live", description = "Liveness probe" },
            new { name = "health_ready", method = "GET", path = "/health/ready", description = "Readiness probe" },
            new { name = "health_plugins", method = "GET", path = "/health/plugins", description = "Plugin health status" },

            // Plugins
            new { name = "list_plugins", method = "GET", path = "/api/plugins", description = "List all registered plugins" },
            new { name = "get_plugin", method = "GET", path = "/api/plugins/{name}", description = "Get plugin details", parameters = new { name = "Plugin name" } },
            new { name = "get_plugin_instructions", method = "GET", path = "/api/plugins/{name}/instructions", description = "Get plugin documentation", parameters = new { name = "Plugin name or 'proxy'" } },

            // Instructions
            new { name = "list_instructions", method = "GET", path = "/api/instructions", description = "List all documentation instructions" },
            new { name = "get_instructions_by_category", method = "GET", path = "/api/instructions/{category}", description = "Filter instructions by category", parameters = new { category = "Setup | Usage | Configuration | Troubleshooting | Api" } },

            // Tests
            new { name = "discover_tests", method = "GET", path = "/api/tests", description = "Discover all available tests" },
            new { name = "run_all_tests", method = "POST", path = "/api/tests/run", description = "Run all plugin tests" },
            new { name = "run_plugin_tests", method = "POST", path = "/api/tests/{plugin}/run", description = "Run tests for a plugin", parameters = new { plugin = "Plugin name" } },
            new { name = "run_single_test", method = "POST", path = "/api/tests/{plugin}/{test}/run", description = "Run a specific test", parameters = new { plugin = "Plugin name", test = "Test name" } },

            // Admin
            new { name = "update_plugin", method = "POST", path = "/api/admin/update/{plugin}", description = "Git pull + npm install for a plugin", parameters = new { plugin = "Plugin name" } },

            // Settings
            new { name = "list_settings", method = "GET", path = "/api/settings", description = "List all settings (optional ?category= filter)", parameters = new { category = "Optional category filter" } },
            new { name = "list_setting_categories", method = "GET", path = "/api/settings/categories", description = "List setting categories" },
            new { name = "get_setting", method = "GET", path = "/api/settings/{key}", description = "Get a setting by key", parameters = new { key = "Setting key" } },
            new { name = "set_setting", method = "POST", path = "/api/settings", description = "Create or update a setting", parameters = new { key = "string (required)", value = "string (required)", category = "string", description = "string" } },
            new { name = "delete_setting", method = "DELETE", path = "/api/settings/{key}", description = "Delete a setting", parameters = new { key = "Setting key" } },

            // Proxy config
            new { name = "list_proxy_apis", method = "GET", path = "/api/proxy/apis", description = "List all proxy API configurations" },
            new { name = "get_proxy_api", method = "GET", path = "/api/proxy/apis/{name}", description = "Get proxy API config", parameters = new { name = "API name" } },
            new { name = "create_proxy_api", method = "POST", path = "/api/proxy/apis", description = "Create or update a proxy API", parameters = new { name = "string", baseUrl = "string", description = "string", enabled = "boolean", defaultHeaders = "object", timeoutSeconds = "integer" } },
            new { name = "delete_proxy_api", method = "DELETE", path = "/api/proxy/apis/{name}", description = "Remove a proxy API", parameters = new { name = "API name" } },

            // Proxy logs
            new { name = "get_proxy_logs", method = "GET", path = "/api/proxy/logs", description = "Get proxy request/response logs (optional ?apiName= filter)", parameters = new { apiName = "Optional API name filter" } },
            new { name = "clear_proxy_logs", method = "DELETE", path = "/api/proxy/logs", description = "Clear all proxy logs" },

            // Discovery
            new { name = "service_discovery", method = "GET", path = "/api/discovery", description = "List enabled proxy APIs with health probe results" },

            // OpenCLI
            new { name = "opencli_status", method = "GET", path = "/api/opencli/status", description = "Get OpenCLI daemon and installation status" },
            new { name = "opencli_commands", method = "GET", path = "/api/opencli/commands", description = "List available OpenCLI site commands" },
            new { name = "opencli_run", method = "POST", path = "/api/opencli/run", description = "Execute an OpenCLI command", parameters = new { site = "string", command = "string", args = "string[]", format = "json|yaml|table|csv|md" } },
            new { name = "opencli_explore", method = "POST", path = "/api/opencli/explore", description = "Explore a website and generate a manifest", parameters = new { url = "string", siteName = "string" } },
            new { name = "opencli_update", method = "POST", path = "/api/opencli/update", description = "Update OpenCLI from git" },
            new { name = "opencli_install", method = "POST", path = "/api/opencli/install", description = "Install/reinstall OpenCLI globally" },
            new { name = "opencli_restart", method = "POST", path = "/api/opencli/restart", description = "Restart the OpenCLI daemon" },
            new { name = "opencli_logs", method = "GET", path = "/api/opencli/logs", description = "Get OpenCLI daemon logs" },

            // Help
            new { name = "api_help", method = "GET", path = "/api/help", description = "This endpoint - complete API documentation" }
        };

        // Add dynamic proxy pass-through tools
        foreach (var api in proxyApis.Where(a => a.Enabled))
        {
            tools.Add(new
            {
                name = $"proxy_{api.Name}",
                method = "ANY",
                path = $"/proxy/{api.Name}/{{**path}}",
                description = $"Forward requests to {api.Name} ({api.BaseUrl}){(string.IsNullOrWhiteSpace(api.Description) ? "" : $" - {api.Description}")}",
                parameters = new { path = "URL path appended to the backend base URL" }
            });
        }

        return tools.ToArray();
    }

    private async Task<IReadOnlyList<object>> SafeListCommandsAsync(CancellationToken ct)
    {
        try
        {
            var commands = await _openCliService.ListCommandsAsync(ct);
            return commands.Select(c => (object)new
            {
                site = c.Site,
                command = c.Name,
                description = c.Description,
                strategy = c.Strategy,
                requiresBrowser = c.RequiresBrowser,
                arguments = c.Arguments
            }).ToList();
        }
        catch
        {
            return [];
        }
    }
}
