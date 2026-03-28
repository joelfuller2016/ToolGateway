using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.FlareSolverr.Models;

/// <summary>
/// Response from a FlareSolverr solve request.
/// </summary>
public sealed class SolveResponse
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "";

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonPropertyName("startTimestamp")]
    public long StartTimestamp { get; set; }

    [JsonPropertyName("endTimestamp")]
    public long EndTimestamp { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("solution")]
    public SolveSolution? Solution { get; set; }
}

/// <summary>
/// The solution data returned by FlareSolverr after solving a challenge.
/// </summary>
public sealed class SolveSolution
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("status")]
    public int Status { get; set; }

    [JsonPropertyName("headers")]
    public Dictionary<string, string>? Headers { get; set; }

    [JsonPropertyName("response")]
    public string Response { get; set; } = "";

    [JsonPropertyName("cookies")]
    public List<SolveCookie>? Cookies { get; set; }

    [JsonPropertyName("userAgent")]
    public string? UserAgent { get; set; }
}

/// <summary>
/// Cookie returned in a FlareSolverr solution.
/// </summary>
public sealed class SolveCookie
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";

    [JsonPropertyName("domain")]
    public string? Domain { get; set; }

    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("expires")]
    public double? Expires { get; set; }

    [JsonPropertyName("httpOnly")]
    public bool HttpOnly { get; set; }

    [JsonPropertyName("secure")]
    public bool Secure { get; set; }
}
