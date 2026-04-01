using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.LinkedInMcp.Instructions;

namespace ToolGateway.Plugins.LinkedInMcp;

/// <summary>
/// Gateway plugin that provides documentation and local repository management for the LinkedIn MCP Server.
/// Full ToolGateway integration is not yet active — this plugin clones the repo locally and serves docs.
/// </summary>
public sealed class LinkedInMcpPlugin : PluginBase<LinkedInMcpConfig>
{
    public LinkedInMcpPlugin(ILogger<LinkedInMcpPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "linkedin-mcp",
        DisplayName: "LinkedIn MCP Server",
        Description: "MCP server for scraping LinkedIn profiles, companies, and jobs — works with Claude and other AI assistants",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/stickerdaniel/linkedin-mcp-server",
        Author: "stickerdaniel",
        Tags: ["linkedin", "mcp", "scraping", "profiles", "jobs", "ai"]);

    /// <inheritdoc />
    public override void RegisterServices(IServiceCollection services)
    {
        // Documentation-only plugin: no additional services required.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/linkedin-mcp")
            .WithTags("LinkedInMcp");

        group.MapGet("/status", () =>
        {
            var localPath = Config.LocalPath ?? string.Empty;
            var installed = !string.IsNullOrWhiteSpace(localPath)
                && Directory.Exists(Path.Combine(localPath, ".git"));

            return Results.Ok(new
            {
                Plugin = Metadata.Name,
                Status = Status.ToString(),
                RepositoryUrl = Config.RepositoryUrl,
                LocalPath = localPath,
                Installed = installed
            });
        })
        .WithName("GetLinkedInMcpStatus")
        .WithDescription("Returns the plugin status, repository path, and whether the repo has been cloned locally");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        LinkedInMcpInstructions.GetAll();
}
