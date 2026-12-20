using System.Text.Json.Serialization;

namespace ToolGateway.Plugins.JobSpy.Models;

/// <summary>
/// Represents a single job listing returned from a scrape operation.
/// </summary>
public sealed class JobResult
{
    /// <summary>Job title.</summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>Hiring company name.</summary>
    [JsonPropertyName("company")]
    public string? Company { get; set; }

    /// <summary>Job location.</summary>
    [JsonPropertyName("location")]
    public string? Location { get; set; }

    /// <summary>Full job description text.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Direct URL to the job posting.</summary>
    [JsonPropertyName("job_url")]
    public string? JobUrl { get; set; }

    /// <summary>Employer posting URL, when supplied by the upstream scraper.</summary>
    [JsonPropertyName("job_url_direct")]
    public string? JobUrlDirect { get; set; }

    /// <summary>All observed board and direct URLs for this deduplicated posting.</summary>
    [JsonPropertyName("sources")]
    public List<JobSource> Sources { get; set; } = [];

    /// <summary>Source site name (e.g. "indeed", "linkedin").</summary>
    [JsonPropertyName("site_name")]
    public string? SiteName { get; set; }

    /// <summary>Date the job was posted.</summary>
    [JsonPropertyName("date_posted")]
    public string? DatePosted { get; set; }

    /// <summary>Salary information if available.</summary>
    [JsonPropertyName("salary")]
    public string? Salary { get; set; }

    /// <summary>Type of employment (fulltime, parttime, contract, etc.).</summary>
    [JsonPropertyName("job_type")]
    public string? JobType { get; set; }

    /// <summary>Whether the position is remote.</summary>
    [JsonPropertyName("is_remote")]
    public bool? IsRemote { get; set; }

    /// <summary>URL to the company's website or profile.</summary>
    [JsonPropertyName("company_url")]
    public string? CompanyUrl { get; set; }
}

/// <summary>Source identity retained when duplicate job listings are merged.</summary>
public sealed record JobSource(string? SiteName, string? JobUrl, string? JobUrlDirect);
