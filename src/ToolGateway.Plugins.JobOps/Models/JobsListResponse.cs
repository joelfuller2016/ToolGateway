using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.JobOps.Models;

/// <summary>
/// Response from the job-ops jobs list API.
/// </summary>
public sealed class JobsListResponse
{
    [JsonPropertyName("jobs")]
    public List<JobOpsJob> Jobs { get; set; } = [];

    [JsonPropertyName("total")]
    public int Total { get; set; }
}
