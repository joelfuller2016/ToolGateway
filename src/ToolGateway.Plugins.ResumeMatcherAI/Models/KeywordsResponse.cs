using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.ResumeMatcherAI.Models;

/// <summary>
/// Response from extracting ATS keywords from a job description.
/// </summary>
public sealed class KeywordsResponse
{
    /// <summary>
    /// Keywords that are explicitly required for the position.
    /// </summary>
    [JsonPropertyName("requiredKeywords")]
    public List<string> RequiredKeywords { get; set; } = [];

    /// <summary>
    /// Keywords that are preferred but not strictly required.
    /// </summary>
    [JsonPropertyName("preferredKeywords")]
    public List<string> PreferredKeywords { get; set; } = [];

    /// <summary>
    /// Technical skills extracted from the job description.
    /// </summary>
    [JsonPropertyName("technicalSkills")]
    public List<string> TechnicalSkills { get; set; } = [];

    /// <summary>
    /// Soft skills extracted from the job description.
    /// </summary>
    [JsonPropertyName("softSkills")]
    public List<string> SoftSkills { get; set; } = [];
}
