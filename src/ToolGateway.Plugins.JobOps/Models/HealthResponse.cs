using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.JobOps.Models;

/// <summary>
/// Health check response from job-ops.
/// </summary>
public sealed class HealthResponse
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "";

    [JsonPropertyName("timestamp")]
    public string? Timestamp { get; set; }
}
