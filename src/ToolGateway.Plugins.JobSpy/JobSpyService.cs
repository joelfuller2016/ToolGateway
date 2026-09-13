using System.Text;
using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Plugins.JobSpy.Models;

namespace ToolGateway.Plugins.JobSpy;

/// <summary>
/// Core service for interacting with the JobSpy daemon via HTTP.
/// Handles scraping requests, site listing, status retrieval, and repository updates.
/// </summary>
public sealed class JobSpyService : IDisposable
{
    private readonly ILogger<JobSpyService> _logger;
    private readonly JobSpyConfig _config;
    private readonly HttpClient _httpClient;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    public JobSpyService(ILogger<JobSpyService> logger, IOptions<JobSpyConfig> config)
        : this(logger, config, null) { }

    internal JobSpyService(ILogger<JobSpyService> logger, IOptions<JobSpyConfig> config, HttpMessageHandler? handler)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _httpClient.BaseAddress = new Uri($"http://localhost:{_config.DaemonPort}");
        _httpClient.Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds);
    }

    /// <summary>
    /// Sends a scrape request to the daemon and returns parsed job results.
    /// </summary>
    public async Task<JobSearchResponse> ScrapeAsync(JobSearchRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!_config.Enabled) return new JobSearchResponse { Error = "JobSpy is disabled." };
        var sites = string.Join(",", (request.SiteName ?? _config.DefaultSites).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(site => site.ToLowerInvariant()).Distinct(StringComparer.Ordinal));
        if (sites.Length == 0) return new JobSearchResponse { Error = "At least one site must be selected." };
        try
        {
            var payload = new
            {
                search_term = request.SearchTerm,
                location = request.Location,
                site_name = sites,
                results_wanted = request.ResultsWanted,
                country = request.Country,
                is_remote = request.IsRemote,
                job_type = request.JobType,
                hours_old = request.HoursOld,
                proxy = request.ProxyUrl ?? _config.ProxyUrl,
                offset = request.Offset
            };

            var json = JsonSerializer.Serialize(payload, JsonOptions);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await _httpClient.PostAsync("/scrape", content, ct);
            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync(ct);
            var result = JsonSerializer.Deserialize<JobSearchResponse>(body, JsonOptions);

            if (result is null) return new JobSearchResponse { Error = "Failed to deserialize daemon response" };
            if (result.Error is null) JobDeduplicator.Apply(result);
            return result;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("JobSpy scrape request timed out after {Timeout}s", _config.TimeoutSeconds);
            return new JobSearchResponse { Error = $"Scrape timed out after {_config.TimeoutSeconds} seconds" };
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Failed to reach JobSpy daemon for scrape");
            return new JobSearchResponse { Error = $"Daemon not reachable: {ex.Message}" };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "JobSpy scrape failed");
            return new JobSearchResponse { Error = $"Scrape error: {ex.Message}" };
        }
    }

    /// <summary>
    /// Retrieves the list of supported job sites from the daemon.
    /// </summary>
    public async Task<List<string>> GetSupportedSitesAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/sites", ct);
            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);

            if (doc.RootElement.TryGetProperty("sites", out var sitesArray))
            {
                return sitesArray.EnumerateArray()
                    .Select(s => s.GetString() ?? string.Empty)
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToList();
            }

            return [];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to retrieve supported sites from daemon");
            return [];
        }
    }

    /// <summary>
    /// Retrieves the current daemon status including health and version information.
    /// </summary>
    public async Task<DaemonStatus> GetStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/health", ct);
            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            var version = root.TryGetProperty("version", out var ver) ? ver.GetString() : null;

            return new DaemonStatus(
                IsRunning: true,
                Port: _config.DaemonPort,
                ProcessId: null,
                PythonVersion: null,
                JobSpyVersion: version);
        }
        catch (HttpRequestException)
        {
            _logger.LogDebug("JobSpy daemon not reachable on port {Port}", _config.DaemonPort);
            return new DaemonStatus(
                IsRunning: false,
                Port: _config.DaemonPort,
                ProcessId: null,
                PythonVersion: null,
                JobSpyVersion: null);
        }
    }

    /// <summary>
    /// Updates the local JobSpy repository by running git pull --ff-only.
    /// </summary>
    public async Task<string> UpdateFromGitAsync(CancellationToken ct = default)
    {
        var repoPath = _config.LocalPath ?? throw new InvalidOperationException("LocalPath is not configured");
        var output = new StringBuilder();

        // git pull --ff-only origin main
        try
        {
            var gitResult = await Cli.Wrap("git")
                .WithArguments(["pull", "--ff-only", "origin", "main"])
                .WithWorkingDirectory(repoPath)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            output.AppendLine("[git pull]");
            output.AppendLine(gitResult.StandardOutput);
            if (!string.IsNullOrWhiteSpace(gitResult.StandardError))
                output.AppendLine(gitResult.StandardError);

            if (gitResult.ExitCode != 0)
            {
                output.AppendLine($"[git pull] FAILED with exit code {gitResult.ExitCode}");
                return output.ToString();
            }
        }
        catch (Exception ex)
        {
            output.AppendLine($"[git pull] Error: {ex.Message}");
            return output.ToString();
        }

        // pip install -e . (reinstall after update)
        try
        {
            var pythonExe = _config.UseVenv
                ? GetVenvPython(repoPath)
                : _config.PythonPath ?? "python";

            var pipResult = await Cli.Wrap(pythonExe)
                .WithArguments(["-m", "pip", "install", "-e", "."])
                .WithWorkingDirectory(repoPath)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            output.AppendLine("[pip install]");
            output.AppendLine(pipResult.StandardOutput);
            if (!string.IsNullOrWhiteSpace(pipResult.StandardError))
                output.AppendLine(pipResult.StandardError);

            if (pipResult.ExitCode != 0)
                output.AppendLine($"[pip install] FAILED with exit code {pipResult.ExitCode}");
        }
        catch (Exception ex)
        {
            output.AppendLine($"[pip install] Error: {ex.Message}");
        }

        return output.ToString();
    }

    /// <summary>
    /// Returns the path to the Python executable inside the venv, respecting the current OS.
    /// </summary>
    private static string GetVenvPython(string repoPath)
    {
        var venvPath = Path.Combine(repoPath, ".venv");
        return System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Windows)
            ? Path.Combine(venvPath, "Scripts", "python.exe")
            : Path.Combine(venvPath, "bin", "python");
    }

    /// <summary>Disposes the HTTP client used for daemon communication.</summary>
    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
