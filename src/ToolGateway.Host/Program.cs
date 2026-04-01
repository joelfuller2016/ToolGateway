using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Components;
using ToolGateway.Host.Data;
using ToolGateway.Host.Services;
using ToolGateway.Plugins.OpenCli;
using ToolGateway.Plugins.OpenCli.HealthChecks;
using ToolGateway.Plugins.FlareSolverr;
using ToolGateway.Plugins.FlareSolverr.HealthChecks;
using ToolGateway.Plugins.JobSpy;
using ToolGateway.Plugins.JobSpy.HealthChecks;
using ToolGateway.Plugins.ResumeMatcherAI;
using ToolGateway.Plugins.ResumeMatcherAI.HealthChecks;
using ToolGateway.Plugins.LinkedInMcp;
using ToolGateway.Plugins.LinkedInEasyApply;
using ToolGateway.Plugins.JobFunnel;
using ToolGateway.Plugins.JobSync;
using ToolGateway.Plugins.LinkedInJobsScraper;
using ToolGateway.Plugins.AiCounsel;
using ToolGateway.Plugins.AiCounsel.HealthChecks;
using Yarp.ReverseProxy.Forwarder;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// Blazor Server
// ---------------------------------------------------------------------------
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ---------------------------------------------------------------------------
// OpenAPI
// ---------------------------------------------------------------------------
builder.Services.AddOpenApi();

// ---------------------------------------------------------------------------
// Core gateway services
// ---------------------------------------------------------------------------
// Register as concrete type so we can access RegisterPlugin,
// then also register the interface pointing to the same instance.
builder.Services.AddSingleton<PluginManager>();
builder.Services.AddSingleton<IPluginManager>(sp => sp.GetRequiredService<PluginManager>());
// Register concrete types first, then interfaces pointing to same instances.
builder.Services.AddSingleton<TestDiscoveryService>();
builder.Services.AddSingleton<ITestDiscoveryService>(sp => sp.GetRequiredService<TestDiscoveryService>());
builder.Services.AddSingleton<TestRunnerService>();
builder.Services.AddSingleton<ITestRunnerService>(sp => sp.GetRequiredService<TestRunnerService>());
builder.Services.AddSingleton<GitUpdateService>();
builder.Services.AddSingleton<InstructionService>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<ApiHelpService>();

// ---------------------------------------------------------------------------
// EF Core SQLite
// ---------------------------------------------------------------------------
var dbPath = Path.Combine(builder.Environment.ContentRootPath, "toolgateway.db");
builder.Services.AddDbContextFactory<ToolGatewayDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

// ---------------------------------------------------------------------------
// Proxy gateway services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<ProxyApiRegistry>();
builder.Services.AddSingleton<ProxyLogService>();
builder.Services.AddHttpForwarder();
builder.Services.AddHttpClient();

// ---------------------------------------------------------------------------
// OpenCLI plugin services (registered here instead of OpenCliPlugin.RegisterServices
// because DI registration must happen before Build())
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<OpenCliPlugin>();
builder.Services.AddSingleton<OpenCliService>();
builder.Services.Configure<OpenCliConfig>(
    builder.Configuration.GetSection("Plugins:OpenCli"));
// Register DaemonManager as singleton first, then wire it as hosted service
// so the same instance is used by DI and the host lifecycle.
builder.Services.AddSingleton<DaemonManager>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DaemonManager>());

// ---------------------------------------------------------------------------
// FlareSolverr plugin services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<FlareSolverrPlugin>();
builder.Services.AddSingleton<FlareSolverrService>();
builder.Services.Configure<FlareSolverrConfig>(
    builder.Configuration.GetSection("Plugins:FlareSolverr"));
builder.Services.AddSingleton<FlareSolverrDaemon>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FlareSolverrDaemon>());

// ---------------------------------------------------------------------------
// JobSpy plugin services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<JobSpyPlugin>();
builder.Services.AddSingleton<JobSpyService>();
builder.Services.Configure<JobSpyConfig>(
    builder.Configuration.GetSection("Plugins:JobSpy"));
builder.Services.AddSingleton<JobSpyDaemon>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<JobSpyDaemon>());

// ---------------------------------------------------------------------------
// Resume Matcher AI plugin services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<ResumeMatcherPlugin>();
builder.Services.AddSingleton<ResumeMatcherService>();
builder.Services.Configure<ResumeMatcherConfig>(
    builder.Configuration.GetSection("Plugins:ResumeMatcherAI"));

// ---------------------------------------------------------------------------
// AI Counsel plugin services (multi-model deliberation via ZeroRouter)
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<AiCounselPlugin>();
builder.Services.AddSingleton<AiCounselService>();
builder.Services.Configure<AiCounselConfig>(
    builder.Configuration.GetSection("Plugins:AiCounsel"));

// ---------------------------------------------------------------------------
// Documentation-only plugins (auto-clone repos, provide docs + status)
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<LinkedInMcpPlugin>();
builder.Services.Configure<LinkedInMcpConfig>(
    builder.Configuration.GetSection("Plugins:LinkedInMcp"));

builder.Services.AddSingleton<LinkedInEasyApplyPlugin>();
builder.Services.Configure<LinkedInEasyApplyConfig>(
    builder.Configuration.GetSection("Plugins:LinkedInEasyApply"));

builder.Services.AddSingleton<JobFunnelPlugin>();
builder.Services.Configure<JobFunnelConfig>(
    builder.Configuration.GetSection("Plugins:JobFunnel"));

builder.Services.AddSingleton<JobSyncPlugin>();
builder.Services.Configure<JobSyncConfig>(
    builder.Configuration.GetSection("Plugins:JobSync"));

builder.Services.AddSingleton<LinkedInJobsScraperPlugin>();
builder.Services.Configure<LinkedInJobsScraperConfig>(
    builder.Configuration.GetSection("Plugins:LinkedInJobsScraper"));

// ---------------------------------------------------------------------------
// Health checks
// ---------------------------------------------------------------------------
builder.Services.AddHealthChecks()
    .AddCheck<NodeHealthCheck>("opencli-node", tags: ["plugin", "opencli"])
    .AddCheck<DaemonHealthCheck>("opencli-daemon", tags: ["plugin", "opencli"])
    .AddCheck<ExtensionHealthCheck>("opencli-extension", tags: ["plugin", "opencli"])
    .AddCheck<FlareSolverrHealthCheck>("flaresolverr-service", tags: ["plugin", "flaresolverr"])
    .AddCheck<JobSpyDaemonHealthCheck>("jobspy-daemon", tags: ["plugin", "jobspy"])
    .AddCheck<JobSpyPythonHealthCheck>("jobspy-python", tags: ["plugin", "jobspy"])
    .AddCheck<ZeroRouterConnectivityCheck>("resume-matcher-zerorouter", tags: ["plugin", "resume-matcher-ai"]);

// ---------------------------------------------------------------------------
// Build
// ---------------------------------------------------------------------------
var app = builder.Build();

// ---------------------------------------------------------------------------
// Ensure SQLite database is created + seed on first run
// ---------------------------------------------------------------------------
{
    var dbFactory = app.Services.GetRequiredService<IDbContextFactory<ToolGatewayDbContext>>();
    await using var db = dbFactory.CreateDbContext();
    await db.Database.EnsureCreatedAsync();

    // Seed proxy API settings from appsettings.json if DB is empty (first run)
    if (!await db.ProxyApiSettings.AnyAsync())
    {
        var proxySettings = new ProxySettings();
        app.Configuration.GetSection("Proxy").Bind(proxySettings);

        foreach (var seedApi in proxySettings.Apis)
        {
            if (!string.IsNullOrWhiteSpace(seedApi.Name) && !string.IsNullOrWhiteSpace(seedApi.BaseUrl))
            {
                db.ProxyApiSettings.Add(new ProxyApiSettingEntity
                {
                    Name = seedApi.Name,
                    BaseUrl = seedApi.BaseUrl,
                    Description = seedApi.Description,
                    Enabled = seedApi.Enabled,
                    TimeoutSeconds = seedApi.TimeoutSeconds,
                    DefaultHeadersJson = JsonSerializer.Serialize(seedApi.DefaultHeaders),
                    TagsJson = JsonSerializer.Serialize(seedApi.Tags ?? []),
                    ServiceType = seedApi.ServiceType
                });
            }
        }
        await db.SaveChangesAsync();

        var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();
        startupLogger.LogInformation("Seeded {Count} proxy API configurations from appsettings.json",
            proxySettings.Apis.Count);
    }

    // Seed default app settings if table is empty
    if (!await db.AppSettings.AnyAsync())
    {
        db.AppSettings.AddRange(
            new AppSettingEntity
            {
                Key = "Proxy:MaxLogEntries",
                Value = "1000",
                Category = "Proxy",
                Description = "Maximum proxy log entries in memory"
            },
            new AppSettingEntity
            {
                Key = "Proxy:MaxBodyLogSize",
                Value = "8192",
                Category = "Proxy",
                Description = "Max body size captured in proxy logs (bytes)"
            });
        await db.SaveChangesAsync();
    }
}

// ---------------------------------------------------------------------------
// Initialize plugins
// ---------------------------------------------------------------------------
var pluginManager = app.Services.GetRequiredService<PluginManager>();
var openCliPlugin = app.Services.GetRequiredService<OpenCliPlugin>();
var openCliConfig = app.Services.GetRequiredService<IOptions<OpenCliConfig>>().Value;

await pluginManager.RegisterPlugin(openCliPlugin, openCliConfig);

var flareSolverrPlugin = app.Services.GetRequiredService<FlareSolverrPlugin>();
var flareSolverrConfig = app.Services.GetRequiredService<IOptions<FlareSolverrConfig>>().Value;
await pluginManager.RegisterPlugin(flareSolverrPlugin, flareSolverrConfig);

var jobSpyPlugin = app.Services.GetRequiredService<JobSpyPlugin>();
var jobSpyConfig = app.Services.GetRequiredService<IOptions<JobSpyConfig>>().Value;
await pluginManager.RegisterPlugin(jobSpyPlugin, jobSpyConfig);

var resumeMatcherPlugin = app.Services.GetRequiredService<ResumeMatcherPlugin>();
var resumeMatcherConfig = app.Services.GetRequiredService<IOptions<ResumeMatcherConfig>>().Value;
await pluginManager.RegisterPlugin(resumeMatcherPlugin, resumeMatcherConfig);

var aiCounselPlugin = app.Services.GetRequiredService<AiCounselPlugin>();
var aiCounselConfig = app.Services.GetRequiredService<IOptions<AiCounselConfig>>().Value;
await pluginManager.RegisterPlugin(aiCounselPlugin, aiCounselConfig);

var linkedInMcpPlugin = app.Services.GetRequiredService<LinkedInMcpPlugin>();
var linkedInMcpConfig = app.Services.GetRequiredService<IOptions<LinkedInMcpConfig>>().Value;
await pluginManager.RegisterPlugin(linkedInMcpPlugin, linkedInMcpConfig);

var linkedInEasyApplyPlugin = app.Services.GetRequiredService<LinkedInEasyApplyPlugin>();
var linkedInEasyApplyConfig = app.Services.GetRequiredService<IOptions<LinkedInEasyApplyConfig>>().Value;
await pluginManager.RegisterPlugin(linkedInEasyApplyPlugin, linkedInEasyApplyConfig);

var jobFunnelPlugin = app.Services.GetRequiredService<JobFunnelPlugin>();
var jobFunnelConfig = app.Services.GetRequiredService<IOptions<JobFunnelConfig>>().Value;
await pluginManager.RegisterPlugin(jobFunnelPlugin, jobFunnelConfig);

var jobSyncPlugin = app.Services.GetRequiredService<JobSyncPlugin>();
var jobSyncConfig = app.Services.GetRequiredService<IOptions<JobSyncConfig>>().Value;
await pluginManager.RegisterPlugin(jobSyncPlugin, jobSyncConfig);

var linkedInJobsScraperPlugin = app.Services.GetRequiredService<LinkedInJobsScraperPlugin>();
var linkedInJobsScraperConfig = app.Services.GetRequiredService<IOptions<LinkedInJobsScraperConfig>>().Value;
await pluginManager.RegisterPlugin(linkedInJobsScraperPlugin, linkedInJobsScraperConfig);

// ---------------------------------------------------------------------------
// Auto-update all plugin repos on startup (clone if missing, pull if exists)
// ---------------------------------------------------------------------------
{
    var gitService = app.Services.GetRequiredService<GitUpdateService>();
    var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();

    var pluginsToUpdate = new List<(string Name, string RepoUrl, string LocalPath, string? PostInstallCommand)>();

    foreach (var (name, config) in new (string, IPluginConfig)[]
    {
        ("opencli", openCliConfig),
        ("flaresolverr", flareSolverrConfig),
        ("jobspy", jobSpyConfig),
        ("resume-matcher-ai", resumeMatcherConfig),
        ("linkedin-mcp", linkedInMcpConfig),
        ("linkedin-easy-apply", linkedInEasyApplyConfig),
        ("jobfunnel", jobFunnelConfig),
        ("jobsync", jobSyncConfig),
        ("linkedin-jobs-scraper", linkedInJobsScraperConfig)
    })
    {
        if (config.Enabled &&
            !string.IsNullOrWhiteSpace(config.RepositoryUrl) &&
            !string.IsNullOrWhiteSpace(config.LocalPath))
        {
            pluginsToUpdate.Add((name, config.RepositoryUrl, config.LocalPath, config.PostInstallCommand));
        }
    }

    if (pluginsToUpdate.Count > 0)
    {
        startupLogger.LogInformation("Auto-updating {Count} plugin repo(s) on startup...", pluginsToUpdate.Count);
        var results = await gitService.UpdateAllPluginsAsync(pluginsToUpdate, CancellationToken.None);
        foreach (var (name, result) in results)
        {
            startupLogger.LogInformation("  {Plugin}: {Status} ({Files} files, {Commits} commits)",
                name, result.Success ? "OK" : "FAILED", result.FilesChanged, result.NewCommits);
        }
    }
}

await pluginManager.InitializeAllAsync(CancellationToken.None);

// Register plugin routes with the application
openCliPlugin.RegisterRoutes(app);
flareSolverrPlugin.RegisterRoutes(app);
jobSpyPlugin.RegisterRoutes(app);
resumeMatcherPlugin.RegisterRoutes(app);
aiCounselPlugin.RegisterRoutes(app);
linkedInMcpPlugin.RegisterRoutes(app);
linkedInEasyApplyPlugin.RegisterRoutes(app);
jobFunnelPlugin.RegisterRoutes(app);
jobSyncPlugin.RegisterRoutes(app);
linkedInJobsScraperPlugin.RegisterRoutes(app);

// ---------------------------------------------------------------------------
// Middleware pipeline (order matters)
// ---------------------------------------------------------------------------
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Proxy logging middleware captures request/response bodies for /proxy/* routes.
// Placed after exception handler so unhandled errors get a proper error page.
app.UseMiddleware<ProxyLoggingMiddleware>();

app.UseStaticFiles();
app.UseAntiforgery();
app.MapOpenApi();

// ---------------------------------------------------------------------------
// Initialize proxy registry
// ---------------------------------------------------------------------------
var proxyRegistry = app.Services.GetRequiredService<ProxyApiRegistry>();
proxyRegistry.LoadFromDatabase();

// Apply proxy log settings from configuration
var proxyLogService = app.Services.GetRequiredService<ProxyLogService>();
var maxLogEntries = app.Configuration.GetValue("Proxy:MaxLogEntries", 1000);
proxyLogService.Configure(maxLogEntries);

// ---------------------------------------------------------------------------
// Health check endpoints
// ---------------------------------------------------------------------------
app.MapHealthChecks("/health");
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false // Liveness probe: just checks the process is up.
});
app.MapHealthChecks("/health/ready");
app.MapHealthChecks("/health/plugins", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("plugin")
});

// ---------------------------------------------------------------------------
// Core API routes
// ---------------------------------------------------------------------------
var api = app.MapGroup("/api");

// -- Plugins ---------------------------------------------------------------
api.MapGet("/plugins", (IPluginManager pm) =>
    Results.Ok(pm.GetRegisteredPlugins()));

api.MapGet("/plugins/{name}", (string name, IPluginManager pm) =>
{
    var plugin = pm.GetPlugin(name);
    if (plugin is null)
        return Results.NotFound(new { Error = $"Plugin '{name}' not found." });

    return Results.Ok(new
    {
        Type = plugin.GetType().Name,
        Status = pm.GetPluginStatus(name)
    });
});

api.MapGet("/plugins/{name}/instructions", (string name, InstructionService svc) =>
{
    var instructions = svc.GetPluginInstructions(name);
    return Results.Ok(instructions);
});

// -- Instructions ----------------------------------------------------------
api.MapGet("/instructions", (InstructionService svc) =>
    Results.Ok(svc.GetAllInstructions()));

api.MapGet("/instructions/{category}", (InstructionCategory category, InstructionService svc) =>
    Results.Ok(svc.GetByCategory(category)));

// -- Tests -----------------------------------------------------------------
api.MapGet("/tests", (ITestDiscoveryService disc) =>
    Results.Ok(disc.DiscoverTests()));

api.MapPost("/tests/run", async (ITestRunnerService runner, CancellationToken ct) =>
{
    var results = new List<TestResult>();
    await foreach (var r in runner.RunAllTestsAsync(ct))
    {
        results.Add(r);
    }
    return Results.Ok(results);
});

api.MapPost("/tests/{plugin}/run", async (string plugin, ITestRunnerService runner, CancellationToken ct) =>
{
    var results = new List<TestResult>();
    await foreach (var r in runner.RunPluginTestsAsync(plugin, ct))
    {
        results.Add(r);
    }
    return Results.Ok(results);
});

api.MapPost("/tests/{plugin}/{test}/run",
    async (string plugin, string test, ITestRunnerService runner, CancellationToken ct) =>
    {
        var result = await runner.RunTestAsync(plugin, test, ct);
        return Results.Ok(result);
    });

// -- Admin -----------------------------------------------------------------
api.MapPost("/admin/update/{plugin}",
    async (string plugin, GitUpdateService git, PluginManager pm, CancellationToken ct) =>
    {
        // Resolve plugin and its config.
        var pluginInstance = pm.GetPlugin(plugin);
        if (pluginInstance is null)
            return Results.NotFound(new { Error = $"Plugin '{plugin}' not found." });

        var config = pm.GetPluginConfig(plugin) as IPluginConfig;

        if (config is null || string.IsNullOrWhiteSpace(config.RepositoryUrl) || string.IsNullOrWhiteSpace(config.LocalPath))
        {
            return Results.BadRequest(new { Error = "Plugin does not have a configured repository URL or local path." });
        }

        var updateResult = await git.UpdatePluginRepoAsync(config.RepositoryUrl, config.LocalPath, ct, config.PostInstallCommand);
        return Results.Ok(updateResult);
    });

// -- Settings ---------------------------------------------------------------
api.MapGet("/settings", async (SettingsService svc, string? category, CancellationToken ct) =>
    Results.Ok(await svc.GetAllAsync(category, ct)));

api.MapGet("/settings/categories", async (SettingsService svc, CancellationToken ct) =>
    Results.Ok(await svc.GetCategoriesAsync(ct)));

api.MapGet("/settings/{key}", async (string key, SettingsService svc, CancellationToken ct) =>
{
    var setting = await svc.GetAsync(key, ct);
    return setting is null ? Results.NotFound() : Results.Ok(setting);
});

api.MapPost("/settings", async (AppSettingEntity setting, SettingsService svc, CancellationToken ct) =>
{
    if (setting is null || string.IsNullOrWhiteSpace(setting.Key) || string.IsNullOrWhiteSpace(setting.Value))
        return Results.BadRequest(new { Error = "Key and Value are required." });

    var category = string.IsNullOrWhiteSpace(setting.Category) ? "General" : setting.Category;
    await svc.SetAsync(setting.Key, setting.Value, setting.Description, category, ct);
    return Results.Ok(setting);
});

api.MapDelete("/settings/{key}", async (string key, SettingsService svc, CancellationToken ct) =>
    await svc.DeleteAsync(key, ct) ? Results.Ok() : Results.NotFound());

// -- Proxy Config API -------------------------------------------------------
api.MapGet("/proxy/apis", (ProxyApiRegistry reg) =>
    Results.Ok(reg.GetAll()));

api.MapGet("/proxy/apis/{name}", (string name, ProxyApiRegistry reg) =>
{
    var config = reg.GetApi(name);
    return config is null ? Results.NotFound() : Results.Ok(config);
});

api.MapPost("/proxy/apis", (ProxyApiConfig config, ProxyApiRegistry reg) =>
{
    if (string.IsNullOrWhiteSpace(config.Name) || string.IsNullOrWhiteSpace(config.BaseUrl))
        return Results.BadRequest(new { Error = "Name and BaseUrl are required." });
    if (!Uri.TryCreate(config.BaseUrl, UriKind.Absolute, out var uri) ||
        (uri.Scheme != "http" && uri.Scheme != "https"))
        return Results.BadRequest(new { Error = "BaseUrl must be a valid http or https URL." });
    reg.AddOrUpdate(config);
    return Results.Ok(config);
});

api.MapDelete("/proxy/apis/{name}", (string name, ProxyApiRegistry reg) =>
    reg.Remove(name) ? Results.Ok() : Results.NotFound());

api.MapGet("/proxy/logs", (ProxyLogService logs, string? apiName) =>
    Results.Ok(apiName is not null ? logs.GetByApi(apiName) : logs.GetAll()));

api.MapDelete("/proxy/logs", (ProxyLogService logs) =>
{
    logs.Clear();
    return Results.Ok();
});

// -- Service Discovery -------------------------------------------------------
api.MapGet("/discovery", async (ProxyApiRegistry reg, IConfiguration config, IHttpClientFactory httpFactory,
    string? tag, string? type) =>
{
    var urls = config["urls"] ?? "http://localhost:5234";
    var gatewayUrl = urls.Split(';').First().Trim().TrimEnd('/');

    var enabledApis = reg.GetAll().Where(a => a.Enabled).ToList();

    // Filter by tag if specified
    if (!string.IsNullOrWhiteSpace(tag))
        enabledApis = enabledApis.Where(a => a.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)).ToList();

    // Filter by service type if specified
    if (!string.IsNullOrWhiteSpace(type))
        enabledApis = enabledApis.Where(a =>
            string.Equals(a.ServiceType, type, StringComparison.OrdinalIgnoreCase)).ToList();

    using var healthClient = httpFactory.CreateClient();
    healthClient.Timeout = TimeSpan.FromSeconds(3);

    var probeTasks = enabledApis.Select(async api =>
    {
        bool healthy;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, api.BaseUrl.TrimEnd('/'));
            using var response = await healthClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            healthy = response.IsSuccessStatusCode;
        }
        catch
        {
            healthy = false;
        }

        return new
        {
            name = api.Name,
            proxyUrl = $"{gatewayUrl}/proxy/{api.Name}",
            directUrl = api.BaseUrl.TrimEnd('/'),
            healthy,
            description = api.Description ?? string.Empty,
            tags = api.Tags,
            serviceType = api.ServiceType ?? string.Empty
        };
    });

    var results = await Task.WhenAll(probeTasks);

    return Results.Ok(new
    {
        gateway = gatewayUrl,
        apis = results.OrderBy(a => a.name).ToArray()
    });
});

// Lookup a single service by type (apps use this to self-configure)
api.MapGet("/discovery/lookup/{serviceType}", (string serviceType, ProxyApiRegistry reg, IConfiguration config) =>
{
    var urls = config["urls"] ?? "http://localhost:5234";
    var gatewayUrl = urls.Split(';').First().Trim().TrimEnd('/');

    var match = reg.GetAll().FirstOrDefault(a =>
        a.Enabled && string.Equals(a.ServiceType, serviceType, StringComparison.OrdinalIgnoreCase));

    if (match is null)
        return Results.NotFound(new { error = $"No service of type '{serviceType}' found." });

    return Results.Ok(new
    {
        name = match.Name,
        proxyUrl = $"{gatewayUrl}/proxy/{match.Name}",
        directUrl = match.BaseUrl.TrimEnd('/'),
        description = match.Description ?? string.Empty,
        tags = match.Tags,
        serviceType = match.ServiceType
    });
});

// -- Help (API documentation) -----------------------------------------------
api.MapGet("/help", async (ApiHelpService help, CancellationToken ct) =>
    Results.Ok(await help.GetHelpAsync(ct)));

// ---------------------------------------------------------------------------
// Proxy pass-through endpoint (YARP IHttpForwarder)
// ---------------------------------------------------------------------------
var proxyHttpClient = new HttpMessageInvoker(new SocketsHttpHandler
{
    UseProxy = false,
    AllowAutoRedirect = false,
    AutomaticDecompression = DecompressionMethods.None,
    UseCookies = false,
    EnableMultipleHttp2Connections = true,
    ActivityHeadersPropagator = new ReverseProxyPropagator(DistributedContextPropagator.Current),
    ConnectTimeout = TimeSpan.FromSeconds(15),
});
app.Lifetime.ApplicationStopping.Register(() => proxyHttpClient.Dispose());

app.Map("/proxy/{apiName}/{**catchAll}", async (
    HttpContext httpContext,
    IHttpForwarder forwarder,
    ProxyApiRegistry registry,
    string apiName,
    string? catchAll) =>
{
    var apiConfig = registry.GetApi(apiName);
    if (apiConfig is null)
    {
        httpContext.Response.StatusCode = 404;
        await httpContext.Response.WriteAsJsonAsync(new { Error = $"API '{apiName}' not configured." });
        return;
    }

    if (!apiConfig.Enabled)
    {
        httpContext.Response.StatusCode = 503;
        await httpContext.Response.WriteAsJsonAsync(new { Error = $"API '{apiName}' is disabled." });
        return;
    }

    var requestConfig = new ForwarderRequestConfig
    {
        ActivityTimeout = TimeSpan.FromSeconds(apiConfig.TimeoutSeconds)
    };

    // Rewrite the request path to strip /proxy/{apiName} prefix before YARP sees it.
    // YARP uses context.Request.Path to build the destination URL.
    var originalPath = httpContext.Request.Path;
    var prefix = $"/proxy/{apiName}";
    if (originalPath.StartsWithSegments(prefix, out var remainder))
    {
        httpContext.Request.Path = remainder.HasValue ? remainder : "/";
    }

    // Custom transformer injects default headers on the outgoing request
    var transformer = new ProxyHttpTransformer(apiName, apiConfig.DefaultHeaders);

    var error = await forwarder.SendAsync(httpContext, apiConfig.BaseUrl.TrimEnd('/'),
        proxyHttpClient, requestConfig, transformer);

    // Restore original path (for logging middleware which reads it after)
    httpContext.Request.Path = originalPath;

    if (error != ForwarderError.None)
    {
        var errorFeature = httpContext.GetForwarderErrorFeature();
        var logger = httpContext.RequestServices.GetRequiredService<ILogger<Program>>();
        logger.LogError(errorFeature?.Exception,
            "Proxy error forwarding to {Api}: {Error}", apiName, error);
    }
});

// ---------------------------------------------------------------------------
// Blazor
// ---------------------------------------------------------------------------
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
