using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.JobOps.Models;

/// <summary>
/// Response from a pipeline run.
/// </summary>
public sealed class PipelineRunResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("jobsDiscovered")]
    public int JobsDiscovered { get; set; }

    [JsonPropertyName("jobsProcessed")]
    public int JobsProcessed { get; set; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }

    [JsonPropertyName("startedAt")]
    public string? StartedAt { get; set; }

    [JsonPropertyName("completedAt")]
    public string? CompletedAt { get; set; }
}
