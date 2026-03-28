namespace ToolGateway.Plugins.JobSpy.Models;

/// <summary>
/// Request payload for a job search scrape operation.
/// </summary>
/// <param name="SearchTerm">Keywords or job title to search for.</param>
/// <param name="Location">Geographic location to search (e.g. "San Francisco, CA").</param>
/// <param name="SiteName">Comma-separated list of sites to scrape (e.g. "indeed,linkedin,glassdoor").</param>
/// <param name="ResultsWanted">Maximum number of results to return per site.</param>
/// <param name="Country">Country code for the search (e.g. "USA", "UK").</param>
/// <param name="IsRemote">When true, filter for remote-only positions.</param>
/// <param name="JobType">Optional job type filter (e.g. "fulltime", "parttime", "contract").</param>
/// <param name="HoursOld">Only return jobs posted within this many hours.</param>
/// <param name="ProxyUrl">Optional proxy URL to use for this specific request.</param>
/// <param name="Offset">Number of results to skip for pagination.</param>
public sealed record JobSearchRequest(
    string SearchTerm,
    string? Location = null,
    string? SiteName = null,
    int ResultsWanted = 20,
    string Country = "USA",
    bool? IsRemote = null,
    string? JobType = null,
    int? HoursOld = null,
    string? ProxyUrl = null,
    int Offset = 0);
