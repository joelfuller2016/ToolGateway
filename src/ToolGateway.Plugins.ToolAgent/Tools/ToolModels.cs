using System.Text.Json;

namespace ToolGateway.Plugins.ToolAgent.Tools;

/// <summary>A tool as reported by its source, before gateway naming is applied.</summary>
/// <param name="Name">Tool name as known to the source.</param>
/// <param name="Description">Source-provided description, if any.</param>
/// <param name="InputSchema">JSON Schema for the tool arguments.</param>
public sealed record SourceTool(string Name, string? Description, JsonElement InputSchema);

/// <summary>Raw outcome of a tool call from a source.</summary>
/// <param name="IsError">True when the tool reported an error.</param>
/// <param name="Text">Textual tool output.</param>
public sealed record SourceToolResult(bool IsError, string Text)
{
    /// <summary>
    /// False when <see cref="Text"/> holds no text from the tool itself, only gateway placeholders for omitted
    /// non-text content such as images, audio or resources.
    /// </summary>
    public bool HasTextContent { get; init; } = true;
}

/// <summary>A tool exposed by the gateway.</summary>
/// <param name="Name">Gateway-unique, OpenAI-compatible function name (<c>source__tool</c>).</param>
/// <param name="Source">Name of the source (MCP server) that owns the tool.</param>
/// <param name="OriginalName">Tool name as known to the source.</param>
/// <param name="Description">Description shown to models.</param>
/// <param name="InputSchema">JSON Schema object for the tool arguments.</param>
public sealed record ToolDescriptor(
    string Name,
    string Source,
    string OriginalName,
    string Description,
    JsonElement InputSchema);

/// <summary>Health of one tool source at the time the catalog was built.</summary>
/// <param name="Name">Source name.</param>
/// <param name="Healthy">True when the source listed its tools successfully.</param>
/// <param name="ToolCount">Number of tools exposed from the source.</param>
/// <param name="Error">Failure summary when unhealthy.</param>
public sealed record ToolSourceStatus(string Name, bool Healthy, int ToolCount, string? Error);

/// <summary>A snapshot of all tools available through the gateway.</summary>
/// <param name="Tools">Exposed tools.</param>
/// <param name="Sources">Per-source status.</param>
/// <param name="RetrievedAt">When the snapshot was built.</param>
public sealed record ToolCatalog(
    IReadOnlyList<ToolDescriptor> Tools,
    IReadOnlyList<ToolSourceStatus> Sources,
    DateTimeOffset RetrievedAt);

/// <summary>Result of invoking a gateway tool.</summary>
/// <param name="Name">Gateway tool name.</param>
/// <param name="IsError">True when the tool failed, timed out, or reported an error.</param>
/// <param name="Content">Tool output (possibly truncated).</param>
/// <param name="Truncated">True when output exceeded the configured limit.</param>
/// <param name="Duration">Wall-clock time spent on the call.</param>
public sealed record ToolInvocationResult(
    string Name,
    bool IsError,
    string Content,
    bool Truncated,
    TimeSpan Duration)
{
    /// <summary>
    /// True when <see cref="Content"/> includes text the tool itself returned; false when it holds only gateway
    /// placeholders for omitted non-text content, or a gateway error message.
    /// </summary>
    public bool HasTextContent { get; init; } = true;
}

/// <summary>Thrown when a tool name does not exist in the catalog.</summary>
public sealed class UnknownToolException(string name)
    : Exception($"Tool '{name}' is not available.")
{
    /// <summary>The requested tool name.</summary>
    public string ToolName { get; } = name;
}

/// <summary>Thrown when tool arguments are structurally invalid for the tool's schema.</summary>
public sealed class ToolArgumentException(string message) : Exception(message);
