namespace ToolGateway.Plugins.JobSpy.Models;

/// <summary>
/// Response payload from a job search scrape operation.
/// </summary>
public sealed class JobSearchResponse
{
    /// <summary>List of job results returned from the scrape.</summary>
    public List<JobResult> Jobs { get; set; } = [];

    /// <summary>Total number of results found across all sites.</summary>
    public int TotalResults { get; set; }

    /// <summary>Repeated posting URLs removed from this response.</summary>
    public int DuplicatesRemoved { get; set; }

    /// <summary>Error message if the scrape operation failed, otherwise null.</summary>
    public string? Error { get; set; }

    /// <summary>Wall-clock seconds elapsed during the scrape operation.</summary>
    public double ElapsedSeconds { get; set; }
}
