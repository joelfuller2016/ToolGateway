using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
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
using ToolGateway.Plugins.SelfImprover;
using ToolGateway.Plugins.JobOps;
using ToolGateway.Plugins.JobOps.HealthChecks;
using ToolGateway.Plugins.RxResume;
using ToolGateway.Plugins.RxResume.HealthChecks;
using ToolGateway.Plugins.ToolAgent;
using ToolGateway.Plugins.ToolAgent.HealthChecks;
using ToolGateway.Plugins.ToolAgent.Tools;
using ToolGateway.Host.Security;
using Yarp.ReverseProxy.Forwarder;

// ---------------------------------------------------------------------------
// CLI: mint an API key without starting the host
//   dotnet run -- generate-api-key --name <client> --scopes chat,tools.invoke
// ---------------------------------------------------------------------------
if (ApiKeyCommand.IsInvocation(args))
{
    Environment.ExitCode = ApiKeyCommand.Run(args, Console.Out, Console.Error);
    return;
}

var builder = WebApplication.CreateBuilder(args);
var accountMode = AccountMode.Configure(builder);

// MCP is opt-in and authenticated separately from the local administration UI.
// In account mode, AccountMode.Configure has set Mcp:ApiKey to the worker key.
var mcpApiKey = GatewayMcpEndpoint.ReadApiKey(builder.Configuration);
if (mcpApiKey is not null)
{
    builder.Services.AddGatewayMcp();
}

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
// Authentication & authorization (API keys + optional OAuth JWT bearer)
// Fails startup if the Auth section is invalid. An account worker also accepts
// its worker key, the credential its own middleware requires on every request.
// ---------------------------------------------------------------------------
builder.Services.AddGatewayAuth(builder.Configuration, accountMode);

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
builder.Services.AddSingleton<LocalAppService>();
builder.Services.AddSingleton<AppScannerService>();
builder.Services.AddSingleton<AppProcessManager>();

// ---------------------------------------------------------------------------
// EF Core SQLite
// An account worker keeps its database in its account directory. Otherwise Database:Path, the Heystack hub's data
// folder (HEYSTACK_DATA_DIR) or the content root, in that order (DataLocation); a setting it cannot use stops startup.
// ---------------------------------------------------------------------------
var dataLocation = accountMode is null
    ? DataLocation.Resolve(builder.Configuration, Environment.GetEnvironmentVariable, builder.Environment.ContentRootPath)
    : null;
var dbPath = accountMode?.DatabasePath ?? dataLocation!.DatabasePath;
builder.Services.AddDbContextFactory<ToolGatewayDbContext>(options =>
    options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()));

// ---------------------------------------------------------------------------
// Proxy gateway services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<ProxyApiRegistry>();
builder.Services.AddSingleton<ProxyLogService>();
builder.Services.AddHttpForwarder();
builder.Services.AddHttpClient();
// A plain client with the gateway's base address; it carries no credential. The gateway's own authenticated
// calls to its API use GatewayHttpClients.Self, registered by AddGatewayAuth.
builder.Services.AddHttpClient("ToolGateway", client =>
{
    var urls = builder.Configuration["urls"] ?? "http://localhost:5234";
    client.BaseAddress = new Uri(urls.Split(';').First().Trim().TrimEnd('/'));
});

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
if (accountMode is null) builder.Services.AddHostedService(sp => sp.GetRequiredService<DaemonManager>());

// ---------------------------------------------------------------------------
// FlareSolverr plugin services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<FlareSolverrPlugin>();
builder.Services.AddSingleton<FlareSolverrService>();
builder.Services.Configure<FlareSolverrConfig>(
    builder.Configuration.GetSection("Plugins:FlareSolverr"));
builder.Services.AddSingleton<FlareSolverrDaemon>();
if (accountMode is null) builder.Services.AddHostedService(sp => sp.GetRequiredService<FlareSolverrDaemon>());

// ---------------------------------------------------------------------------
// JobSpy plugin services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<JobSpyPlugin>();
builder.Services.AddSingleton<JobSpyService>();
builder.Services.Configure<JobSpyConfig>(
    builder.Configuration.GetSection("Plugins:JobSpy"));
builder.Services.AddSingleton<JobSpyDaemon>();
if (accountMode is null) builder.Services.AddHostedService(sp => sp.GetRequiredService<JobSpyDaemon>());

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
// Self-Improver AI plugin services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<SelfImproverPlugin>();
builder.Services.AddSingleton<SelfImproverService>();
builder.Services.AddSingleton<IResearchSourceRetriever, McpResearchSourceRetriever>();
builder.Services.AddSingleton<ISelfImproverDataService, SelfImproverDataService>();
builder.Services.Configure<SelfImproverConfig>(
    builder.Configuration.GetSection("Plugins:SelfImprover"));

// ---------------------------------------------------------------------------
// JobOps plugin services (Docker-managed job-ops container)
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<JobOpsPlugin>();
builder.Services.AddSingleton<JobOpsService>();
builder.Services.Configure<JobOpsConfig>(
    builder.Configuration.GetSection("Plugins:JobOps"));
builder.Services.AddSingleton<JobOpsDockerDaemon>();
if (accountMode is null) builder.Services.AddHostedService(sp => sp.GetRequiredService<JobOpsDockerDaemon>());

// ---------------------------------------------------------------------------
// Reactive Resume plugin services (Docker Compose stack)
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<RxResumePlugin>();
builder.Services.AddSingleton<RxResumeService>();
builder.Services.Configure<RxResumeConfig>(
    builder.Configuration.GetSection("Plugins:RxResume"));
builder.Services.AddSingleton<RxResumeComposeDaemon>();
if (accountMode is null) builder.Services.AddHostedService(sp => sp.GetRequiredService<RxResumeComposeDaemon>());

// ---------------------------------------------------------------------------
// Tool Agent plugin services (MCP tool registry)
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<ToolAgentPlugin>();
builder.Services.AddSingleton<ToolRegistry>();
// Also checks the raw section, because the binder silently drops a server with an unknown Transport and binds a
// single IncludeTools value as an empty list; the plugin reports those as configuration errors.
builder.Services.AddToolAgentConfig(builder.Configuration.GetSection("Plugins:ToolAgent"));

// Tool Agent chat-completions agent (inference, embeddings-based tool selection, tool loop)
builder.Services.AddHttpClient(ToolGateway.Plugins.ToolAgent.Agent.OpenAiChatInference.HttpClientName);
builder.Services.AddHttpClient(ToolGateway.Plugins.ToolAgent.Agent.OllamaEmbeddingClient.HttpClientName);
builder.Services.AddSingleton<ToolGateway.Plugins.ToolAgent.Agent.IChatInference, ToolGateway.Plugins.ToolAgent.Agent.OpenAiChatInference>();
builder.Services.AddSingleton<ToolGateway.Plugins.ToolAgent.Agent.IEmbeddingClient, ToolGateway.Plugins.ToolAgent.Agent.OllamaEmbeddingClient>();
builder.Services.AddSingleton<ToolGateway.Plugins.ToolAgent.Agent.ToolSelector>();
builder.Services.AddSingleton<ToolGateway.Plugins.ToolAgent.Agent.AgentLoop>();

// ---------------------------------------------------------------------------
// Health checks
// ---------------------------------------------------------------------------
var healthChecks = builder.Services.AddHealthChecks();
// Host dependency probes execute commands and contact host daemons. Register
// them only for trusted local administration, never for account workers, and
// only for enabled plugins: a disabled plugin's daemon, container or runtime is
// not expected to run, and checking it would hold /health and /health/ready at
// 503 on an intentionally idle gateway.
bool PluginEnabled<TConfig>(string section) where TConfig : IPluginConfig, new() =>
    builder.Configuration.GetValue($"{section}:Enabled", new TConfig().Enabled);

if (accountMode is null)
{
    if (PluginEnabled<OpenCliConfig>("Plugins:OpenCli"))
    {
        healthChecks
            .AddCheck<NodeHealthCheck>("opencli-node", tags: ["plugin", "opencli"])
            .AddCheck<DaemonHealthCheck>("opencli-daemon", tags: ["plugin", "opencli"])
            .AddCheck<ExtensionHealthCheck>("opencli-extension", tags: ["plugin", "opencli"]);
    }
    if (PluginEnabled<FlareSolverrConfig>("Plugins:FlareSolverr"))
        healthChecks.AddCheck<FlareSolverrHealthCheck>("flaresolverr-service", tags: ["plugin", "flaresolverr"]);
    if (PluginEnabled<JobSpyConfig>("Plugins:JobSpy"))
    {
        healthChecks
            .AddCheck<JobSpyDaemonHealthCheck>("jobspy-daemon", tags: ["plugin", "jobspy"])
            .AddCheck<JobSpyPythonHealthCheck>("jobspy-python", tags: ["plugin", "jobspy"]);
    }
    if (PluginEnabled<ResumeMatcherConfig>("Plugins:ResumeMatcherAI"))
        healthChecks.AddCheck<ZeroRouterConnectivityCheck>("resume-matcher-zerorouter", tags: ["plugin", "resume-matcher-ai"]);
    if (PluginEnabled<JobOpsConfig>("Plugins:JobOps"))
    {
        healthChecks
            .AddCheck<JobOpsContainerHealthCheck>("jobops-container", tags: ["plugin", "jobops"])
            .AddCheck<JobOpsDockerHealthCheck>("jobops-docker", tags: ["plugin", "jobops"]);
    }
    if (PluginEnabled<RxResumeConfig>("Plugins:RxResume"))
    {
        healthChecks
            .AddCheck<RxResumeAppHealthCheck>("rxresume-app", tags: ["plugin", "rxresume"])
            .AddCheck<RxResumeDockerHealthCheck>("rxresume-docker", tags: ["plugin", "rxresume"]);
    }
    if (PluginEnabled<ToolAgentConfig>("Plugins:ToolAgent"))
        healthChecks.AddCheck<McpServersHealthCheck>("tool-agent-mcp-servers", tags: ["plugin", ToolAgentPlugin.PluginName]);
}

// ---------------------------------------------------------------------------
// Build
// ---------------------------------------------------------------------------
var app = builder.Build();
accountMode?.Use(app);

if (mcpApiKey is not null)
{
    app.MapGatewayMcp(mcpApiKey);
}

// ---------------------------------------------------------------------------
// Ensure SQLite database is created + seed on first run
// ---------------------------------------------------------------------------
{
    if (dataLocation is not null)
    {
        app.Services.GetRequiredService<ILogger<Program>>().LogInformation(
            "SQLite database: {DatabasePath} ({DatabaseLocation})", dataLocation.DatabasePath, dataLocation.Description);
    }

    var dbFactory = app.Services.GetRequiredService<IDbContextFactory<ToolGatewayDbContext>>();
    await using var db = dbFactory.CreateDbContext();
    await db.Database.EnsureCreatedAsync();

    // Ensure LocalApps table exists (added after initial schema)
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "LocalApps" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "Name" TEXT NOT NULL DEFAULT '',
            "Description" TEXT,
            "LocalPath" TEXT NOT NULL DEFAULT '',
            "GitRemoteUrl" TEXT,
            "GitBranch" TEXT,
            "LaunchCommand" TEXT,
            "AppType" TEXT,
            "Port" INTEGER,
            "IsEnabled" INTEGER NOT NULL DEFAULT 1,
            "LastSynced" TEXT,
            "LastLaunched" TEXT,
            "AddedAt" TEXT NOT NULL DEFAULT '0001-01-01 00:00:00'
        )
        """);

    // Create indexes if they don't exist
    await db.Database.ExecuteSqlRawAsync(
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_LocalApps_LocalPath" ON "LocalApps" ("LocalPath")""");
    await db.Database.ExecuteSqlRawAsync(
        """CREATE INDEX IF NOT EXISTS "IX_LocalApps_Name" ON "LocalApps" ("Name")""");

    // Ensure AppComponents table exists
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "AppComponents" (
            "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "LocalAppId" INTEGER NOT NULL,
            "Name" TEXT NOT NULL DEFAULT '',
            "LaunchCommand" TEXT NOT NULL DEFAULT '',
            "WorkingDirectory" TEXT,
            "Port" INTEGER,
            "Order" INTEGER NOT NULL DEFAULT 0,
            "IsEnabled" INTEGER NOT NULL DEFAULT 1
        )
        """);
    await db.Database.ExecuteSqlRawAsync(
        """CREATE INDEX IF NOT EXISTS "IX_AppComponents_LocalAppId" ON "AppComponents" ("LocalAppId")""");

    // An imported database can hold names saved before these rules. Fail closed rather than serve rows
    // that the account portal and worker could neither read nor delete.
    if (accountMode is not null && AccountMode.StoredNamesError(
            await db.AppSettings.Select(s => s.Key).ToListAsync(),
            await db.ProxyApiSettings.Select(p => p.Name).ToListAsync()) is { } storedNamesError)
        throw new InvalidOperationException(storedNamesError);
    // Account mode never forwards proxy traffic, so connections stored earlier, as in an imported database,
    // are disabled as well and every account response reports them that way.
    if (accountMode is not null)
        await db.ProxyApiSettings.Where(p => p.Enabled).ExecuteUpdateAsync(s => s.SetProperty(p => p.Enabled, false));

    // Seed proxy API settings from appsettings.json if DB is empty (first run)
    if (accountMode is null && !await db.ProxyApiSettings.AnyAsync())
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

var selfImproverPlugin = app.Services.GetRequiredService<SelfImproverPlugin>();
var selfImproverConfig = app.Services.GetRequiredService<IOptions<SelfImproverConfig>>().Value;
await pluginManager.RegisterPlugin(selfImproverPlugin, selfImproverConfig);

var jobOpsPlugin = app.Services.GetRequiredService<JobOpsPlugin>();
var jobOpsConfig = app.Services.GetRequiredService<IOptions<JobOpsConfig>>().Value;
await pluginManager.RegisterPlugin(jobOpsPlugin, jobOpsConfig);

var rxResumePlugin = app.Services.GetRequiredService<RxResumePlugin>();
var rxResumeConfig = app.Services.GetRequiredService<IOptions<RxResumeConfig>>().Value;
await pluginManager.RegisterPlugin(rxResumePlugin, rxResumeConfig);

var toolAgentPlugin = app.Services.GetRequiredService<ToolAgentPlugin>();
var toolAgentConfig = app.Services.GetRequiredService<IOptions<ToolAgentConfig>>().Value;
await pluginManager.RegisterPlugin(toolAgentPlugin, toolAgentConfig);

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

// Register plugin routes with the application. A disabled plugin is neither initialized nor routed
// (IPluginConfig.Enabled), so its install, update, restart and backend operations stay unreachable.
foreach (var (plugin, config) in new (IPlugin, IPluginConfig)[]
{
    (openCliPlugin, openCliConfig),
    (flareSolverrPlugin, flareSolverrConfig),
    (jobSpyPlugin, jobSpyConfig),
    (resumeMatcherPlugin, resumeMatcherConfig),
    (aiCounselPlugin, aiCounselConfig),
    (linkedInMcpPlugin, linkedInMcpConfig),
    (linkedInEasyApplyPlugin, linkedInEasyApplyConfig),
    (jobFunnelPlugin, jobFunnelConfig),
    (jobSyncPlugin, jobSyncConfig),
    (linkedInJobsScraperPlugin, linkedInJobsScraperConfig),
    (selfImproverPlugin, selfImproverConfig),
    (toolAgentPlugin, toolAgentConfig)
})
{
    if (config.Enabled)
        plugin.RegisterRoutes(app);
}

// ---------------------------------------------------------------------------
// Middleware pipeline (order matters)
// ---------------------------------------------------------------------------
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStaticFiles();

// Authentication must run before authorization and before antiforgery/endpoint execution.
app.UseAuthentication();
app.UseAuthorization();

// Proxy logging middleware captures request/response bodies for /proxy/* routes.
// Placed after authorization so rejected (401/403) requests never have their bodies captured,
// and after the exception handler so unhandled errors still get a proper error page.
app.UseMiddleware<ProxyLoggingMiddleware>();

app.UseAntiforgery();
app.MapOpenApi().RequireAuthorization(GatewayScopes.InternalPolicy);

// ---------------------------------------------------------------------------
// Initialize proxy registry
// ---------------------------------------------------------------------------
var proxyRegistry = app.Services.GetRequiredService<ProxyApiRegistry>();
await proxyRegistry.LoadFromDatabaseAsync();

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
}).AllowAnonymous(); // Reveals nothing but process liveness; safe for external probes.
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
    if (accountMode is not null && AccountMode.IdentifierError("Key", "/api/settings", setting.Key) is { } keyError)
        return Results.BadRequest(new { Error = keyError });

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

api.MapPost("/proxy/apis", async (ProxyApiConfig config, ProxyApiRegistry reg) =>
{
    if (string.IsNullOrWhiteSpace(config.Name) || string.IsNullOrWhiteSpace(config.BaseUrl))
        return Results.BadRequest(new { Error = "Name and BaseUrl are required." });
    if (accountMode is not null && AccountMode.IdentifierError("Name", "/api/proxy/apis", config.Name) is { } nameError)
        return Results.BadRequest(new { Error = nameError });
    if (!Uri.TryCreate(config.BaseUrl, UriKind.Absolute, out var uri) ||
        (uri.Scheme != "http" && uri.Scheme != "https"))
        return Results.BadRequest(new { Error = "BaseUrl must be a valid http or https URL." });
    if (accountMode is null)
        await reg.AddOrUpdateAsync(config);
    else if (await accountMode.SaveConnectionAsync(reg, config) is { } refused)
        return Results.BadRequest(new { Error = refused });
    return Results.Ok(config);
});

api.MapDelete("/proxy/apis/{name}", async (string name, ProxyApiRegistry reg) =>
    await (accountMode is null ? reg.RemoveAsync(name) : accountMode.DeleteConnectionAsync(reg, name))
        ? Results.Ok() : Results.NotFound());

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

// -- Local Apps ---------------------------------------------------------------
api.MapGet("/local-apps", async (LocalAppService svc, CancellationToken ct) =>
    Results.Ok(await svc.GetAllAsync(ct)));

api.MapGet("/local-apps/{id:int}", async (int id, LocalAppService svc, CancellationToken ct) =>
{
    var app = await svc.GetByIdAsync(id, ct);
    return app is null ? Results.NotFound() : Results.Ok(app);
});

api.MapPost("/local-apps", async (LocalAppEntity app, LocalAppService svc, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(app.Name) || string.IsNullOrWhiteSpace(app.LocalPath))
        return Results.BadRequest(new { Error = "Name and LocalPath are required." });
    var created = await svc.AddAsync(app, ct);
    return Results.Ok(created);
});

api.MapPut("/local-apps/{id:int}", async (int id, LocalAppEntity input, LocalAppService svc, CancellationToken ct) =>
{
    var existing = await svc.GetByIdAsync(id, ct);
    if (existing is null) return Results.NotFound();

    // Patch only user-editable fields, preserve tracking timestamps
    existing.Name = input.Name;
    existing.LocalPath = input.LocalPath;
    existing.Description = input.Description;
    existing.GitRemoteUrl = input.GitRemoteUrl;
    existing.GitBranch = input.GitBranch;
    existing.LaunchCommand = input.LaunchCommand;
    existing.AppType = input.AppType;
    existing.Port = input.Port;
    existing.IsEnabled = input.IsEnabled;

    await svc.UpdateAsync(existing, ct);
    return Results.Ok(existing);
});

api.MapDelete("/local-apps/{id:int}", async (int id, LocalAppService svc, AppProcessManager pm, CancellationToken ct) =>
{
    pm.Stop(id);  // Stop any running processes before deleting
    await svc.DeleteAsync(id, ct);
    return Results.Ok();
});

api.MapPost("/local-apps/{id:int}/pull", async (int id, LocalAppService svc, CancellationToken ct) =>
{
    var app = await svc.GetByIdAsync(id, ct);
    if (app is null) return Results.NotFound();
    var result = await svc.PullAsync(app, ct);
    return Results.Ok(result);
});

api.MapPost("/local-apps/{id:int}/push", async (int id, LocalAppService svc, CancellationToken ct) =>
{
    var app = await svc.GetByIdAsync(id, ct);
    if (app is null) return Results.NotFound();
    var result = await svc.PushAsync(app, ct);
    return Results.Ok(result);
});

api.MapPost("/local-apps/scan", async (ScanRequest req, AppScannerService scanner, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.FolderPath))
        return Results.BadRequest(new { Error = "FolderPath is required." });
    var apps = await scanner.ScanFolderAsync(req.FolderPath, ct);
    return Results.Ok(apps);
});

api.MapPost("/local-apps/{id:int}/launch", async (int id, LocalAppService svc, AppProcessManager pm, CancellationToken ct) =>
{
    var app = await svc.GetByIdAsync(id, ct);
    if (app is null) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(app.LaunchCommand))
        return Results.BadRequest(new { Error = "No launch command configured." });
    var ok = pm.Launch(app.Id, app.Name, app.LaunchCommand, app.LocalPath);
    return ok ? Results.Ok(new { Pid = pm.GetPid(app.Id) }) : Results.StatusCode(500);
});

api.MapPost("/local-apps/{id:int}/stop", (int id, AppProcessManager pm) =>
{
    pm.Stop(id);
    return Results.Ok();
});

// -- Local App Components -------------------------------------------------------
api.MapGet("/local-apps/{id:int}/components", async (int id, LocalAppService svc, CancellationToken ct) =>
    Results.Ok(await svc.GetComponentsAsync(id, ct)));

api.MapPost("/local-apps/{id:int}/components", async (int id, AppComponentEntity comp, LocalAppService svc, CancellationToken ct) =>
{
    comp.LocalAppId = id;
    var created = await svc.AddComponentAsync(comp, ct);
    return Results.Ok(created);
});

api.MapPut("/local-apps/components/{compId:int}", async (int compId, AppComponentEntity comp, LocalAppService svc, CancellationToken ct) =>
{
    comp.Id = compId;
    await svc.UpdateComponentAsync(comp, ct);
    return Results.Ok(comp);
});

api.MapDelete("/local-apps/components/{compId:int}", async (int compId, LocalAppService svc, CancellationToken ct) =>
{
    await svc.DeleteComponentAsync(compId, ct);
    return Results.Ok();
});

// -- Local App Documentation ------------------------------------------------
api.MapGet("/local-apps/{id:int}/docs", async (int id, LocalAppService svc, CancellationToken ct) =>
{
    var app = await svc.GetByIdAsync(id, ct);
    if (app is null) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(app.LocalPath) || !Directory.Exists(app.LocalPath))
        return Results.NotFound(new { Error = "App directory not found." });

    var files = new List<object>();
    var rootPath = app.LocalPath;

    // README files at root
    foreach (var name in new[] { "README.md", "readme.md", "CLAUDE.md" })
    {
        var path = Path.Combine(rootPath, name);
        if (File.Exists(path))
            files.Add(new { Name = name, Path = path, Size = new FileInfo(path).Length });
    }

    // docs/ directory
    var docsDir = Path.Combine(rootPath, "docs");
    if (Directory.Exists(docsDir))
    {
        foreach (var f in Directory.GetFiles(docsDir, "*.md").OrderBy(Path.GetFileName))
            files.Add(new { Name = $"docs/{Path.GetFileName(f)}", Path = f, Size = new FileInfo(f).Length });
    }

    return Results.Ok(new { AppName = app.Name, LocalPath = app.LocalPath, Files = files, Count = files.Count });
});

api.MapGet("/local-apps/{id:int}/docs/read", async (int id, string file, LocalAppService svc, CancellationToken ct) =>
{
    var app = await svc.GetByIdAsync(id, ct);
    if (app is null) return Results.NotFound();

    // Security: resolve and verify path is within app directory
    var fullPath = Path.GetFullPath(file);
    var appPath = Path.GetFullPath(app.LocalPath);
    if (!fullPath.StartsWith(appPath, StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { Error = "Path outside app directory." });
    if (!File.Exists(fullPath))
        return Results.NotFound(new { Error = "File not found." });

    var content = await File.ReadAllTextAsync(fullPath, ct);
    if (content.Length > 100_000)
        content = content[..100_000] + "\n\n--- Truncated (100KB limit) ---";

    return Results.Ok(new { File = file, Name = Path.GetFileName(file), Content = content, Size = content.Length });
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
    GatewayCredentialFilter credentialFilter,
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

    // Custom transformer drops the gateway's own credential and injects default headers on the outgoing request
    var transformer = new ProxyHttpTransformer(apiName, apiConfig.DefaultHeaders, credentialFilter);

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
if (accountMode is null)
{
    app.MapRazorComponents<App>()
        .AddInteractiveServerRenderMode();
}

// ---------------------------------------------------------------------------
// Graceful shutdown: clean up plugins and managed processes (#53)
// ---------------------------------------------------------------------------
if (accountMode is null) app.Lifetime.ApplicationStopping.Register(() =>
{
    var shutdownLogger = app.Services.GetRequiredService<ILogger<Program>>();

    // Shutdown all plugins (Docker containers, child processes, etc.)
    try
    {
        shutdownLogger.LogInformation("Shutting down all plugins...");
        var pluginMgr = app.Services.GetRequiredService<PluginManager>();
        pluginMgr.ShutdownAllAsync(CancellationToken.None).GetAwaiter().GetResult();
        shutdownLogger.LogInformation("All plugins shut down successfully.");
    }
    catch (Exception ex)
    {
        shutdownLogger.LogError(ex, "Error shutting down plugins");
    }

    // Dispose managed app processes
    try
    {
        shutdownLogger.LogInformation("Disposing managed app processes...");
        var pm = app.Services.GetRequiredService<AppProcessManager>();
        pm.Dispose();
        shutdownLogger.LogInformation("Managed app processes disposed.");
    }
    catch (Exception ex)
    {
        shutdownLogger.LogError(ex, "Error disposing app processes");
    }
});

app.Run();
