using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.LinkedInEasyApply.Instructions;

namespace ToolGateway.Plugins.LinkedInEasyApply;

/// <summary>
/// Gateway plugin that provides documentation and local repository management for the LinkedIn Easy Apply Bot.
/// Full ToolGateway integration is not yet active — this plugin clones the repo locally and serves docs.
/// </summary>
public sealed class LinkedInEasyApplyPlugin : PluginBase<LinkedInEasyApplyConfig>
{
    public LinkedInEasyApplyPlugin(ILogger<LinkedInEasyApplyPlugin> logger) : base(logger)
    {
    }

    /// <inheritdoc />
    public override PluginMetadata Metadata { get; } = new(
        Name: "linkedin-easy-apply",
        DisplayName: "LinkedIn Easy Apply Bot",
        Description: "Automates LinkedIn Easy Apply job applications with configurable filters and form filling",
        Version: "1.0.0",
        RepositoryUrl: "https://github.com/nicolomantini/LinkedIn-Easy-Apply-Bot",
        Author: "nicolomantini",
        Tags: ["linkedin", "auto-apply", "automation", "selenium", "jobs"]);

    /// <inheritdoc />
    public override void RegisterServices(IServiceCollection services)
    {
        // Documentation-only plugin: no additional services required.
    }

    /// <inheritdoc />
    public override void RegisterRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/linkedin-easy-apply")
            .WithTags("LinkedInEasyApply");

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
        .WithName("GetLinkedInEasyApplyStatus")
        .WithDescription("Returns the plugin status, repository path, and whether the repo has been cloned locally");
    }

    /// <inheritdoc />
    public override IReadOnlyList<PluginInstruction> GetInstructions() =>
        LinkedInEasyApplyInstructions.GetAll();
}
