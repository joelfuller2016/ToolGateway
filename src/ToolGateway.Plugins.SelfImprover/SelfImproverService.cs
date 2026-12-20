using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover;

/// <summary>
/// Core service implementing the Self-Improver AI capabilities: self-refine loops,
/// reflection, evaluation, learning, research, chat, and OPRO-style prompt evolution.
/// Uses ZeroRouter for all AI completions and ISelfImproverDataService for persistence.
/// </summary>
public sealed partial class SelfImproverService : IDisposable
{
    private readonly ILogger<SelfImproverService> _logger;
    private readonly SelfImproverConfig _config;
    private readonly HttpClient _httpClient;
    private readonly ISelfImproverDataService _data;
    private readonly IResearchSourceRetriever? _researchSources;

    // Runtime settings cache — refreshed from DB on each operation
    private Dictionary<string, string>? _runtimeSettings;
    private DateTime _settingsLastLoaded = DateTime.MinValue;
    private static readonly TimeSpan SettingsCacheTtl = TimeSpan.FromSeconds(30);

    // Cache sources of model-generated research summaries: "zerorouter" is the label older entries carry.
    private static readonly string[] GeneratedResearchSources = ["zerorouter", "model_summary"];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public SelfImproverService(
        ILogger<SelfImproverService> logger,
        IOptions<SelfImproverConfig> config,
        ISelfImproverDataService dataService,
        IResearchSourceRetriever? researchSources = null)
        : this(logger, config, dataService, researchSources, null) { }

    internal SelfImproverService(
        ILogger<SelfImproverService> logger,
        IOptions<SelfImproverConfig> config,
        ISelfImproverDataService dataService,
        IResearchSourceRetriever? researchSources,
        HttpMessageHandler? inferenceHandler)
    {
        _logger = logger;
        _config = config.Value;
        _data = dataService;
        _researchSources = researchSources;
        _httpClient = inferenceHandler is null ? new HttpClient() : new HttpClient(inferenceHandler, disposeHandler: false);
        _httpClient.BaseAddress = new Uri(_config.ZeroRouterUrl.TrimEnd('/'));
        _httpClient.Timeout = TimeSpan.FromSeconds(Math.Clamp(_config.TimeoutSeconds, 1, 1800));
        if (!string.IsNullOrWhiteSpace(_config.ZeroRouterApiKey))
            _httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _config.ZeroRouterApiKey);
    }

    /// <summary>
    /// Reads a setting from DB (refreshed every 30s), falling back to appsettings config.
    /// This makes UI-saved settings take effect at runtime without restart.
    /// </summary>
    private async Task<string> GetSettingAsync(string key, string fallback, CancellationToken ct = default)
    {
        var settings = _runtimeSettings is null || DateTime.UtcNow - _settingsLastLoaded > SettingsCacheTtl
            ? await LoadSettingsAsync(ct)
            : _runtimeSettings;
        return settings.TryGetValue($"SelfImprover:{key}", out var val) ? val : fallback;
    }

    /// <summary>Reloads the runtime settings from DB; if the read fails, the last loaded values stay in use.</summary>
    private async Task<Dictionary<string, string>> LoadSettingsAsync(CancellationToken ct)
    {
        try
        {
            _runtimeSettings = await _data.GetSettingsAsync(ct);
            _settingsLastLoaded = DateTime.UtcNow;
        }
        catch
        {
            _runtimeSettings ??= new();
        }
        return _runtimeSettings;
    }

    private async Task<int> GetIntSettingAsync(string key, int fallback, CancellationToken ct = default)
        => int.TryParse(await GetSettingAsync(key, fallback.ToString(), ct), out var v) ? v : fallback;

    private async Task<double> GetDoubleSettingAsync(string key, double fallback, CancellationToken ct = default)
        => double.TryParse(await GetSettingAsync(key, fallback.ToString(), ct),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

    // ────────────────────────────────────────────────────────────────────
    // 1. REFINE — Generate -> Critique -> Improve loop
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Runs the self-refine loop: generate an initial output, critique it against criteria,
    /// improve it based on the critique, and repeat until the score threshold is met or
    /// max iterations are exhausted. Returns the best output with full iteration history.
    /// </summary>
    public async Task<RefineResponse> RefineAsync(RefineRequest request, CancellationToken ct = default)
    {
        using var workflow = BeginBudget(ct);
        ct = workflow.Token;
        var sw = Stopwatch.StartNew();
        var model = request.Model ?? await GetSettingAsync("DefaultModel", _config.DefaultModel, ct);
        var maxIter = request.MaxIterations ?? await GetIntSettingAsync("MaxRefineIterations", _config.MaxRefineIterations, ct);
        var affordableIterations = workflow.RemainingCalls / 2;
        if (maxIter < 1 || affordableIterations < 1 || request.MaxIterations > affordableIterations)
            throw new InvalidOperationException("Requested refinement exceeds the model-call budget (two calls per iteration).");
        maxIter = Math.Min(maxIter, affordableIterations);
        var scoreThreshold = await GetIntSettingAsync("ScoreThreshold", _config.ScoreThreshold, ct);
        var criteria = request.Criteria ?? "quality, accuracy, completeness, clarity";
        var history = new List<RefineIteration>();
        var totalTokens = 0;

        _logger.LogInformation("Starting refine loop: model={Model}, maxIter={MaxIter}, threshold={Threshold}",
            model, maxIter, scoreThreshold);

        try
        {
            // Step 0: Auto-recall prior context (skills + reflections) if available
            var priorContext = "";
            try
            {
                var recalled = await RecallAsync(new RecallRequest(null, null, request.Input), ct);
                if (!recalled.ContextSummary.Contains("No prior context"))
                    priorContext = $"\n\nPrior knowledge:\n{recalled.ContextSummary}\n\n";
            }
            catch { /* non-critical — proceed without context */ }

            // Step 1: Generate initial output
            var (currentOutput, genTokens) = await CallZeroRouterCoreAsync(
                "You are a helpful AI assistant. Produce the best possible response to the user's request." + priorContext,
                request.Input,
                model, expectJson: false, ct);
            totalTokens += genTokens;

            // Step 2: Evaluate initial output
            var (score, critique) = await CritiqueOutputAsync(currentOutput, criteria, model, ct);

            history.Add(new RefineIteration(1, currentOutput, critique, score));
            _logger.LogInformation("Refine iteration 1: score={Score}", score);

            // Step 3: Iterative improvement
            for (var i = 2; i <= maxIter && score < scoreThreshold; i++)
            {
                var improvePrompt =
                    $"Original request: {request.Input}\n\n" +
                    $"Your previous output:\n{currentOutput}\n\n" +
                    $"Critique (score {score}/100):\n{critique}\n\n" +
                    $"Improve the output to address the critique. " +
                    $"Focus on: {criteria}. Return ONLY the improved output.";

                var (improvedOutput, improveTokens) = await CallZeroRouterCoreAsync(
                    "You are refining your previous work based on feedback. " +
                    "Produce an improved version that addresses all critique points.",
                    improvePrompt,
                    model, expectJson: false, ct);
                currentOutput = improvedOutput;
                totalTokens += improveTokens;

                (score, critique) = await CritiqueOutputAsync(currentOutput, criteria, model, ct);

                history.Add(new RefineIteration(i, currentOutput, critique, score));
                _logger.LogInformation("Refine iteration {Iter}: score={Score}", i, score);
            }

            // Pick the best iteration
            var best = history.OrderByDescending(h => h.Score).First();

            await _data.LogProcessAsync(
                "refine", null, null,
                Truncate(request.Input, 500), Truncate(best.Output, 500),
                (int)sw.ElapsedMilliseconds, totalTokens, model,
                best.Score, true, null, $"iterations={history.Count}",
                ct);

            return new RefineResponse(best.Output, best.Score, history.Count, best.Critique, history);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("refine", null, null, request.Input, sw, model, ex, ct);
            throw;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // 2. REFLECT — Verbal self-reflection on failure
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Generates a self-reflection on a failure, analyzing root cause and suggesting
    /// what to do differently. Persists the reflection for future recall.
    /// </summary>
    public async Task<ReflectResponse> ReflectAsync(ReflectRequest request, CancellationToken ct = default)
    {
        using var workflow = BeginBudget(ct);
        ct = workflow.Token;
        var sw = Stopwatch.StartNew();
        var model = await GetSettingAsync("DefaultModel", _config.DefaultModel, ct);

        try
        {
            var contextInfo = string.IsNullOrWhiteSpace(request.Context)
                ? ""
                : $"\n\nAdditional context:\n{request.Context}";

            var systemPrompt =
                "You are a reflective AI analyst. Analyze this failure and produce a structured reflection. " +
                "Return ONLY valid JSON: {\"reflection\": string, \"rootCause\": string, \"suggestedFix\": string}";

            var userPrompt =
                $"App: {request.AppName ?? "unknown"}\n" +
                $"Task type: {request.TaskType ?? "unknown"}\n" +
                $"Error:\n{request.Error}{contextInfo}\n\n" +
                "Analyze: What went wrong? What is the root cause? What should be done differently next time?";

            var raw = await CallZeroRouterJsonAsync(systemPrompt, userPrompt, model, ct);
            var parsed = JsonSerializer.Deserialize<JsonElement>(raw, JsonOpts);

            var reflection = GetStringProp(parsed, "reflection", raw) ?? raw;
            var rootCause = GetStringProp(parsed, "rootCause", null);
            var suggestedFix = GetStringProp(parsed, "suggestedFix", null);

            var reflectionId = await _data.SaveReflectionAsync(
                request.AppName, request.TaskType,
                reflection, request.Context, "failure",
                ct);

            await _data.LogProcessAsync(
                "reflect", request.AppName, request.TaskType,
                Truncate(request.Error, 500), Truncate(reflection, 500),
                (int)sw.ElapsedMilliseconds, EstimateTokens(raw), model,
                null, true, null, null, ct);

            return new ReflectResponse(reflectionId, reflection, suggestedFix, rootCause);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("reflect", request.AppName, request.TaskType, request.Error, sw, model, ex, ct);
            throw;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // 3. EVALUATE — Score output against criteria
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Scores an output on a 0-100 scale against the specified criteria, providing
    /// an explanation of strengths and weaknesses.
    /// </summary>
    public async Task<EvaluateResponse> EvaluateAsync(EvaluateRequest request, CancellationToken ct = default)
    {
        using var workflow = BeginBudget(ct);
        ct = workflow.Token;
        var sw = Stopwatch.StartNew();
        var model = request.Model ?? await GetSettingAsync("DefaultModel", _config.DefaultModel, ct);

        try
        {
            var systemPrompt =
                "You are a strict evaluator. Score the output 0-100 against the criteria. " +
                "Return ONLY valid JSON: {\"score\": number, \"explanation\": string, \"strengths\": string, \"weaknesses\": string}";

            var userPrompt =
                $"CRITERIA:\n{request.Criteria}\n\nOUTPUT TO EVALUATE:\n{request.Output}";

            var raw = await CallZeroRouterJsonAsync(systemPrompt, userPrompt, model, ct);
            var parsed = JsonSerializer.Deserialize<JsonElement>(raw, JsonOpts);

            var score = GetDoubleProp(parsed, "score", 0);
            var explanation = GetStringProp(parsed, "explanation", raw) ?? raw;
            var strengths = GetStringProp(parsed, "strengths", null);
            var weaknesses = GetStringProp(parsed, "weaknesses", null);

            await _data.LogProcessAsync(
                "evaluate", null, null,
                Truncate(request.Output, 500), Truncate(explanation, 500),
                (int)sw.ElapsedMilliseconds, EstimateTokens(raw), model,
                score, true, null, null, ct);

            return new EvaluateResponse(score, explanation, strengths, weaknesses);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("evaluate", null, null, request.Output, sw, model, ex, ct);
            throw;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // 4. LEARN — Store a lesson from success or failure
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Stores a lesson learned from a task execution. On success, attempts to extract
    /// and save a reusable skill. On failure, generates and stores a reflection.
    /// </summary>
    public async Task<LearnResponse> LearnAsync(LearnRequest request, CancellationToken ct = default)
    {
        using var workflow = BeginBudget(ct);
        ct = workflow.Token;
        var sw = Stopwatch.StartNew();
        var model = await GetSettingAsync("DefaultModel", _config.DefaultModel, ct);
        int? skillId = null;
        int? reflectionId = null;

        try
        {
            if (request.Success)
            {
                // Extract a reusable skill from the successful interaction
                var systemPrompt =
                    "Extract a reusable skill from this successful task. " +
                    "Return ONLY valid JSON: {\"skillName\": string, \"description\": string, " +
                    "\"promptTemplate\": string}";

                var userPrompt =
                    $"App: {request.AppName ?? "general"}\n" +
                    $"Task type: {request.TaskType ?? "general"}\n" +
                    $"Input:\n{request.Input}\n\nOutput:\n{request.Output}";

                var raw = await CallZeroRouterJsonAsync(systemPrompt, userPrompt, model, ct);
                var parsed = JsonSerializer.Deserialize<JsonElement>(raw, JsonOpts);

                var skillName = GetStringProp(parsed, "skillName", "learned-skill") ?? "learned-skill";
                var description = GetStringProp(parsed, "description", null);
                var promptTemplate = GetStringProp(parsed, "promptTemplate", request.Input) ?? request.Input;

                skillId = await _data.SaveSkillAsync(
                    request.AppName, request.TaskType,
                    skillName, description, promptTemplate,
                    Truncate(request.Input, 2000), Truncate(request.Output, 2000),
                    ct);

                await _data.LogProcessAsync(
                    "learn-success", request.AppName, request.TaskType,
                    Truncate(request.Input, 500), $"skill_id={skillId}",
                    (int)sw.ElapsedMilliseconds, EstimateTokens(raw), model,
                    null, true, null, null, ct);
            }
            else
            {
                // Generate a reflection from the failure
                var reflectionText = request.Reflection;

                if (string.IsNullOrWhiteSpace(reflectionText))
                {
                    var systemPrompt =
                        "Analyze why this task failed. Return a concise reflection paragraph.";

                    var userPrompt =
                        $"App: {request.AppName ?? "unknown"}\n" +
                        $"Task type: {request.TaskType ?? "unknown"}\n" +
                        $"Input:\n{request.Input}\n\nBad Output:\n{request.Output}";

                    reflectionText = await CallZeroRouterAsync(systemPrompt, userPrompt, model, ct);
                }

                reflectionId = await _data.SaveReflectionAsync(
                    request.AppName, request.TaskType,
                    reflectionText, Truncate(request.Input, 1000), "failure",
                    ct);

                await _data.LogProcessAsync(
                    "learn-failure", request.AppName, request.TaskType,
                    Truncate(request.Input, 500), $"reflection_id={reflectionId}",
                    (int)sw.ElapsedMilliseconds, 0, model,
                    null, true, null, null, ct);
            }

            var summary = request.Success
                ? $"Extracted skill (id={skillId}) from successful task"
                : $"Stored reflection (id={reflectionId}) from failed task";

            return new LearnResponse(true, summary, skillId, reflectionId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("learn", request.AppName, request.TaskType, request.Input, sw, model, ex, ct);
            throw;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // 5. RECALL — Retrieve context before a task
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Retrieves relevant context for an upcoming task: past reflections, learned skills,
    /// and the active prompt version for the app+task pair.
    /// </summary>
    public async Task<RecallResponse> RecallAsync(RecallRequest request, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        try
        {
            var reflections = await _data.GetReflectionsAsync(request.AppName, request.TaskType, 10, ct);
            var skills = await _data.GetSkillsAsync(request.AppName, request.TaskType, 10, ct);

            PromptVersionDto? activePrompt = null;
            if (!string.IsNullOrWhiteSpace(request.AppName) && !string.IsNullOrWhiteSpace(request.TaskType))
            {
                activePrompt = await _data.GetActivePromptAsync(request.AppName, request.TaskType, ct);
            }

            // Build a human-readable context summary
            var sb = new StringBuilder();

            if (reflections.Count > 0)
            {
                sb.AppendLine("## Past Reflections");
                foreach (var r in reflections.Take(5))
                {
                    sb.AppendLine($"- [{r.Outcome}] {Truncate(r.ReflectionText, 200)}");
                }
                sb.AppendLine();
            }

            if (skills.Count > 0)
            {
                sb.AppendLine("## Available Skills");
                foreach (var s in skills.Take(5))
                {
                    sb.AppendLine($"- {s.SkillName}: {Truncate(s.Description ?? s.PromptTemplate, 150)}");
                }
                sb.AppendLine();
            }

            if (activePrompt is not null)
            {
                sb.AppendLine("## Active Prompt");
                sb.AppendLine(Truncate(activePrompt.PromptText, 500));
            }

            if (sb.Length == 0)
            {
                sb.AppendLine("No prior context found for this app/task combination.");
            }

            await _data.LogProcessAsync(
                "recall", request.AppName, request.TaskType,
                request.Context, $"reflections={reflections.Count},skills={skills.Count}",
                (int)sw.ElapsedMilliseconds, 0, null,
                null, true, null, null, ct);

            return new RecallResponse(reflections, skills, activePrompt, sb.ToString());
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("recall", request.AppName, request.TaskType, request.Context, sw, null, ex, ct);
            throw;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // 6. RESEARCH — AI-powered topic research
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Researches a topic by first checking the cache for recent results, then
    /// using ZeroRouter to generate a research summary. Results are cached for
    /// future lookups based on the configured TTL.
    /// </summary>
    public async Task<ResearchResponse> ResearchAsync(ResearchRequest request, CancellationToken ct = default)
    {
        using var workflow = BeginBudget(ct);
        ct = workflow.Token;
        if (request.Mode is not ("model_summary" or "sourced"))
            throw new InvalidOperationException("Research mode must be model_summary or sourced.");
        var sw = Stopwatch.StartNew();
        if (!_config.Enabled || !_config.EnableResearch)
            return Disabled("Research is disabled in configuration.");

        // The settings page saves the research switch at runtime. It is read fresh, not from the 30-second settings
        // cache, so turning research off stops the next request before any retrieval or inference; startup
        // configuration above stays a hard disable. As on the page, a saved value other than "true" means off.
        var settings = await LoadSettingsAsync(ct);
        if (settings.TryGetValue("SelfImprover:EnableResearch", out var enabled) &&
            !enabled.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
            return Disabled("Research is disabled in settings.");

        var model = await GetSettingAsync("DefaultModel", _config.DefaultModel, ct);
        if (request.Mode == "sourced")
            return await ResearchFromSourcesAsync(request, model, sw, ct);

        try
        {
            // Check cache first: generated summaries for this exact query, filtered by the data layer before its limit.
            var cached = (await _data.GetCachedResearchAsync(request.Query, GeneratedResearchSources, 5, ct))
                .Where(r => r.Query.Equals(request.Query, StringComparison.OrdinalIgnoreCase) &&
                            GeneratedResearchSources.Contains(r.Source)).ToList();
            if (cached.Count > 0)
            {
                var cachedSummary = string.Join("\n\n", cached.Select(r => r.ResultSummary ?? r.Query));

                await _data.LogProcessAsync(
                    "research", null, null,
                    Truncate(request.Query, 500), "cache-hit",
                    (int)sw.ElapsedMilliseconds, 0, null,
                    null, true, null, $"cached_results={cached.Count}", ct);

                return new ResearchResponse(request.Query, cachedSummary, cached, true);
            }

            // Generate research via ZeroRouter
            var sources = request.Sources is { Count: > 0 }
                ? string.Join(", ", request.Sources)
                : "general knowledge";

            var systemPrompt =
                "Summarize the topic from your existing knowledge. No sources have been retrieved. " +
                "Do not claim to have searched or verified current facts, and do not invent citations.";

            var userPrompt =
                $"Research the following topic thoroughly:\n\n{request.Query}\n\n" +
                $"Preferred sources/perspectives: {sources}";

            var summary = await CallZeroRouterAsync(systemPrompt, userPrompt, model, ct);

            // Cache the result
            var expiresAt = DateTime.UtcNow.AddHours(_config.ResearchCacheTTLHours);
            var resultId = await _data.SaveResearchAsync(
                request.Query, "model_summary",
                summary, null, 1.0, expiresAt,
                ct);

            var results = new List<ResearchResultDto>
            {
                new(resultId, request.Query, "model_summary", summary, 1.0, DateTime.UtcNow)
            };

            await _data.LogProcessAsync(
                "research", null, null,
                Truncate(request.Query, 500), Truncate(summary, 500),
                (int)sw.ElapsedMilliseconds, EstimateTokens(summary), model,
                null, true, null, null, ct);

            return new ResearchResponse(request.Query, summary, results, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("research", null, null, request.Query, sw, model, ex, ct);
            throw;
        }

        ResearchResponse Disabled(string message) => new(request.Query, message, [], false)
        { Mode = request.Mode, RetrievalStatus = "disabled", SummaryKind = "none" };
    }

    // ────────────────────────────────────────────────────────────────────
    // 7. CHAT — Direct chat completion via ZeroRouter
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Forwards a chat completion request to ZeroRouter. Supports both synchronous
    /// and streaming (SSE) responses.
    /// </summary>
    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        using var workflow = BeginBudget(ct);
        ct = workflow.Token;
        var sw = Stopwatch.StartNew();
        var model = request.Model ?? await GetSettingAsync("DefaultModel", _config.DefaultModel, ct);

        try
        {
            var messages = request.Messages.Select(m => new { role = m.Role, content = m.Content }).ToList();

            var payload = new
            {
                model,
                messages,
                temperature = _config.Temperature,
                max_tokens = _config.MaxTokens,
                stream = false // streaming handled separately in the endpoint
            };

            _activeBudget.Value?.ConsumeCall();
            using var response = await _httpClient.PostAsJsonAsync("/v1/chat/completions", payload, JsonOpts, ct);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            var content = json
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? "";

            var modelUsed = json.TryGetProperty("model", out var mp) ? mp.GetString() : model;

            var tokensUsed = 0;
            if (json.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("total_tokens", out var tt))
                    tokensUsed = tt.GetInt32();
            }

            await _data.LogProcessAsync(
                "chat", null, null,
                Truncate(request.Messages.LastOrDefault()?.Content, 500), Truncate(content, 500),
                (int)sw.ElapsedMilliseconds, tokensUsed, modelUsed,
                null, true, null, null, ct);

            return new ChatResponse(content, modelUsed, tokensUsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("chat", null, null,
                request.Messages.LastOrDefault()?.Content, sw, model, ex, ct);
            throw;
        }
    }

    /// <summary>
    /// Streams a chat completion from ZeroRouter as Server-Sent Events.
    /// Returns the raw HttpResponseMessage for SSE passthrough by the endpoint.
    /// </summary>
    public async Task<HttpResponseMessage> ChatStreamAsync(ChatRequest request, CancellationToken ct = default)
    {
        if (!_config.Enabled) throw new InvalidOperationException("SelfImprover is disabled; enable it explicitly after evaluation.");
        var model = request.Model ?? _config.DefaultModel;

        var messages = request.Messages.Select(m => new { role = m.Role, content = m.Content }).ToList();

        var payload = new
        {
            model,
            messages,
            temperature = _config.Temperature,
            max_tokens = _config.MaxTokens,
            stream = true
        };

        var httpRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(payload, options: JsonOpts)
        };

        var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        return response;
    }

    // ────────────────────────────────────────────────────────────────────
    // 8. EVOLVE PROMPT — OPRO-style prompt optimization
    // ────────────────────────────────────────────────────────────────────

    /// <summary>Most variants one prompt evolution asks the model for.</summary>
    private const int MaxPromptVariants = 3;

    /// <summary>
    /// Evolves a prompt using OPRO-style optimization: generates variant prompts,
    /// evaluates each against test cases, scores and ranks them, and saves the
    /// top performer as a new PromptVersion.
    /// </summary>
    public async Task<EvolvePromptResponse> EvolvePromptAsync(EvolvePromptRequest request, CancellationToken ct = default)
    {
        using var workflow = BeginBudget(ct);
        ct = workflow.Token;
        if (request.TestCases is not { Count: > 0 })
            throw new InvalidOperationException("Prompt evolution requires at least one test case.");

        // One completion writes the variants; then every candidate, the current prompt included, takes two completions
        // per test case (an output and its score). Only as many variants are requested as the budget can score, so a run
        // that starts can save its result, and a run that cannot score one variant is refused before any inference.
        var callsPerCandidate = 2 * request.TestCases.Count;
        var candidateCount = Math.Min(MaxPromptVariants, (workflow.RemainingCalls - 1) / callsPerCandidate - 1);
        if (candidateCount < 1)
            throw new InvalidOperationException(
                $"Prompt evolution exceeds the model-call budget: comparing one variant with the current prompt on " +
                $"{request.TestCases.Count} test case(s) takes {1 + 2 * callsPerCandidate} calls; {workflow.RemainingCalls} are allowed.");

        var sw = Stopwatch.StartNew();
        var model = await GetSettingAsync("DefaultModel", _config.DefaultModel, ct);

        try
        {
            // Step 1: Generate N variant prompts
            var testCaseSummary = string.Join("\n", request.TestCases.Select((tc, i) =>
                $"Test {i + 1}: Input={Truncate(tc.Input, 200)}" +
                (tc.ExpectedOutput != null ? $" Expected={Truncate(tc.ExpectedOutput, 200)}" : "")));

            var metric = request.Metric ?? "accuracy and quality";

            var genSystemPrompt =
                "You are a prompt engineering expert. Generate variant prompts that might perform better. " +
                $"Return ONLY valid JSON: {{\"variants\": [{{\"prompt\": string, \"rationale\": string}}, ...]}} " +
                $"Generate exactly {candidateCount} variants.";

            var genUserPrompt =
                $"Current prompt:\n{request.CurrentPrompt}\n\n" +
                $"Metric to optimize: {metric}\n\n" +
                $"Test cases:\n{testCaseSummary}\n\n" +
                $"Generate {candidateCount} improved variants of this prompt. " +
                "Each variant should try a different strategy (e.g., more specific instructions, " +
                "chain-of-thought, few-shot examples, structured output).";

            var variantsRaw = await CallZeroRouterJsonAsync(genSystemPrompt, genUserPrompt, model, ct);
            var variantsJson = JsonSerializer.Deserialize<JsonElement>(variantsRaw, JsonOpts);

            var variants = new List<(string Prompt, string? Rationale)>();
            if (variantsJson.TryGetProperty("variants", out var variantsArr))
            {
                foreach (var v in variantsArr.EnumerateArray())
                {
                    if (variants.Count == candidateCount) break; // extra variants would not fit the budget
                    var prompt = GetStringProp(v, "prompt", null);
                    if (prompt == null) continue;
                    var rationale = GetStringProp(v, "rationale", null);
                    variants.Add((prompt, rationale));
                }
            }

            // Include the original prompt as a baseline candidate
            variants.Insert(0, (request.CurrentPrompt, "Original prompt (baseline)"));

            // Step 2: Evaluate each candidate against test cases
            var candidates = new List<PromptCandidate>();

            foreach (var (prompt, rationale) in variants)
            {
                var totalScore = 0.0;
                var testCount = 0;

                foreach (var testCase in request.TestCases)
                {
                    // Run the candidate prompt against the test input
                    var testOutput = await CallZeroRouterAsync(prompt, testCase.Input, model, ct);

                    // Score the output
                    var evalCriteria = testCase.ExpectedOutput != null
                        ? $"Expected output: {testCase.ExpectedOutput}\nMetric: {metric}"
                        : $"Metric: {metric}";

                    var evalSystemPrompt =
                        "Score this output 0-100. Return ONLY valid JSON: {\"score\": number}";

                    var evalUserPrompt =
                        $"CRITERIA:\n{evalCriteria}\n\nOUTPUT:\n{testOutput}";

                    var evalRaw = await CallZeroRouterJsonAsync(evalSystemPrompt, evalUserPrompt, model, ct);
                    var evalJson = JsonSerializer.Deserialize<JsonElement>(evalRaw, JsonOpts);
                    totalScore += GetDoubleProp(evalJson, "score", 50);
                    testCount++;
                }

                var avgScore = testCount > 0 ? totalScore / testCount : 0;
                candidates.Add(new PromptCandidate(prompt, avgScore, rationale));
            }

            // Step 3: Rank candidates and pick the best
            candidates = candidates.OrderByDescending(c => c.Score).ToList();
            var best = candidates[0];

            // Step 4: Determine generation number
            var existingVersions = await _data.GetPromptVersionsAsync(request.AppName, request.TaskType, 1, ct);
            var generation = existingVersions.Count > 0 ? existingVersions[0].Generation + 1 : 1;
            int? parentId = existingVersions.Count > 0 ? existingVersions[0].Id : null;

            // Step 5: Save the best as a new PromptVersion
            var versionId = await _data.SavePromptVersionAsync(
                request.AppName, request.TaskType,
                best.PromptText, best.Score,
                parentId, generation,
                ct);

            // Set as active if it beats the current active prompt
            var currentActive = request.AppName != null && request.TaskType != null
                ? await _data.GetActivePromptAsync(request.AppName, request.TaskType, ct)
                : null;

            if (currentActive == null || best.Score > currentActive.Score)
            {
                await _data.SetActivePromptAsync(versionId, ct);
            }

            await _data.LogProcessAsync(
                "evolve-prompt", request.AppName, request.TaskType,
                Truncate(request.CurrentPrompt, 500), $"version_id={versionId},score={best.Score:F1}",
                (int)sw.ElapsedMilliseconds, 0, model,
                best.Score, true, null,
                $"candidates={candidates.Count},generation={generation}", ct);

            _logger.LogInformation(
                "Prompt evolution complete: gen={Gen}, bestScore={Score:F1}, versionId={Id}",
                generation, best.Score, versionId);

            return new EvolvePromptResponse(versionId, best.PromptText, best.Score, generation, candidates);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("evolve-prompt", request.AppName, request.TaskType,
                request.CurrentPrompt, sw, model, ex, ct);
            throw;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // 9. AUTO-IMPROVE — Autonomous self-review, plan, execute loop
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Runs an autonomous GSD-like self-improvement loop:
    /// 1. ANALYZE — scan process logs for failure patterns, low scores, slow operations
    /// 2. REFLECT — generate reflections on the worst patterns found
    /// 3. PLAN — create improvement plans with concrete action items
    /// 4. EXECUTE — attempt to apply the highest-priority plan (refine prompts, learn from patterns)
    /// 5. VERIFY — check if the improvement had an effect
    /// 6. LOOP — repeat until max cycles or no more actionable improvements
    /// </summary>
    public async Task<AutoImproveResponse> AutoImproveAsync(AutoImproveRequest request, CancellationToken ct = default)
    {
        using var workflow = BeginBudget(ct);
        ct = workflow.Token;
        var sw = Stopwatch.StartNew();
        var model = await GetSettingAsync("DefaultModel", _config.DefaultModel, ct);
        var maxCycles = request.MaxCycles ?? 3;
        var cycles = new List<AutoImproveCycle>();

        _logger.LogInformation("Starting auto-improve loop: maxCycles={MaxCycles}, focus={Focus}",
            maxCycles, request.FocusArea ?? "all");

        try
        {
            for (var cycle = 1; cycle <= maxCycles; cycle++)
            {
                ct.ThrowIfCancellationRequested();

                // ── PHASE 1: ANALYZE — scan logs for problems ──
                var logs = await _data.GetLogsAsync(null, null, 20, 0, ct);
                var stats = await _data.GetStatsAsync(ct);

                var focusFilter = string.IsNullOrWhiteSpace(request.FocusArea)
                    ? ""
                    : $" Focus on: {request.FocusArea}.";

                // Build a compact log summary (keep prompt short for free models)
                var failedOps = logs.Where(l => !l.Success).Take(5);
                var lowScoreOps = logs.Where(l => l.Score.HasValue && l.Score < 60).Take(5);
                var logSummary = "Failed ops: " +
                    (failedOps.Any()
                        ? string.Join(", ", failedOps.Select(l => $"{l.Operation}({Truncate(l.ErrorMessage, 40)})"))
                        : "none") +
                    "\nLow-score ops: " +
                    (lowScoreOps.Any()
                        ? string.Join(", ", lowScoreOps.Select(l => $"{l.Operation}(score={l.Score:F0})"))
                        : "none");

                var analysisPrompt =
                    $"AI system stats: {stats.TotalLogs} ops, {stats.SuccessRate}% success, " +
                    $"avg score {stats.AvgScore:F0}, {stats.TotalSkills} skills, {stats.TotalReflections} reflections.\n" +
                    $"{logSummary}\n{focusFilter}\n" +
                    "Find TOP 3 issues. Return JSON: {\"issues\": [{\"pattern\": string, \"rootCause\": string, " +
                    "\"action\": string, \"priority\": \"high\"|\"medium\"|\"low\", \"category\": string}]}";

                var analysisRaw = await CallZeroRouterJsonAsync(
                    "You are a systems analyst reviewing AI performance data. Be specific and actionable.",
                    analysisPrompt, model, ct);

                var analysisJson = JsonSerializer.Deserialize<JsonElement>(analysisRaw, JsonOpts);
                var issues = new List<(string Pattern, string RootCause, string Action, string Priority, string Category)>();

                if (analysisJson.TryGetProperty("issues", out var issuesArr))
                {
                    foreach (var issue in issuesArr.EnumerateArray())
                    {
                        issues.Add((
                            GetStringProp(issue, "pattern", "unknown") ?? "unknown",
                            GetStringProp(issue, "rootCause", "unknown") ?? "unknown",
                            GetStringProp(issue, "action", "unknown") ?? "unknown",
                            GetStringProp(issue, "priority", "medium") ?? "medium",
                            GetStringProp(issue, "category", "general") ?? "general"
                        ));
                    }
                }

                if (issues.Count == 0)
                {
                    cycles.Add(new AutoImproveCycle(cycle, "analyze",
                        "No actionable issues found — system is performing well.",
                        [], [], "completed-clean"));
                    break;
                }

                var analysis = string.Join("; ", issues.Select(i => $"[{i.Priority}] {i.Pattern}"));

                // ── PHASE 2: REFLECT — generate reflections on the worst issues ──
                var reflectionsCreated = new List<string>();
                foreach (var issue in issues.Where(i => i.Priority == "high").Take(2))
                {
                    try
                    {
                        var reflectResult = await ReflectAsync(
                            new ReflectRequest("self-improver", "auto-improve",
                                $"Pattern: {issue.Pattern}. Root cause: {issue.RootCause}",
                                $"Suggested action: {issue.Action}"), ct);
                        reflectionsCreated.Add($"reflection-{reflectResult.ReflectionId}: {Truncate(issue.Pattern, 60)}");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
                    {
                        _logger.LogWarning(ex, "Auto-improve: reflection failed for issue: {Pattern}", issue.Pattern);
                    }
                }

                // ── PHASE 3: PLAN — create improvement plans ──
                var plansCreated = new List<string>();
                foreach (var issue in issues)
                {
                    try
                    {
                        var planId = await CreatePlanAsync(new CreatePlanRequest(
                            Title: $"Auto: {Truncate(issue.Pattern, 80)}",
                            Description: $"Root cause: {issue.RootCause}\nSuggested fix: {issue.Action}",
                            Category: issue.Category,
                            Priority: issue.Priority,
                            SuggestedActions: new List<string> { issue.Action }), ct);
                        plansCreated.Add($"plan-{planId}: {Truncate(issue.Pattern, 60)}");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
                    {
                        _logger.LogWarning(ex, "Auto-improve: plan creation failed for: {Pattern}", issue.Pattern);
                    }
                }

                // ── PHASE 4: EXECUTE — attempt the highest-priority action ──
                var actionsExecuted = new List<string>();
                var topIssue = issues.First();

                // Try to learn from the pattern
                try
                {
                    var learnResult = await LearnAsync(new LearnRequest(
                        "self-improver", "auto-improve",
                        $"Issue: {topIssue.Pattern}",
                        $"Resolution: {topIssue.Action}",
                        false, // it's a failure we're learning from
                        $"Root cause: {topIssue.RootCause}. Action: {topIssue.Action}"), ct);
                    actionsExecuted.Add($"learned: {learnResult.Summary}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
                {
                    _logger.LogWarning(ex, "Auto-improve: learn failed");
                }

                // Store the insight as memory for future reference
                try
                {
                    await _data.SaveMemoryAsync(
                        "auto-improve-insight", $"cycle-{cycle}-{topIssue.Category}",
                        $"Pattern: {topIssue.Pattern}. Fix: {topIssue.Action}",
                        0.8, "auto-improve", ct);
                    actionsExecuted.Add($"memorized: {Truncate(topIssue.Pattern, 60)}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
                {
                    _logger.LogWarning(ex, "Auto-improve: memory save failed");
                }

                // ── PHASE 5: VERIFY — ask: did we improve? ──
                var verifyPrompt =
                    $"Cycle {cycle}/{maxCycles}. Issues: {issues.Count}, plans: {plansCreated.Count}, " +
                    $"actions: {actionsExecuted.Count}. Top: {Truncate(topIssue.Pattern, 60)}. " +
                    "More cycles needed? Return JSON: {\"complete\": boolean, \"reason\": string}";

                var verifyRaw = await CallZeroRouterJsonAsync(
                    "You are evaluating whether a self-improvement cycle achieved its goal.",
                    verifyPrompt, model, ct);
                var verifyJson = JsonSerializer.Deserialize<JsonElement>(verifyRaw, JsonOpts);
                var isComplete = verifyJson.TryGetProperty("complete", out var comp) &&
                                 comp.ValueKind == JsonValueKind.True;
                var reason = GetStringProp(verifyJson, "reason", "cycle complete") ?? "cycle complete";

                cycles.Add(new AutoImproveCycle(
                    cycle,
                    "analyze→reflect→plan→execute→verify",
                    analysis,
                    plansCreated,
                    actionsExecuted,
                    isComplete ? $"complete: {reason}" : $"continuing: {reason}"));

                if (isComplete) break;
            }

            // Build summary
            var summary = $"Ran {cycles.Count} improvement cycle(s). " +
                          $"Created {cycles.Sum(c => c.PlansCreated.Count)} plans, " +
                          $"executed {cycles.Sum(c => c.ActionsExecuted.Count)} actions. " +
                          $"Final: {cycles.LastOrDefault()?.Outcome ?? "no cycles run"}.";

            await _data.LogProcessAsync(
                "auto-improve", "self-improver", null,
                request.FocusArea, Truncate(summary, 500),
                (int)sw.ElapsedMilliseconds, 0, model,
                null, true, null,
                $"cycles={cycles.Count}", ct);

            return new AutoImproveResponse(cycles.Count, cycles, summary);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ModelCallBudgetExceededException)
        {
            await LogErrorAsync("auto-improve", "self-improver", null,
                request.FocusArea, sw, model, ex, ct);
            throw;
        }
    }

    // ────────────────────────────────────────────────────────────────────
    // Health Check
    // ────────────────────────────────────────────────────────────────────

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

    // ────────────────────────────────────────────────────────────────────
    // Data pass-through methods (delegate to ISelfImproverDataService)
    // ────────────────────────────────────────────────────────────────────

    public Task<List<ReflectionDto>> GetReflectionsAsync(string? appName, string? taskType, int limit, CancellationToken ct)
        => _data.GetReflectionsAsync(appName, taskType, limit, ct);

    public Task<List<SkillDto>> GetSkillsAsync(string? appName, string? taskType, int limit, CancellationToken ct)
        => _data.GetSkillsAsync(appName, taskType, limit, ct);

    public Task<int> SaveSkillAsync(CreateSkillRequest req, CancellationToken ct)
        => _data.SaveSkillAsync(req.AppName, req.TaskType, req.SkillName, req.Description, req.PromptTemplate, req.ExampleInput, req.ExampleOutput, ct);

    public Task<List<PromptVersionDto>> GetPromptVersionsAsync(string? appName, string? taskType, int limit, CancellationToken ct)
        => _data.GetPromptVersionsAsync(appName, taskType, limit, ct);

    public Task<List<ImprovementPlanDto>> GetPlansAsync(string? status, string? priority, int limit, CancellationToken ct)
        => _data.GetPlansAsync(status, priority, limit, ct);

    public async Task<int> CreatePlanAsync(CreatePlanRequest req, CancellationToken ct)
    {
        var actionsJson = req.SuggestedActions is { Count: > 0 }
            ? JsonSerializer.Serialize(req.SuggestedActions, JsonOpts)
            : null;

        return await _data.SavePlanAsync(
            req.Title, req.Description,
            req.Category ?? "general", req.Priority ?? "medium",
            null, actionsJson, null, ct);
    }

    public Task UpdatePlanAsync(int id, UpdatePlanRequest req, CancellationToken ct)
        => _data.UpdatePlanAsync(id, req.Status, req.Priority, req.Description, ct);

    public Task<List<ProcessLogDto>> GetLogsAsync(string? operation, string? appName, int limit, int offset, CancellationToken ct)
        => _data.GetLogsAsync(operation, appName, limit, offset, ct);

    public Task<List<MemoryEntryDto>> GetMemoryAsync(string? category, string? key, int limit, CancellationToken ct)
        => _data.GetMemoryAsync(category, key, limit, ct);

    public Task SaveMemoryAsync(CreateMemoryRequest req, CancellationToken ct)
        => _data.SaveMemoryAsync(req.Category, req.Key, req.Value, req.Confidence ?? 1.0, req.Source, ct);

    public Task<Dictionary<string, string>> GetSettingsAsync(CancellationToken ct)
        => _data.GetSettingsAsync(ct);

    public Task SaveSettingsAsync(Dictionary<string, string> settings, CancellationToken ct)
        => _data.SaveSettingsAsync(settings, ct);

    public Task<bool> DeleteSkillAsync(int id, CancellationToken ct)
        => _data.DeleteSkillAsync(id, ct);

    public Task<bool> DeletePlanAsync(int id, CancellationToken ct)
        => _data.DeletePlanAsync(id, ct);

    public Task<bool> DeleteMemoryAsync(int id, CancellationToken ct)
        => _data.DeleteMemoryAsync(id, ct);

    public Task<SelfImproverStatsDto> GetStatsAsync(CancellationToken ct)
        => _data.GetStatsAsync(ct);

    // ────────────────────────────────────────────────────────────────────
    // Private helpers
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Calls ZeroRouter to critique an output against criteria and extract a numeric score.
    /// </summary>
    private async Task<(double Score, string Critique)> CritiqueOutputAsync(
        string output, string criteria, string model, CancellationToken ct)
    {
        var systemPrompt =
            "You are a critical reviewer. Score this output 0-100 against the criteria and explain why. " +
            "Return ONLY valid JSON: {\"score\": number, \"critique\": string}";

        var userPrompt =
            $"CRITERIA: {criteria}\n\nOUTPUT TO CRITIQUE:\n{output}";

        var raw = await CallZeroRouterJsonAsync(systemPrompt, userPrompt, model, ct);

        try
        {
            var parsed = JsonSerializer.Deserialize<JsonElement>(raw, JsonOpts);
            var score = GetDoubleProp(parsed, "score", 50);
            var critique = GetStringProp(parsed, "critique", raw) ?? raw;
            return (score, critique);
        }
        catch (JsonException)
        {
            // If ZeroRouter didn't return valid JSON, use a fallback score
            _logger.LogWarning("Failed to parse critique JSON, using fallback score. Raw: {Raw}", Truncate(raw, 200));
            return (50, raw);
        }
    }

    /// <summary>
    /// Calls ZeroRouter's /v1/chat/completions endpoint and returns the assistant message content.
    /// When expectJson is true, includes response_format: json_object for structured output.
    /// When false, generates free-text output (safe for all models).
    /// Also returns actual token usage from the API response.
    /// </summary>
    private async Task<(string Content, int TokensUsed)> CallZeroRouterCoreAsync(
        string systemPrompt, string userPrompt, string model, bool expectJson, CancellationToken ct)
    {
        var messages = new object[]
        {
            new { role = "system", content = systemPrompt },
            new { role = "user", content = userPrompt }
        };

        object payload = expectJson
            ? new { model, messages, temperature = _config.Temperature, max_tokens = _config.MaxTokens, response_format = new { type = "json_object" } }
            : new { model, messages, temperature = _config.Temperature, max_tokens = _config.MaxTokens };

        _activeBudget.Value?.ConsumeCall();
        using var response = await _httpClient.PostAsJsonAsync("/v1/chat/completions", payload, JsonOpts, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

        var content = json
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("ZeroRouter returned an empty response");

        var tokensUsed = 0;
        if (json.TryGetProperty("usage", out var usage) && usage.TryGetProperty("total_tokens", out var tt))
            tokensUsed = tt.GetInt32();

        return (content, tokensUsed);
    }

    /// <summary>Calls ZeroRouter expecting JSON response (for critique, evaluate, reflect).</summary>
    private async Task<string> CallZeroRouterJsonAsync(
        string systemPrompt, string userPrompt, string model, CancellationToken ct)
    {
        var (content, _) = await CallZeroRouterCoreAsync(systemPrompt, userPrompt, model, expectJson: true, ct);
        return content;
    }

    /// <summary>Calls ZeroRouter for free-text generation (safe for all models).</summary>
    private async Task<string> CallZeroRouterAsync(
        string systemPrompt, string userPrompt, string model, CancellationToken ct)
    {
        var (content, _) = await CallZeroRouterCoreAsync(systemPrompt, userPrompt, model, expectJson: false, ct);
        return content;
    }

    /// <summary>
    /// Logs an error to the process log table. Swallows exceptions to prevent masking the original error.
    /// </summary>
    private async Task LogErrorAsync(
        string operation, string? appName, string? taskType,
        string? input, Stopwatch sw, string? model, Exception ex,
        CancellationToken ct)
    {
        _logger.LogError(ex, "Self-Improver {Operation} failed: {Message}", operation, ex.Message);

        try
        {
            await _data.LogProcessAsync(
                operation, appName, taskType,
                Truncate(input, 500), null,
                (int)sw.ElapsedMilliseconds, 0, model,
                null, false, ex.Message, null, ct);
        }
        catch (Exception logEx)
        {
            _logger.LogWarning(logEx, "Failed to persist error log for {Operation}", operation);
        }
    }

    /// <summary>
    /// Safely extracts a string property from a JsonElement, with a fallback value.
    /// </summary>
    private static string? GetStringProp(JsonElement element, string propertyName, string? fallback)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return fallback;
    }

    /// <summary>
    /// Safely extracts a double property from a JsonElement, with a fallback value.
    /// </summary>
    private static double GetDoubleProp(JsonElement element, string propertyName, double fallback)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.Number)
                return prop.GetDouble();
            if (prop.ValueKind == JsonValueKind.String &&
                double.TryParse(prop.GetString(), out var parsed))
                return parsed;
        }
        return fallback;
    }

    /// <summary>
    /// Rough token estimate (1 token ~ 4 chars) for logging purposes.
    /// </summary>
    private static int EstimateTokens(string? text)
        => text is null ? 0 : (int)Math.Ceiling(text.Length / 4.0);

    /// <summary>
    /// Shortens text to at most maxLength characters, ending in an ellipsis when it was cut.
    /// The ellipsis counts toward the limit, and a surrogate pair is never split.
    /// </summary>
    private static string? Truncate(string? text, int maxLength)
    {
        const string ellipsis = "...";
        if (text is null || text.Length <= maxLength) return text;
        if (maxLength <= ellipsis.Length) return text[..Math.Max(maxLength, 0)];

        var keep = maxLength - ellipsis.Length;
        if (char.IsHighSurrogate(text[keep - 1])) keep--;
        return text[..keep] + ellipsis;
    }

    /// <summary>Disposes the HTTP client used for ZeroRouter communication.</summary>
    public void Dispose() => _httpClient.Dispose();
}
