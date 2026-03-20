using System.Text.Json;

namespace ToolGateway.Plugins.OpenCli.Models;

/// <summary>
/// Result of an OpenCLI command execution.
/// </summary>
/// <param name="Output">Raw standard output from the command.</param>
/// <param name="ExitCode">Process exit code (0 indicates success).</param>
/// <param name="ParsedData">Output parsed as a JSON element when the format is "json".</param>
public sealed record RunCommandResult(
    string Output,
    int ExitCode,
    JsonElement? ParsedData);
