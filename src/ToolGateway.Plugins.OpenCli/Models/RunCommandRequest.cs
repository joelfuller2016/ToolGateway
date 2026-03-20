namespace ToolGateway.Plugins.OpenCli.Models;

/// <summary>
/// Request payload to execute an OpenCLI command.
/// </summary>
/// <param name="Site">Target site (e.g. "hackernews", "github").</param>
/// <param name="Command">Command name to execute on the site.</param>
/// <param name="Args">Positional arguments passed to the command.</param>
/// <param name="Format">Output format - defaults to "json".</param>
public sealed record RunCommandRequest(
    string Site,
    string Command,
    string[] Args,
    string Format = "json");
