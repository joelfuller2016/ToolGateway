using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.FlareSolverr.Models;

/// <summary>
/// Response from FlareSolverr session management commands.
/// </summary>
public sealed class SessionResponse
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "";

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonPropertyName("sessions")]
    public List<string>? Sessions { get; set; }
}
