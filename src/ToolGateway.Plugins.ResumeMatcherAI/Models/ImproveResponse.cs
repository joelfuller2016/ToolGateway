using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.ResumeMatcherAI.Models;

/// <summary>
/// Response from improving a resume to better match a job description.
/// </summary>
public sealed class ImproveResponse
{
    /// <summary>
    /// The improved resume text with changes applied.
    /// </summary>
    [JsonPropertyName("improvedResume")]
    public string ImprovedResume { get; set; } = "";

    /// <summary>
    /// List of specific changes that were applied to the resume.
    /// </summary>
    [JsonPropertyName("changesApplied")]
    public List<string> ChangesApplied { get; set; } = [];

    /// <summary>
    /// Estimated ATS score improvement (0-100 points) after applying the changes.
    /// </summary>
    [JsonPropertyName("estimatedScoreImprovement")]
    public int EstimatedScoreImprovement { get; set; }
}
