using System.Text.Json;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Contracts.Models;
using ToolGateway.Plugins.SelfImprover;
using ToolGateway.Plugins.ToolAgent;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Host.Services;

/// <summary>Fetches evidence through the same registry used by the agent and direct tool API.</summary>
public sealed class McpResearchSourceRetriever(ToolRegistry registry, ToolAgentPlugin agent, IOptions<SelfImproverConfig> options) : IResearchSourceRetriever
{
    public async Task<IReadOnlyList<RetrievedResearchDocument>> RetrieveAsync(IReadOnlyList<string> urls, CancellationToken ct)
    {
        var config = options.Value;
        if (agent.Status != PluginStatus.Ready)
            return urls.Select(url => new RetrievedResearchDocument(url, null, DateTimeOffset.UtcNow, "catalog_unavailable")).ToList();
        if (urls.Count > Math.Clamp(config.MaxResearchSources, 1, 8))
            throw new InvalidOperationException("Research source budget exceeded.");
        var documents = new List<RetrievedResearchDocument>();
        foreach (var url in urls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var arguments = JsonSerializer.SerializeToElement(new { url, max_length = Math.Clamp(config.MaxResearchSourceChars, 500, 12000) });
                var result = await registry.InvokeAsync(config.ResearchFetchTool, arguments, ct);
                documents.Add(new(url, result.IsError ? null : result.Content, DateTimeOffset.UtcNow,
                    result.IsError ? "fetch_failed" : null));
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Tool errors can contain backend details. Return a stable failure code, not raw credentials/content.
                documents.Add(new(url, null, DateTimeOffset.UtcNow, "fetch_failed"));
            }
        }
        return documents;
    }
}
