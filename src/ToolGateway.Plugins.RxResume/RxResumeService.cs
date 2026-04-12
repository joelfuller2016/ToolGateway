using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Plugins.RxResume.Models;

namespace ToolGateway.Plugins.RxResume;

/// <summary>
/// HTTP client service for interacting with the Reactive Resume OpenAPI.
/// All authenticated endpoints use x-api-key header.
/// </summary>
public sealed class RxResumeService : IDisposable
{
    private readonly ILogger<RxResumeService> _logger;
    private readonly RxResumeConfig _config;
    private readonly HttpClient _httpClient;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public RxResumeService(ILogger<RxResumeService> logger, IOptions<RxResumeConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri($"http://localhost:{_config.HostPort}"),
            Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds)
        };

        if (!string.IsNullOrWhiteSpace(_config.ApiKey))
        {
            _httpClient.DefaultRequestHeaders.Add("x-api-key", _config.ApiKey);
        }
    }

    // ── Health ────────────────────────────────────────────────

    public async Task<HealthResponse?> GetHealthAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/api/health", ct);
            response.EnsureSuccessStatusCode();
            return await Deserialize<HealthResponse>(response, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "RxResume health check failed");
            return null;
        }
    }

    // ── Resumes ──────────────────────────────────────────────

    /// <summary>Lists all resumes for the authenticated user.</summary>
    public async Task<List<ResumeListItem>> ListResumesAsync(CancellationToken ct = default)
    {
        return await GetAsync<List<ResumeListItem>>("/api/openapi/resumes", ct) ?? [];
    }

    /// <summary>Gets a single resume with full data.</summary>
    public async Task<ResumeDetail?> GetResumeAsync(string id, CancellationToken ct = default)
    {
        return await GetAsync<ResumeDetail>($"/api/openapi/resumes/{id}", ct);
    }

    /// <summary>Creates a new resume.</summary>
    public async Task<ResumeDetail?> CreateResumeAsync(CreateResumeRequest request, CancellationToken ct = default)
    {
        return await PostAsync<ResumeDetail>("/api/openapi/resumes", request, ct);
    }

    /// <summary>Duplicates an existing resume.</summary>
    public async Task<ResumeDetail?> DuplicateResumeAsync(string id, DuplicateResumeRequest? request = null, CancellationToken ct = default)
    {
        return await PostAsync<ResumeDetail>($"/api/openapi/resumes/{id}/duplicate", request ?? new(), ct);
    }

    /// <summary>Deletes a resume.</summary>
    public async Task<bool> DeleteResumeAsync(string id, CancellationToken ct = default)
    {
        return await DeleteAsync($"/api/openapi/resumes/{id}", ct);
    }

    /// <summary>Locks or unlocks a resume.</summary>
    public async Task<bool> SetLockedAsync(string id, bool isLocked, CancellationToken ct = default)
    {
        return await PostBoolAsync($"/api/openapi/resumes/{id}/lock", new { isLocked }, ct);
    }

    // ── PDF Export ────────────────────────────────────────────

    /// <summary>Exports a resume as PDF. Returns a download URL.</summary>
    public async Task<PdfExportResult?> ExportPdfAsync(string resumeId, CancellationToken ct = default)
    {
        return await GetAsync<PdfExportResult>($"/api/openapi/resumes/{resumeId}/pdf", ct);
    }

    /// <summary>Gets a resume screenshot URL.</summary>
    public async Task<PdfExportResult?> GetScreenshotAsync(string resumeId, CancellationToken ct = default)
    {
        return await GetAsync<PdfExportResult>($"/api/openapi/resumes/{resumeId}/screenshot", ct);
    }

    // ── Statistics ────────────────────────────────────────────

    /// <summary>Gets view/download statistics for a resume.</summary>
    public async Task<ResumeStatistics?> GetStatisticsAsync(string resumeId, CancellationToken ct = default)
    {
        return await GetAsync<ResumeStatistics>($"/api/openapi/resumes/{resumeId}/statistics", ct);
    }

    // ── Tags ─────────────────────────────────────────────────

    /// <summary>Lists all unique resume tags.</summary>
    public async Task<List<string>> ListTagsAsync(CancellationToken ct = default)
    {
        return await GetAsync<List<string>>("/api/openapi/resumes/tags", ct) ?? [];
    }

    // ── Auth Providers ───────────────────────────────────────

    /// <summary>Lists enabled authentication providers.</summary>
    public async Task<JsonDocument?> ListAuthProvidersAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/api/openapi/auth/providers", ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(ct);
            return JsonDocument.Parse(body);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to list auth providers");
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

    private async Task<bool> PostBoolAsync(string path, object body, CancellationToken ct)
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

    public void Dispose() => _httpClient.Dispose();
}
