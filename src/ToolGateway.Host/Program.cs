using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Host.Components;
using ToolGateway.Host.Services;
using ToolGateway.Plugins.OpenCli;
using ToolGateway.Plugins.OpenCli.HealthChecks;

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

// ---------------------------------------------------------------------------
// OpenCLI plugin registration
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
// Health checks
// ---------------------------------------------------------------------------
builder.Services.AddHealthChecks()
    .AddCheck<NodeHealthCheck>("opencli-node", tags: ["plugin", "opencli"])
    .AddCheck<DaemonHealthCheck>("opencli-daemon", tags: ["plugin", "opencli"])
    .AddCheck<ExtensionHealthCheck>("opencli-extension", tags: ["plugin", "opencli"]);

// ---------------------------------------------------------------------------
// Build
// ---------------------------------------------------------------------------
var app = builder.Build();

// ---------------------------------------------------------------------------
// Initialize plugins
// ---------------------------------------------------------------------------
var pluginManager = app.Services.GetRequiredService<PluginManager>();
var openCliPlugin = app.Services.GetRequiredService<OpenCliPlugin>();
var openCliConfig = app.Services.GetRequiredService<IOptions<OpenCliConfig>>().Value;

await pluginManager.RegisterPlugin(openCliPlugin, openCliConfig);
await pluginManager.InitializeAllAsync(CancellationToken.None);

// Register plugin routes with the application
openCliPlugin.RegisterRoutes(app);

// ---------------------------------------------------------------------------
// Middleware pipeline
// ---------------------------------------------------------------------------
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStaticFiles();
app.UseAntiforgery();
app.MapOpenApi();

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
    async (string plugin, GitUpdateService git, IPluginManager pm, CancellationToken ct) =>
    {
        // Resolve plugin config to obtain repo URL and local path.
        var pluginInstance = pm.GetPlugin(plugin);
        if (pluginInstance is null)
            return Results.NotFound(new { Error = $"Plugin '{plugin}' not found." });

        // Extract IPluginConfig properties via reflection (generic type is erased).
        var configType = pluginInstance.GetType().GetProperty("Config",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var config = configType?.GetValue(pluginInstance) as IPluginConfig;

        if (config is null || string.IsNullOrWhiteSpace(config.RepositoryUrl) || string.IsNullOrWhiteSpace(config.LocalPath))
        {
            return Results.BadRequest(new { Error = "Plugin does not have a configured repository URL or local path." });
        }

        var updateResult = await git.UpdatePluginRepoAsync(config.RepositoryUrl, config.LocalPath, ct);
        return Results.Ok(updateResult);
    });

// ---------------------------------------------------------------------------
// Blazor
// ---------------------------------------------------------------------------
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
