namespace ToolGateway.Plugins.OpenCli.Models;

/// <summary>
/// Describes a single command available through OpenCLI.
/// </summary>
/// <param name="Site">Target website or service the command operates against.</param>
/// <param name="Name">Command name used when invoking via the CLI.</param>
/// <param name="Description">Human-readable description of the command.</param>
/// <param name="Strategy">Automation strategy (e.g. "api", "browser", "hybrid").</param>
/// <param name="RequiresBrowser">Whether the command requires a live browser session.</param>
/// <param name="Arguments">Ordered list of argument names the command accepts.</param>
public sealed record OpenCliCommandInfo(
    string Site,
    string Name,
    string Description,
    string Strategy,
    bool RequiresBrowser,
    IReadOnlyList<string> Arguments);
