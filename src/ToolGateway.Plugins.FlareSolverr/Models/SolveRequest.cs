using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.FlareSolverr.Models;

/// <summary>
/// Request to solve a Cloudflare-protected URL via FlareSolverr.
/// </summary>
public sealed class SolveRequest
{
    /// <summary>
    /// The URL to solve.
    /// </summary>
    public required string Url { get; set; }

    /// <summary>
    /// FlareSolverr command: "request.get" or "request.post".
    /// </summary>
    public string Cmd { get; set; } = "request.get";

    /// <summary>
    /// Maximum time in milliseconds to wait for the solve.
    /// </summary>
    public int? MaxTimeout { get; set; }

    /// <summary>
    /// Optional POST data when using request.post.
    /// </summary>
    public string? PostData { get; set; }

    /// <summary>
    /// Optional cookies to send with the request.
    /// </summary>
    public List<CookieParam>? Cookies { get; set; }

    /// <summary>
    /// Optional proxy URL to use.
    /// </summary>
    public string? Proxy { get; set; }

    /// <summary>
    /// Optional session ID to reuse a browser session.
    /// </summary>
    public string? Session { get; set; }
}

/// <summary>
/// Cookie parameter for FlareSolverr requests.
/// </summary>
public sealed class CookieParam
{
    public required string Name { get; set; }
    public required string Value { get; set; }
    public string? Domain { get; set; }
    public string? Path { get; set; }
}
