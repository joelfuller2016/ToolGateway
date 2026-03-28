using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Plugins.ResumeMatcherAI.Models;

namespace ToolGateway.Plugins.ResumeMatcherAI;

/// <summary>
/// Core service that calls ZeroRouter's OpenAI-compatible API for AI-powered
/// resume scoring, keyword extraction, and resume improvement.
/// </summary>
public sealed class ResumeMatcherService : IDisposable
{
    private readonly ILogger<ResumeMatcherService> _logger;
    private readonly ResumeMatcherConfig _config;
    private readonly HttpClient _httpClient;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public ResumeMatcherService(ILogger<ResumeMatcherService> logger, IOptions<ResumeMatcherConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(_config.ZeroRouterUrl.TrimEnd('/')),
            Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds + 10) // buffer beyond completion timeout
        };
    }

    /// <summary>
    /// Scores a resume against a job description, returning a 0-100 match score
    /// along with matching/missing keywords, strengths, and gaps.
    /// </summary>
    public async Task<ScoreResponse> ScoreResumeAsync(ScoreRequest request, CancellationToken ct = default)
    {
        const string systemPrompt =
            "You are an expert ATS resume analyst. Score this resume against the job description " +
            "on a scale of 0-100. Return ONLY valid JSON: " +
            "{\"score\": int, \"summary\": string, \"matchingKeywords\": [strings], " +
            "\"missingKeywords\": [strings], \"strengths\": [strings], \"gaps\": [strings]}";

        var userPrompt = $"RESUME:\n{request.ResumeText}\n\nJOB DESCRIPTION:\n{request.JobDescription}";
        var model = request.Model ?? _config.Model;

        _logger.LogInformation("Scoring resume against job description using model {Model}", model);

        return await CallZeroRouterJsonAsync<ScoreResponse>(systemPrompt, userPrompt, model, ct);
    }

    /// <summary>
    /// Extracts ATS-relevant keywords from a job description, categorized as
    /// required, preferred, technical skills, and soft skills.
    /// </summary>
    public async Task<KeywordsResponse> ExtractKeywordsAsync(KeywordsRequest request, CancellationToken ct = default)
    {
        const string systemPrompt =
            "Extract ATS keywords from this job description. Return ONLY valid JSON: " +
            "{\"requiredKeywords\": [strings], \"preferredKeywords\": [strings], " +
            "\"technicalSkills\": [strings], \"softSkills\": [strings]}";

        var userPrompt = $"JOB DESCRIPTION:\n{request.JobDescription}";
        var model = request.Model ?? _config.Model;

        _logger.LogInformation("Extracting keywords from job description using model {Model}", model);

        return await CallZeroRouterJsonAsync<KeywordsResponse>(systemPrompt, userPrompt, model, ct);
    }

    /// <summary>
    /// Improves a resume to better match a job description, optionally focusing
    /// on a specific area such as technical skills or experience.
    /// </summary>
    public async Task<ImproveResponse> ImproveResumeAsync(ImproveRequest request, CancellationToken ct = default)
    {
        var focusArea = string.IsNullOrWhiteSpace(request.FocusArea) ? "all areas" : request.FocusArea;

        var systemPrompt =
            "You are a professional resume writer. Improve this resume to better match the job description. " +
            $"Focus on: {focusArea}. Return ONLY valid JSON: " +
            "{\"improvedResume\": string, \"changesApplied\": [strings], \"estimatedScoreImprovement\": int}";

        var userPrompt = $"RESUME:\n{request.ResumeText}\n\nJOB DESCRIPTION:\n{request.JobDescription}";
        var model = request.Model ?? _config.Model;

        _logger.LogInformation("Improving resume for job description using model {Model}, focus: {FocusArea}",
            model, focusArea);

        return await CallZeroRouterJsonAsync<ImproveResponse>(systemPrompt, userPrompt, model, ct);
    }

    /// <summary>
    /// Checks whether ZeroRouter is reachable by sending a GET /health request.
    /// </summary>
    public async Task<bool> IsZeroRouterAvailableAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("/health", ct);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Calls ZeroRouter's /v1/chat/completions endpoint and returns the raw assistant message content.
    /// </summary>
    private async Task<string> CallZeroRouterAsync(
        string systemPrompt, string userPrompt, string model, CancellationToken ct)
    {
        var payload = new
        {
            model,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            },
            temperature = _config.Temperature,
            response_format = new { type = "json_object" }
        };

        var response = await _httpClient.PostAsJsonAsync("/v1/chat/completions", payload, JsonOptions, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

        // Extract the assistant message content from the OpenAI-compatible response
        var content = json
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("ZeroRouter returned an empty response");

        return content;
    }

    /// <summary>
    /// Calls ZeroRouter's /v1/chat/completions endpoint and deserializes the
    /// assistant message content as JSON into the specified type.
    /// </summary>
    private async Task<T> CallZeroRouterJsonAsync<T>(
        string systemPrompt, string userPrompt, string model, CancellationToken ct)
    {
        var content = await CallZeroRouterAsync(systemPrompt, userPrompt, model, ct);

        var result = JsonSerializer.Deserialize<T>(content, JsonOptions);

        if (result is null)
            throw new InvalidOperationException($"Failed to deserialize ZeroRouter response as {typeof(T).Name}");

        return result;
    }

    /// <summary>Disposes the HTTP client used for ZeroRouter communication.</summary>
    public void Dispose() => _httpClient.Dispose();
}
