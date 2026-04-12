using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.JobOps.Models;

/// <summary>
/// User profile from job-ops settings.
/// </summary>
public sealed class ProfileResponse
{
    [JsonPropertyName("hasProfile")]
    public bool HasProfile { get; set; }

    [JsonPropertyName("resumeText")]
    public string? ResumeText { get; set; }
}
