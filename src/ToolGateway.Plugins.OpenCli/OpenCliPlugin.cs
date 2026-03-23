using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.OpenCli.Instructions;
using ToolGateway.Plugins.OpenCli.Models;

namespace ToolGateway.Plugins.OpenCli;

/// <summary>
/// Gateway plugin that integrates OpenCLI - AI-native browser automation that makes any website your CLI.
/// </summary>
public sealed class OpenCliPlugin : PluginBase<OpenCliConfig>
{
    public OpenCliPlugin(ILogger<OpenCliPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "opencli",
        DisplayName: "OpenCLI",
        Description: "AI-native browser automation - make any website your CLI",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/jackwener/opencli.git",
        Author: "jackwener",
        Tags: ["cli", "browser-automation", "ai", "chrome-extension"]);

    /// <inheritdoc />
    /// <remarks>
    /// Services are registered manually in Program.cs before Build() because
    /// DI registration must happen before the service provider is created.
    /// This method is intentionally empty to avoid duplicate registrations.
    /// </remarks>
    public override void RegisterServices(IServiceCollection services)
    {
        // No-op: OpenCliService, DaemonManager, and HostedService are registered
        // in Program.cs before Build(). See the "OpenCLI plugin services" section.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/opencli")
            .WithTags("OpenCLI");

        group.MapGet("/status", async (OpenCliService svc, DaemonManager daemon, CancellationToken ct) =>
        {
            var status = await svc.GetStatusAsync(ct);
            return Results.Ok(new
            {
                status.IsRunning,
                status.ExtensionConnected,
                status.PendingCommands,
                status.Port,
                status.ProcessId,
                status.Uptime,
                Installed = daemon.IsInstalled,
                InstalledVersion = daemon.InstalledVersion,
                InstallError = daemon.InstallError
            });
        })
        .WithName("GetOpenCliStatus")
        .WithDescription("Returns the current daemon and installation status");

        group.MapGet("/commands", async (OpenCliService svc, CancellationToken ct) =>
        {
            var commands = await svc.ListCommandsAsync(ct);
            return Results.Ok(commands);
        })
        .WithName("ListOpenCliCommands")
        .WithDescription("Lists all available OpenCLI commands");

        group.MapPost("/run", async (RunCommandRequest request, OpenCliService svc, CancellationToken ct) =>
        {
            var result = await svc.RunCommandAsync(request, ct);
            return result.ExitCode == 0
                ? Results.Ok(result)
                : Results.UnprocessableEntity(result);
        })
        .WithName("RunOpenCliCommand")
        .WithDescription("Executes an OpenCLI command against a target site");

        group.MapPost("/explore", async (ExploreRequest request, OpenCliService svc, CancellationToken ct) =>
        {
            var result = await svc.ExploreAsync(request, ct);
            return Results.Ok(result);
        })
        .WithName("ExploreOpenCli")
        .WithDescription("Explores a website and generates an OpenCLI manifest");

        group.MapPost("/update", async (OpenCliService svc, CancellationToken ct) =>
        {
            var output = await svc.UpdateFromGitAsync(ct);
            return Results.Ok(new { output });
        })
        .WithName("UpdateOpenCli")
        .WithDescription("Updates the local OpenCLI repository via git pull and npm install");

        group.MapGet("/logs", async (OpenCliService svc, CancellationToken ct) =>
        {
            var logs = await svc.GetLogsAsync(ct);
            return Results.Ok(new { logs });
        })
        .WithName("GetOpenCliLogs")
        .WithDescription("Returns the OpenCLI daemon logs");

        group.MapPost("/install", async (DaemonManager daemon, CancellationToken ct) =>
        {
            var success = await daemon.ReinstallAsync(ct);
            return success
                ? Results.Ok(new { Installed = true, Version = daemon.InstalledVersion })
                : Results.UnprocessableEntity(new { Installed = false, Error = daemon.InstallError });
        })
        .WithName("InstallOpenCli")
        .WithDescription("Installs or reinstalls the OpenCLI npm package globally");

        group.MapPost("/restart", async (DaemonManager daemon, CancellationToken ct) =>
        {
            await daemon.RestartAsync(ct);
            return Results.Ok(new { Restarted = true });
        })
        .WithName("RestartOpenCliDaemon")
        .WithDescription("Restarts the OpenCLI daemon process");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        OpenCliInstructions.GetAll();
}
