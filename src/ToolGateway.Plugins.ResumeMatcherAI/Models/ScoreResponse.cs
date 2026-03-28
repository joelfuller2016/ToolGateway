using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.ResumeMatcherAI.Models;

/// <summary>
/// Response from scoring a resume against a job description.
/// </summary>
public sealed class ScoreResponse
{
    /// <summary>
    /// ATS match score from 0 (no match) to 100 (perfect match).
    /// </summary>
    [JsonPropertyName("score")]
    public int Score { get; set; }

    /// <summary>
    /// Human-readable summary of the scoring analysis.
    /// </summary>
    [JsonPropertyName("summary")]
    public string Summary { get; set; } = "";

    /// <summary>
    /// Keywords from the job description that were found in the resume.
    /// </summary>
    [JsonPropertyName("matchingKeywords")]
    public List<string> MatchingKeywords { get; set; } = [];

    /// <summary>
    /// Keywords from the job description that were not found in the resume.
    /// </summary>
    [JsonPropertyName("missingKeywords")]
    public List<string> MissingKeywords { get; set; } = [];

    /// <summary>
    /// Strengths identified in the resume relative to the job description.
    /// </summary>
    [JsonPropertyName("strengths")]
    public List<string> Strengths { get; set; } = [];

    /// <summary>
    /// Gaps or weaknesses identified in the resume relative to the job description.
    /// </summary>
    [JsonPropertyName("gaps")]
    public List<string> Gaps { get; set; } = [];
}
