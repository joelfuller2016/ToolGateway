using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.JobOps.Models;

/// <summary>
/// A job listing from job-ops.
/// </summary>
public sealed class JobOpsJob
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("employer")]
    public string Employer { get; set; } = "";

    [JsonPropertyName("location")]
    public string? Location { get; set; }

    [JsonPropertyName("salary")]
    public string? Salary { get; set; }

    [JsonPropertyName("jobUrl")]
    public string JobUrl { get; set; } = "";

    [JsonPropertyName("source")]
    public string Source { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "discovered";

    [JsonPropertyName("suitabilityScore")]
    public double? SuitabilityScore { get; set; }

    [JsonPropertyName("suitabilityReason")]
    public string? SuitabilityReason { get; set; }

    [JsonPropertyName("tailoredSummary")]
    public string? TailoredSummary { get; set; }

    [JsonPropertyName("tailoredHeadline")]
    public string? TailoredHeadline { get; set; }

    [JsonPropertyName("isRemote")]
    public bool? IsRemote { get; set; }

    [JsonPropertyName("discoveredAt")]
    public string? DiscoveredAt { get; set; }

    [JsonPropertyName("appliedAt")]
    public string? AppliedAt { get; set; }
}
