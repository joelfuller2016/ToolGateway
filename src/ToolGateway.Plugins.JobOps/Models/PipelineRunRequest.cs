using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.JobOps.Models;

/// <summary>
/// Request to start a job-ops pipeline run.
/// </summary>
public sealed class PipelineRunRequest
{
    [JsonPropertyName("extractors")]
    public List<string>? Extractors { get; set; }

    [JsonPropertyName("searchTerms")]
    public List<string>? SearchTerms { get; set; }

    [JsonPropertyName("location")]
    public string? Location { get; set; }

    [JsonPropertyName("maxJobsPerSource")]
    public int? MaxJobsPerSource { get; set; }
}
