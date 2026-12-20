using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ToolGateway.Contracts;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Agent;

/// <summary>How a chat request is handled.</summary>
public enum AgentMode
{
    /// <summary>The gateway selects tools and runs the tool loop server-side.</summary>
    Agent,

    /// <summary>
    /// The client sent a non-empty <c>tools</c> or <c>functions</c> array, or <c>tool_choice: "none"</c> or
    /// <c>function_call: "none"</c>; the request is forwarded upstream with only <c>model</c> mapped to the inference
    /// model and the gateway-only <c>tool_trace</c> field removed.
    /// </summary>
    Passthrough
}

/// <summary>Validated routing decision for a chat request.</summary>
/// <param name="IncludeUsage">
/// The client set <c>stream_options.include_usage</c>: a streamed agent response ends with a chunk that carries the
/// usage of the whole request and has no choices.
/// </param>
public sealed record AgentPreparation(
    string? Error,
    string? ErrorType,
    AgentMode Mode,
    string RequestedModel,
    string InferenceModel,
    int MaxToolRounds,
    bool Stream,
    bool IncludeTrace,
    bool IncludeUsage)
{
    /// <summary>True when the request can be served.</summary>
    public bool IsValid => Error is null;

    internal static AgentPreparation Invalid(string error, string type = "invalid_request_error") =>
        new(error, type, AgentMode.Agent, string.Empty, string.Empty, 0, false, false, false);
}

/// <summary>One executed (or rejected) tool call.</summary>
public sealed record ToolTraceEntry(string Name, string Arguments, bool IsError, string? Error, long DurationMs);

/// <summary>Result of an agent run.</summary>
public sealed record AgentResult(
    JsonObject Response,
    string Content,
    IReadOnlyList<ToolTraceEntry> Trace,
    int InferenceCalls,
    string SelectionMethod,
    IReadOnlyList<string> SelectedTools);

/// <summary>
/// Runs an OpenAI-compatible chat request as a server-side tool loop designed for small models:
/// offer only the most relevant tools, execute calls through <see cref="ToolRegistry"/>, feed back
/// corrective errors for invalid calls, withhold tools once an invalid-call budget is spent, and force
/// a final answer when the round budget is exhausted.
/// </summary>
public sealed class AgentLoop
{
    /// <summary>Instruction appended when the tool round budget is exhausted.</summary>
    internal const string BudgetExhaustedPrompt =
        "Tool budget exhausted. Answer my original request now using the tool results above. Do not call any more tools.";

    private const int MaxTraceArgumentChars = 500;
    private const int MaxQueryChars = 2000;

    // Fields the gateway controls or consumes; everything else in the client request is forwarded.
    private static readonly HashSet<string> NonForwardedFields = new(StringComparer.Ordinal)
    {
        "model", "messages", "tools", "tool_choice", "functions", "function_call", "parallel_tool_calls",
        "stream", "stream_options", "n", "tool_trace"
    };

    private readonly IChatInference _inference;
    private readonly ToolRegistry _registry;
    private readonly ToolSelector _selector;
    private readonly AgentOptions _options;
    private readonly ILogger<AgentLoop> _logger;

    /// <summary>Creates the loop.</summary>
    public AgentLoop(
        IChatInference inference,
        ToolRegistry registry,
        ToolSelector selector,
        IOptions<ToolAgentConfig> config,
        ILogger<AgentLoop> logger)
    {
        _inference = inference;
        _registry = registry;
        _selector = selector;
        _options = config.Value.Agent;
        _logger = logger;
    }

    /// <summary>Validates a request and decides the mode, model, and limits.</summary>
    public AgentPreparation Prepare(JsonObject request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request["messages"] is not JsonArray { Count: > 0 } messages)
            return AgentPreparation.Invalid("'messages' must be a non-empty array.");
        foreach (var node in messages)
        {
            if (node is not JsonObject message || string.IsNullOrWhiteSpace(GetString(message["role"])))
                return AgentPreparation.Invalid("Each message must be an object with a string 'role'.");
        }

        // The default model stands in only for an omitted 'model'; a supplied one that is not a model name (42, "", null)
        // is an error rather than a silent switch to the default.
        string? requestedModel;
        if (request.TryGetPropertyValue("model", out var modelNode))
        {
            requestedModel = GetString(modelNode);
            if (string.IsNullOrWhiteSpace(requestedModel))
                return AgentPreparation.Invalid("'model' must be a non-empty string; omit it to use the default model.");
        }
        else
        {
            requestedModel = _options.DefaultModelId;
            if (string.IsNullOrWhiteSpace(requestedModel))
                return AgentPreparation.Invalid("'model' is required because no default model is configured.");
        }

        var model = _options.Models.FirstOrDefault(m => string.Equals(m.Id, requestedModel, StringComparison.Ordinal));
        string inferenceModel;
        int maxRounds;
        if (model is not null)
        {
            inferenceModel = model.InferenceModel;
            maxRounds = model.MaxToolRounds ?? _options.MaxToolRounds;
        }
        else if (_options.AllowUnlistedModels)
        {
            inferenceModel = requestedModel;
            maxRounds = _options.MaxToolRounds;
        }
        else
        {
            return AgentPreparation.Invalid($"The model '{requestedModel}' does not exist.", "model_not_found");
        }

        // A client that sends its tools in the wrong shape meant to send its own; reading that as "no client tools"
        // would run the gateway's tools in their place. JSON null counts as omitted.
        foreach (var (field, kind) in new[] { ("tools", "tool"), ("functions", "function") })
        {
            if (request[field] is { } supplied && supplied is not JsonArray)
                return AgentPreparation.Invalid($"'{field}' must be an array of {kind} definitions.");
        }

        var clientTools = request["tools"] is JsonArray { Count: > 0 } || request["functions"] is JsonArray { Count: > 0 };
        // "none" in the current option or in the legacy one is the client's instruction not to call any function.
        var toolsDisabled = GetString(request["tool_choice"]) == "none" || GetString(request["function_call"]) == "none";
        var mode = clientTools || toolsDisabled ? AgentMode.Passthrough : AgentMode.Agent;

        // The tool loop produces exactly one choice; reject other values instead of silently returning one completion.
        if (mode == AgentMode.Agent && request["n"] is { } n && !(n is JsonValue value && value.TryGetValue<int>(out var count) && count == 1))
            return AgentPreparation.Invalid("The tool agent returns a single completion; 'n' must be 1 or omitted.");

        return new AgentPreparation(
            null,
            null,
            mode,
            requestedModel,
            inferenceModel,
            maxRounds,
            GetBool(request["stream"]),
            GetBool(request["tool_trace"]),
            GetBool((request["stream_options"] as JsonObject)?["include_usage"]));
    }

    /// <summary>Returns the request to forward upstream in passthrough mode.</summary>
    public JsonObject BuildPassthroughBody(JsonObject request, AgentPreparation preparation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(preparation);

        var body = (JsonObject)request.DeepClone();
        body.Remove("tool_trace");
        body["model"] = preparation.InferenceModel;
        return body;
    }

    /// <summary>Runs the tool loop and returns a non-streaming chat completion.</summary>
    /// <exception cref="InferenceException">Inference failed.</exception>
    public async Task<AgentResult> RunAsync(JsonObject request, AgentPreparation preparation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(preparation);
        if (!preparation.IsValid || preparation.Mode != AgentMode.Agent)
            throw new ArgumentException("RunAsync requires a valid agent-mode preparation.", nameof(preparation));

        using var budget = new ModelCallBudget(_options.MaxModelCalls, _options.RequestTimeoutSeconds, ct);
        ct = budget.Token;

        // A tool round needs a later completion to use its results, so the final answer keeps one call in reserve.
        var maxRounds = Math.Min(preparation.MaxToolRounds, _options.MaxModelCalls - 1);
        if (maxRounds < 1)
            return await AnswerWithoutToolsAsync(request, preparation, budget, ct).ConfigureAwait(false);

        var catalog = await _registry.GetCatalogAsync(false, ct).ConfigureAwait(false);
        var messages = (JsonArray)request["messages"]!.DeepClone();
        var selection = await _selector.SelectAsync(catalog.Tools, ExtractQuery(messages), ct).ConfigureAwait(false);
        var selectedNames = new HashSet<string>(selection.Tools.Select(t => t.Name), StringComparer.Ordinal);
        var tools = BuildToolsArray(selection.Tools);

        if (tools.Count > 0 && !string.IsNullOrWhiteSpace(_options.SystemPrompt))
            messages.Insert(0, new JsonObject { ["role"] = "system", ["content"] = _options.SystemPrompt });

        var usage = new UsageTotals();
        var trace = new List<ToolTraceEntry>();
        var invalidCalls = 0;
        var inferenceCalls = 0;
        JsonObject? final = null;

        for (var round = 1; round <= maxRounds; round++)
        {
            var offerTools = tools.Count > 0 && invalidCalls < _options.MaxInvalidToolCalls;
            budget.ConsumeCall();
            var response = await CompleteAsync(request, preparation, messages, offerTools ? tools : null, usage, ct).ConfigureAwait(false);
            inferenceCalls++;

            var message = FirstMessage(response)!;
            var calls = message["tool_calls"] is JsonArray rawCalls ? NormalizeToolCalls(rawCalls) : new JsonArray();
            if (calls.Count == 0)
            {
                // A completion that reports tool calls but has none that can run, and no answer, is not a final answer
                // either: returned, it would read as an empty success once its finish_reason became "stop".
                if (ReportsToolCalls(response, message) && !HasAnswer(message))
                {
                    if (!offerTools)
                        break; // tools were withheld; ask for a plain final answer below
                    throw new InferenceException("The model reported tool calls but sent no call that can run and no answer.");
                }

                final = response;
                break;
            }

            if (!offerTools)
                break; // the model requested tools it was not offered; force a plain final answer below

            // A completion cut off at the output token limit or stopped by a content filter can hold a partial call: a
            // name whose arguments are missing or truncated, which would run as {}. None of its calls are run.
            var finishReason = FinishReason(response);
            if (finishReason is "length" or "content_filter")
            {
                throw new InferenceException(finishReason == "length"
                    ? "The model reached its output token limit while requesting a tool (finish_reason 'length'), so no tool was run. Allow more output tokens or shorten the request."
                    : "A content filter stopped the model while it was requesting a tool (finish_reason 'content_filter'), so no tool was run.");
            }

            // The tool-call turn is replayed as the model sent it, with only its tool calls normalized: providers can
            // require their own fields on it (DeepSeek's thinking mode needs reasoning_content on the follow-up).
            var turn = (JsonObject)message.DeepClone();
            turn["role"] = "assistant";
            if (!turn.ContainsKey("content"))
                turn["content"] = null;
            turn["tool_calls"] = calls.DeepClone();
            messages.Add(turn);

            for (var i = 0; i < calls.Count; i++)
            {
                var call = (JsonObject)calls[i]!;
                if (i >= _options.MaxToolCallsPerRound)
                {
                    messages.Add(ToolMessage(GetString(call["id"])!,
                        "Skipped: too many tool calls in one step. Request fewer tools at a time."));
                    continue;
                }

                var outcome = await ExecuteCallAsync(call, selectedNames, ct).ConfigureAwait(false);
                messages.Add(outcome.Message);
                trace.Add(outcome.Entry);
                if (outcome.Invalid)
                    invalidCalls++;
            }
        }

        if (final is null)
        {
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = BudgetExhaustedPrompt });
            budget.ConsumeCall();
            final = await CompleteAsync(request, preparation, messages, null, usage, ct).ConfigureAwait(false);
            inferenceCalls++;

            // A model that ignores the prompt can answer with another tool request and nothing else. Its calls are
            // removed from the response, so returning it would look like a completed answer with no content.
            var forced = FirstMessage(final)!;
            if (ReportsToolCalls(final, forced) && !HasAnswer(forced))
            {
                throw new InferenceException(
                    "The model requested more tools after the tool budget was exhausted and gave no answer.");
            }
        }

        return BuildResult(final, preparation, usage, trace, inferenceCalls, selection);
    }

    // With one permitted completion no tool can run, so the tool catalog, tool selection, the tool prompt and the budget
    // notice are all skipped: the completion gets the client's own messages, and a slow tool source or embedding
    // endpoint cannot spend the request deadline.
    private async Task<AgentResult> AnswerWithoutToolsAsync(
        JsonObject request, AgentPreparation preparation, ModelCallBudget budget, CancellationToken ct)
    {
        var usage = new UsageTotals();
        budget.ConsumeCall();
        var response = await CompleteAsync(request, preparation, (JsonArray)request["messages"]!.DeepClone(), null, usage, ct)
            .ConfigureAwait(false);

        // Tool calls are removed from the response, so a tool request with no answer would read as an empty success.
        var message = FirstMessage(response)!;
        if (ReportsToolCalls(response, message) && !HasAnswer(message))
            throw new InferenceException("The model requested tools, but one model call leaves no round to run them, and it gave no answer.");

        return BuildResult(response, preparation, usage, [], 1, new ToolSelection([], "none"));
    }

    /// <summary>Text of the last one or two user messages, used to select tools.</summary>
    internal static string ExtractQuery(JsonArray messages)
    {
        var parts = new List<string>();
        for (var i = messages.Count - 1; i >= 0 && parts.Count < 2; i--)
        {
            if (messages[i] is JsonObject message && GetString(message["role"]) == "user")
            {
                var text = ContentText(message["content"]);
                if (!string.IsNullOrWhiteSpace(text))
                    parts.Add(text);
            }
        }

        parts.Reverse();
        var query = string.Join("\n", parts);
        return query.Length > MaxQueryChars ? query[^MaxQueryChars..] : query;
    }

    /// <summary>Flattens string content or an array of <c>{"type":"text"}</c> parts.</summary>
    internal static string ContentText(JsonNode? content) => content switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonArray parts => string.Join("\n", parts
            .OfType<JsonObject>()
            .Where(p => GetString(p["type"]) == "text")
            .Select(p => GetString(p["text"]))
            .Where(t => t is not null)),
        _ => string.Empty
    };

    /// <summary>Converts gateway tool descriptors to the OpenAI <c>tools</c> array.</summary>
    internal static JsonArray BuildToolsArray(IEnumerable<ToolDescriptor> tools)
    {
        var array = new JsonArray();
        foreach (var tool in tools)
        {
            array.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = JsonNode.Parse(tool.InputSchema.GetRawText())
                }
            });
        }

        return array;
    }

    /// <summary>Parses tool arguments; they must be a JSON object (empty text means no arguments).</summary>
    internal static bool TryParseArguments(string text, out JsonElement arguments, out string? error)
    {
        arguments = default;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
            text = "{}";

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = $"expected an object but got {document.RootElement.ValueKind}";
                return false;
            }

            arguments = document.RootElement.Clone();
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private async Task<JsonObject> CompleteAsync(
        JsonObject request, AgentPreparation preparation, JsonArray messages, JsonArray? tools, UsageTotals usage, CancellationToken ct)
    {
        var body = new JsonObject();
        foreach (var (key, value) in request)
        {
            if (!NonForwardedFields.Contains(key))
                body[key] = value?.DeepClone();
        }

        body["model"] = preparation.InferenceModel;
        body["messages"] = messages.DeepClone();
        body["stream"] = false;

        if (tools is not null)
        {
            body["tools"] = tools.DeepClone();
            body["tool_choice"] = "auto";
            if (!request.ContainsKey("temperature") && _options.ToolRoundTemperature is { } temperature)
                body["temperature"] = temperature;
        }

        var response = await _inference.CompleteAsync(body, ct).ConfigureAwait(false);
        if (FirstMessage(response) is null)
            throw new InferenceException("Inference response did not contain a message.");

        usage.Add(response["usage"]);
        return response;
    }

    private async Task<CallOutcome> ExecuteCallAsync(JsonObject call, HashSet<string> selectedNames, CancellationToken ct)
    {
        var id = GetString(call["id"])!;
        var function = call["function"] as JsonObject;
        var name = GetString(function?["name"]) ?? string.Empty;
        var argumentsNode = function?["arguments"];
        var argumentsText = argumentsNode switch
        {
            null => "{}",
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            _ => argumentsNode.ToJsonString()
        };

        var sw = Stopwatch.StartNew();
        string content;
        bool isError;
        var invalid = false;

        if (name.Length == 0 || !selectedNames.Contains(name))
        {
            content = $"Error: unknown tool '{name}'. Available tools: {string.Join(", ", selectedNames.Order(StringComparer.Ordinal))}.";
            isError = true;
            invalid = true;
        }
        else if (!TryParseArguments(argumentsText, out var arguments, out var parseError))
        {
            content = $"Error: arguments for '{name}' must be a JSON object ({parseError}). Retry with valid JSON that matches the tool schema.";
            isError = true;
            invalid = true;
        }
        else
        {
            try
            {
                var result = await _registry.InvokeAsync(name, arguments, ct).ConfigureAwait(false);
                isError = result.IsError;
                content = result.IsError ? $"Error: {result.Content}" : result.Content;
            }
            catch (ToolArgumentException ex)
            {
                content = $"Error: {ex.Message} Retry with arguments that match the tool schema.";
                isError = true;
                invalid = true;
            }
            catch (UnknownToolException ex)
            {
                content = $"Error: {ex.Message}";
                isError = true;
                invalid = true;
            }
        }

        sw.Stop();
        if (isError)
            _logger.LogInformation("Agent tool call {Tool} returned an error (invalid call: {Invalid})", name, invalid);

        var entry = new ToolTraceEntry(
            name,
            Truncate(argumentsText, MaxTraceArgumentChars),
            isError,
            isError ? Truncate(content, 300) : null,
            sw.ElapsedMilliseconds);
        return new CallOutcome(ToolMessage(id, content), entry, invalid);
    }

    private static JsonArray NormalizeToolCalls(JsonArray rawCalls)
    {
        var calls = new JsonArray();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var node in rawCalls)
        {
            if (node is not JsonObject raw)
                continue;

            // Every tool message must answer exactly one call, so missing and duplicate ids are both regenerated.
            var call = (JsonObject)raw.DeepClone();
            var id = GetString(call["id"]);
            if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id))
            {
                id = $"call_{index}_{Guid.NewGuid():N}";
                seenIds.Add(id);
                call["id"] = id;
            }
            call["type"] ??= "function";
            calls.Add(call);
            index++;
        }

        return calls;
    }

    private static AgentResult BuildResult(
        JsonObject final, AgentPreparation preparation, UsageTotals usage, List<ToolTraceEntry> trace, int inferenceCalls, ToolSelection selection)
    {
        var response = (JsonObject)final.DeepClone();
        response["object"] = "chat.completion";
        response["model"] = preparation.RequestedModel;
        if (string.IsNullOrWhiteSpace(GetString(response["id"])))
            response["id"] = $"chatcmpl-{Guid.NewGuid():N}";
        response["created"] ??= DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var choice = (response["choices"] as JsonArray)?[0] as JsonObject;
        var message = choice?["message"] as JsonObject;
        message?.Remove("tool_calls");
        if (choice is not null && GetString(choice["finish_reason"]) is null or "tool_calls")
            choice["finish_reason"] = "stop";

        if (usage.HasValues)
            response["usage"] = usage.ToJson();

        var selected = selection.Tools.Select(t => t.Name).ToList();
        if (preparation.IncludeTrace)
        {
            response["tool_trace"] = new JsonObject
            {
                ["selection"] = selection.Method,
                ["selected_tools"] = new JsonArray(selected.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
                ["inference_calls"] = inferenceCalls,
                ["calls"] = new JsonArray(trace.Select(t => (JsonNode?)new JsonObject
                {
                    ["name"] = t.Name,
                    ["arguments"] = t.Arguments,
                    ["is_error"] = t.IsError,
                    ["error"] = t.Error,
                    ["duration_ms"] = t.DurationMs
                }).ToArray())
            };
        }

        return new AgentResult(response, ContentText(message?["content"]), trace, inferenceCalls, selection.Method, selected);
    }

    internal static JsonObject? FirstMessage(JsonObject response) =>
        (response["choices"] as JsonArray) is { Count: > 0 } choices && choices[0] is JsonObject choice
            ? choice["message"] as JsonObject
            : null;

    private static string? FinishReason(JsonObject response) =>
        (response["choices"] as JsonArray) is { Count: > 0 } choices && choices[0] is JsonObject choice
            ? GetString(choice["finish_reason"])
            : null;

    // finish_reason "tool_calls", or a non-empty tool_calls array, whether or not its entries can run.
    private static bool ReportsToolCalls(JsonObject response, JsonObject message) =>
        FinishReason(response) == "tool_calls" || message["tool_calls"] is JsonArray { Count: > 0 };

    // Text content or a refusal: something the client can be given as the answer.
    private static bool HasAnswer(JsonObject message) =>
        !string.IsNullOrWhiteSpace(ContentText(message["content"])) || !string.IsNullOrWhiteSpace(GetString(message["refusal"]));

    private static JsonObject ToolMessage(string id, string content) =>
        new() { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = content };

    internal static string? GetString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool GetBool(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private sealed record CallOutcome(JsonObject Message, ToolTraceEntry Entry, bool Invalid);

    /// <summary>Accumulates OpenAI usage objects across inference calls.</summary>
    internal sealed class UsageTotals
    {
        private long _prompt;
        private long _completion;
        private long _total;

        public bool HasValues { get; private set; }

        public void Add(JsonNode? usage)
        {
            if (usage is not JsonObject values)
                return;

            HasValues = true;
            var prompt = Read(values["prompt_tokens"]);
            var completion = Read(values["completion_tokens"]);
            var total = Read(values["total_tokens"]);
            _prompt += prompt;
            _completion += completion;
            _total += total > 0 ? total : prompt + completion;
        }

        public JsonObject ToJson() => new()
        {
            ["prompt_tokens"] = _prompt,
            ["completion_tokens"] = _completion,
            ["total_tokens"] = _total
        };

        private static long Read(JsonNode? node)
        {
            if (node is not JsonValue value)
                return 0;
            if (value.TryGetValue<long>(out var l)) return l;
            if (value.TryGetValue<int>(out var i)) return i;
            if (value.TryGetValue<double>(out var d)) return (long)d;
            return 0;
        }
    }
}
