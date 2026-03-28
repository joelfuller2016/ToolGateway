using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Plugins.FlareSolverr.Models;

namespace ToolGateway.Plugins.FlareSolverr;

/// <summary>
/// HTTP client service for communicating with the FlareSolverr API.
/// </summary>
public sealed class FlareSolverrService : IDisposable
{
    private readonly ILogger<FlareSolverrService> _logger;
    private readonly FlareSolverrConfig _config;
    private readonly HttpClient _httpClient;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public FlareSolverrService(ILogger<FlareSolverrService> logger, IOptions<FlareSolverrConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(_config.BaseUrl.TrimEnd('/')),
            Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds + 10) // buffer beyond solve timeout
        };
    }

    /// <summary>
    /// Checks whether FlareSolverr is reachable and returns version info.
    /// </summary>
    public async Task<(bool IsRunning, string? Version, string? Error)> GetStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/health", ct);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                var version = json.TryGetProperty("version", out var v) ? v.GetString() : null;
                return (true, version, null);
            }

            return (false, null, $"HTTP {(int)response.StatusCode}");
        }
        catch (HttpRequestException ex)
        {
            return (false, null, ex.Message);
        }
        catch (TaskCanceledException)
        {
            return (false, null, "Connection timed out");
        }
    }

    /// <summary>
    /// Sends a solve request to FlareSolverr to bypass Cloudflare protection.
    /// </summary>
    public async Task<SolveResponse> SolveAsync(SolveRequest request, CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = request.Cmd,
            ["url"] = request.Url,
            ["maxTimeout"] = request.MaxTimeout ?? _config.TimeoutSeconds * 1000
        };

        if (request.PostData is not null)
            payload["postData"] = request.PostData;
        if (request.Cookies is not null)
            payload["cookies"] = request.Cookies;
        if (request.Proxy is not null)
            payload["proxy"] = new { url = request.Proxy };
        if (request.Session is not null)
            payload["session"] = request.Session;

        _logger.LogInformation("Solving {Url} via FlareSolverr ({Cmd})", request.Url, request.Cmd);

        var httpResponse = await _httpClient.PostAsJsonAsync("/v1", payload, JsonOptions, ct);
        httpResponse.EnsureSuccessStatusCode();

        var result = await httpResponse.Content.ReadFromJsonAsync<SolveResponse>(JsonOptions, ct);
        _logger.LogInformation("Solve completed: {Status} ({Message})", result?.Status, result?.Message);

        return result ?? new SolveResponse { Status = "error", Message = "Null response from FlareSolverr" };
    }

    /// <summary>
    /// Creates a persistent browser session in FlareSolverr.
    /// </summary>
    public async Task<SessionResponse> CreateSessionAsync(string? sessionId = null, CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?> { ["cmd"] = "sessions.create" };
        if (sessionId is not null)
            payload["session"] = sessionId;

        var response = await _httpClient.PostAsJsonAsync("/v1", payload, JsonOptions, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions, ct)
            ?? new SessionResponse { Status = "error", Message = "Null response" };
    }

    /// <summary>
    /// Lists all active browser sessions.
    /// </summary>
    public async Task<SessionResponse> ListSessionsAsync(CancellationToken ct = default)
    {
        var payload = new { cmd = "sessions.list" };
        var response = await _httpClient.PostAsJsonAsync("/v1", payload, JsonOptions, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions, ct)
            ?? new SessionResponse { Status = "error", Message = "Null response" };
    }

    /// <summary>
    /// Destroys a persistent browser session.
    /// </summary>
    public async Task<SessionResponse> DestroySessionAsync(string sessionId, CancellationToken ct = default)
    {
        var payload = new { cmd = "sessions.destroy", session = sessionId };
        var response = await _httpClient.PostAsJsonAsync("/v1", payload, JsonOptions, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions, ct)
            ?? new SessionResponse { Status = "error", Message = "Null response" };
    }

    public void Dispose() => _httpClient.Dispose();
}
