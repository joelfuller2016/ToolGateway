using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Plugins.JobOps.Models;

namespace ToolGateway.Plugins.JobOps;

/// <summary>
/// HTTP client service for interacting with the job-ops REST API.
/// Wraps all major job-ops endpoints: jobs, pipeline, profile, settings, and post-application tracking.
/// </summary>
public sealed class JobOpsService : IDisposable
{
    private readonly ILogger<JobOpsService> _logger;
    private readonly JobOpsConfig _config;
    private readonly HttpClient _httpClient;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public JobOpsService(ILogger<JobOpsService> logger, IOptions<JobOpsConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri($"http://localhost:{_config.HostPort}"),
            Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds)
        };

        // Configure Basic Auth if credentials are set
        if (!string.IsNullOrWhiteSpace(_config.BasicAuthUser) &&
            !string.IsNullOrWhiteSpace(_config.BasicAuthPassword))
        {
            var encoded = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{_config.BasicAuthUser}:{_config.BasicAuthPassword}"));
            _httpClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Basic", encoded);
        }
    }

    // ── Health ────────────────────────────────────────────────

    /// <summary>Checks if the job-ops instance is healthy.</summary>
    public async Task<HealthResponse?> GetHealthAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/health", ct);
            response.EnsureSuccessStatusCode();
            return await Deserialize<HealthResponse>(response, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "JobOps health check failed");
            return null;
        }
    }

    // ── Jobs ─────────────────────────────────────────────────

    /// <summary>Lists jobs with optional filtering and pagination.</summary>
    public async Task<JobsListResponse> GetJobsAsync(
        string? status = null,
        string? source = null,
        string? search = null,
        int limit = 50,
        int offset = 0,
        string sortBy = "discoveredAt",
        string sortOrder = "desc",
        CancellationToken ct = default)
    {
        var query = $"/api/jobs?limit={limit}&offset={offset}&sortBy={sortBy}&sortOrder={sortOrder}";
        if (!string.IsNullOrWhiteSpace(status)) query += $"&status={status}";
        if (!string.IsNullOrWhiteSpace(source)) query += $"&source={source}";
        if (!string.IsNullOrWhiteSpace(search)) query += $"&search={Uri.EscapeDataString(search)}";

        return await GetAsync<JobsListResponse>(query, ct) ?? new JobsListResponse();
    }

    /// <summary>Gets a single job by ID.</summary>
    public async Task<JobOpsJob?> GetJobAsync(string jobId, CancellationToken ct = default)
    {
        return await GetAsync<JobOpsJob>($"/api/jobs/{jobId}", ct);
    }

    /// <summary>Updates a job's status.</summary>
    public async Task<bool> UpdateJobStatusAsync(string jobId, string status, CancellationToken ct = default)
    {
        return await PatchAsync($"/api/jobs/{jobId}", new { status }, ct);
    }

    /// <summary>Deletes a job.</summary>
    public async Task<bool> DeleteJobAsync(string jobId, CancellationToken ct = default)
    {
        return await DeleteAsync($"/api/jobs/{jobId}", ct);
    }

    // ── Pipeline ─────────────────────────────────────────────

    /// <summary>Starts a pipeline run (scrape + score + tailor).</summary>
    public async Task<PipelineRunResponse?> StartPipelineRunAsync(PipelineRunRequest request, CancellationToken ct = default)
    {
        return await PostAsync<PipelineRunResponse>("/api/pipeline/run", request, ct);
    }

    /// <summary>Cancels a running pipeline.</summary>
    public async Task<bool> CancelPipelineAsync(CancellationToken ct = default)
    {
        return await PostAsync("/api/pipeline/cancel", ct);
    }

    /// <summary>Gets the list of pipeline runs.</summary>
    public async Task<List<PipelineRunResponse>> GetPipelineRunsAsync(CancellationToken ct = default)
    {
        return await GetAsync<List<PipelineRunResponse>>("/api/pipeline/runs", ct) ?? [];
    }

    // ── Profile ──────────────────────────────────────────────

    /// <summary>Gets the user profile/resume status.</summary>
    public async Task<ProfileResponse?> GetProfileAsync(CancellationToken ct = default)
    {
        return await GetAsync<ProfileResponse>("/api/profile/status", ct);
    }

    /// <summary>Updates the user profile.</summary>
    public async Task<bool> UpdateProfileAsync(object profile, CancellationToken ct = default)
    {
        return await PostAsync("/api/profile", profile, ct);
    }

    // ── Settings ─────────────────────────────────────────────

    /// <summary>Gets all job-ops settings.</summary>
    public async Task<JsonDocument?> GetSettingsAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/api/settings", ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(ct);
            return JsonDocument.Parse(body);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get settings");
            return null;
        }
    }

    /// <summary>Updates job-ops settings.</summary>
    public async Task<bool> UpdateSettingsAsync(object settings, CancellationToken ct = default)
    {
        return await PatchAsync("/api/settings", settings, ct);
    }

    // ── Post-Application Tracking ────────────────────────────

    /// <summary>Gets email tracking integrations.</summary>
    public async Task<JsonDocument?> GetEmailIntegrationsAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/api/post-application/providers", ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(ct);
            return JsonDocument.Parse(body);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get email integrations");
            return null;
        }
    }

    /// <summary>Triggers a manual email sync.</summary>
    public async Task<bool> TriggerEmailSyncAsync(CancellationToken ct = default)
    {
        return await PostAsync("/api/post-application/sync", ct);
    }

    /// <summary>Gets the tracking inbox (classified emails).</summary>
    public async Task<JsonDocument?> GetTrackingInboxAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/api/post-application/review", ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(ct);
            return JsonDocument.Parse(body);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get tracking inbox");
            return null;
        }
    }

    // ── Extractors ───────────────────────────────────────────

    /// <summary>Gets extractor health status.</summary>
    public async Task<JsonDocument?> GetExtractorHealthAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/api/extractor-health", ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(ct);
            return JsonDocument.Parse(body);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get extractor health");
            return null;
        }
    }

    // ── Generic HTTP helpers ─────────────────────────────────

    private async Task<T?> GetAsync<T>(string path, CancellationToken ct) where T : class
    {
        try
        {
            var response = await _httpClient.GetAsync(path, ct);
            response.EnsureSuccessStatusCode();
            return await Deserialize<T>(response, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Request to {Path} timed out", path);
            return null;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Request to {Path} failed", path);
            return null;
        }
    }

    private async Task<T?> PostAsync<T>(string path, object body, CancellationToken ct) where T : class
    {
        try
        {
            var json = JsonSerializer.Serialize(body, JsonOptions);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync(path, content, ct);
            response.EnsureSuccessStatusCode();
            return await Deserialize<T>(response, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST to {Path} failed", path);
            return null;
        }
    }

    private async Task<bool> PostAsync(string path, CancellationToken ct)
    {
        try
        {
            var response = await _httpClient.PostAsync(path, null, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST to {Path} failed", path);
            return false;
        }
    }

    private async Task<bool> PostAsync(string path, object body, CancellationToken ct)
    {
        try
        {
            var json = JsonSerializer.Serialize(body, JsonOptions);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync(path, content, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "POST to {Path} failed", path);
            return false;
        }
    }

    private async Task<bool> PatchAsync(string path, object body, CancellationToken ct)
    {
        try
        {
            var json = JsonSerializer.Serialize(body, JsonOptions);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await _httpClient.PatchAsync(path, content, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PATCH to {Path} failed", path);
            return false;
        }
    }

    private async Task<bool> DeleteAsync(string path, CancellationToken ct)
    {
        try
        {
            var response = await _httpClient.DeleteAsync(path, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DELETE to {Path} failed", path);
            return false;
        }
    }

    private static async Task<T?> Deserialize<T>(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<T>(body, JsonOptions);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
