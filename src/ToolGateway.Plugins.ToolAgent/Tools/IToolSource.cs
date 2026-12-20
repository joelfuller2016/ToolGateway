using System.Text.Json;

namespace ToolGateway.Plugins.ToolAgent.Tools;

/// <summary>
/// A provider of tools (for example an MCP server). Implementations must be safe for concurrent use.
/// </summary>
public interface IToolSource : IAsyncDisposable
{
    /// <summary>Unique source name used to prefix gateway tool names.</summary>
    string Name { get; }

    /// <summary>Lists the tools this source exposes (after any source-level filtering).</summary>
    /// <param name="ct">Fires at the listing timeout, when the registry stops waiting; honoring it ends the work too.</param>
    Task<IReadOnlyList<SourceTool>> ListToolsAsync(CancellationToken ct);

    /// <summary>Invokes a tool by its source-local name.</summary>
    Task<SourceToolResult> CallToolAsync(
        string toolName,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken ct);
}
