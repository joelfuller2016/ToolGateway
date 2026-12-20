using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace ToolGateway.Plugins.ToolAgent.Agent;

/// <summary>Thrown when an inference or embedding call fails, times out, or returns an unusable response.</summary>
public sealed class InferenceException : Exception
{
    /// <summary>Creates the exception.</summary>
    public InferenceException(string message, int? statusCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    /// <summary>Upstream HTTP status code, when one was received.</summary>
    public int? StatusCode { get; }
}

/// <summary>OpenAI-compatible chat completion endpoint.</summary>
public interface IChatInference
{
    /// <summary>Sends a non-streaming request and returns the parsed completion object.</summary>
    /// <exception cref="InferenceException">The call failed or the response was not a JSON object.</exception>
    Task<JsonObject> CompleteAsync(JsonObject request, CancellationToken ct);

    /// <summary>
    /// Sends a request as-is and returns the raw upstream response, for passthrough. When the request sets
    /// <c>stream: true</c> it returns once the headers are read, so the caller can relay the SSE body as it arrives;
    /// otherwise it returns with the whole body read. The caller owns and must dispose the response and its
    /// <see cref="HttpResponseMessage.RequestMessage"/>, which HttpClient does not dispose.
    /// </summary>
    /// <exception cref="InferenceException">
    /// The endpoint could not be reached, or timed out before responding (before sending the whole body, for a
    /// request that does not stream).
    /// </exception>
    Task<HttpResponseMessage> SendAsync(JsonObject request, CancellationToken ct);
}

/// <summary>Embedding generator used for tool selection.</summary>
public interface IEmbeddingClient
{
    /// <summary>True when an embedding endpoint and model are configured.</summary>
    bool IsConfigured { get; }

    /// <summary>Returns one L2-normalized vector per input, in input order.</summary>
    /// <exception cref="InferenceException">The call failed or returned an unexpected shape.</exception>
    Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken ct);
}

/// <summary>Calls <c>{InferenceBaseUrl}/chat/completions</c> (ZeroRouter, Ollama, or any OpenAI-compatible server).</summary>
public sealed class OpenAiChatInference : IChatInference
{
    /// <summary>Named HttpClient registered for inference calls.</summary>
    public const string HttpClientName = "tool-agent-inference";

    /// <summary>
    /// Options for parsing upstream responses: a duplicate property fails the parse, so it becomes the usual
    /// "not valid JSON" <see cref="InferenceException"/> instead of an ArgumentException when the object is first read.
    /// </summary>
    internal static readonly JsonDocumentOptions ResponseJsonOptions = new() { AllowDuplicateProperties = false };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AgentOptions _options;

    /// <summary>Creates the client.</summary>
    public OpenAiChatInference(IHttpClientFactory httpClientFactory, IOptions<ToolAgentConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _options = config.Value.Agent;
    }

    /// <inheritdoc />
    public async Task<JsonObject> CompleteAsync(JsonObject request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.InferenceTimeoutSeconds));

        using var message = CreateRequest(request);
        var client = _httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = Timeout.InfiniteTimeSpan;

        try
        {
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                throw new InferenceException($"Inference endpoint returned {(int)response.StatusCode}: {Snippet(text)}", (int)response.StatusCode);

            try
            {
                return JsonNode.Parse(text, documentOptions: ResponseJsonOptions) as JsonObject
                       ?? throw new InferenceException("Inference response was not a JSON object.");
            }
            catch (JsonException ex)
            {
                throw new InferenceException("Inference response was not valid JSON.", null, ex);
            }
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new InferenceException($"Inference timed out after {_options.InferenceTimeoutSeconds} seconds.", null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new InferenceException($"Inference endpoint is unreachable: {ex.Message}", null, ex);
        }
    }

    /// <inheritdoc />
    public async Task<HttpResponseMessage> SendAsync(JsonObject request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var message = CreateRequest(request);
        var client = _httpClientFactory.CreateClient(HttpClientName);
        // The timeout covers what SendAsync reads. A streamed response returns at its headers and its body is bounded
        // by the caller's token; any other response is read whole first, so a body that stalls after the headers
        // cannot hold the request past the inference timeout.
        client.Timeout = TimeSpan.FromSeconds(_options.InferenceTimeoutSeconds);
        var streaming = request["stream"] is JsonValue stream && stream.TryGetValue<bool>(out var flag) && flag;
        var completion = streaming ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead;

        try
        {
            return await client.SendAsync(message, completion, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            message.Dispose();
            throw new InferenceException($"Inference timed out after {_options.InferenceTimeoutSeconds} seconds.", null, ex);
        }
        catch (HttpRequestException ex)
        {
            message.Dispose();
            throw new InferenceException($"Inference endpoint is unreachable: {ex.Message}", null, ex);
        }
        catch
        {
            // No response will own the request (for example, the caller cancelled), so release it here.
            message.Dispose();
            throw;
        }
    }

    private HttpRequestMessage CreateRequest(JsonObject body)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, $"{_options.InferenceBaseUrl.TrimEnd('/')}/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(_options.InferenceApiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.InferenceApiKey);

        return message;
    }

    internal static string Snippet(string text) => text.Length <= 500 ? text : text[..500] + "…";
}

/// <summary>Calls Ollama <c>POST /api/embed</c>.</summary>
public sealed class OllamaEmbeddingClient : IEmbeddingClient
{
    /// <summary>Named HttpClient registered for embedding calls.</summary>
    public const string HttpClientName = "tool-agent-embeddings";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AgentOptions _options;

    /// <summary>Creates the client.</summary>
    public OllamaEmbeddingClient(IHttpClientFactory httpClientFactory, IOptions<ToolAgentConfig> config)
    {
        _httpClientFactory = httpClientFactory;
        _options = config.Value.Agent;
    }

    /// <inheritdoc />
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.EmbeddingBaseUrl) && !string.IsNullOrWhiteSpace(_options.EmbeddingModel);

    /// <inheritdoc />
    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (!IsConfigured)
            throw new InferenceException("Embeddings are not configured.");
        if (inputs.Count == 0)
            return [];

        var body = new JsonObject
        {
            ["model"] = _options.EmbeddingModel,
            ["input"] = new JsonArray(inputs.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray()),
            ["truncate"] = true
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_options.EmbeddingBaseUrl!.TrimEnd('/')}/api/embed")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        var client = _httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;

        string text;
        try
        {
            using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
            text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InferenceException($"Embedding endpoint returned {(int)response.StatusCode}: {OpenAiChatInference.Snippet(text)}", (int)response.StatusCode);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new InferenceException("Embedding request timed out.", null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new InferenceException($"Embedding endpoint is unreachable: {ex.Message}", null, ex);
        }

        JsonArray embeddings;
        try
        {
            embeddings = (JsonNode.Parse(text, documentOptions: OpenAiChatInference.ResponseJsonOptions) as JsonObject)?["embeddings"] as JsonArray
                         ?? throw new InferenceException("Embedding response lacks an 'embeddings' array.");
        }
        catch (JsonException ex)
        {
            throw new InferenceException("Embedding response was not valid JSON.", null, ex);
        }

        if (embeddings.Count != inputs.Count)
            throw new InferenceException($"Embedding endpoint returned {embeddings.Count} vectors for {inputs.Count} inputs.");

        var vectors = new float[inputs.Count][];
        for (var i = 0; i < embeddings.Count; i++)
        {
            if (embeddings[i] is not JsonArray values || values.Count == 0)
                throw new InferenceException($"Embedding {i} is not a non-empty numeric array.");

            var vector = new float[values.Count];
            for (var j = 0; j < values.Count; j++)
            {
                if (values[j] is null)
                    continue; // JSON null counts as 0

                if (values[j] is not JsonValue element || !element.TryGetValue<float>(out var number))
                    throw new InferenceException($"Embedding {i} contains a non-numeric element at index {j}.");
                vector[j] = number;
            }
            vectors[i] = VectorMath.Normalize(vector);
        }

        return vectors;
    }
}

/// <summary>Vector helpers for cosine similarity on normalized embeddings.</summary>
internal static class VectorMath
{
    /// <summary>Normalizes <paramref name="vector"/> to unit length in place (zero vectors are returned unchanged).</summary>
    public static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var value in vector)
            sum += value * value;
        if (sum <= 0)
            return vector;

        var norm = (float)Math.Sqrt(sum);
        for (var i = 0; i < vector.Length; i++)
            vector[i] /= norm;
        return vector;
    }

    /// <summary>True when every value is a finite number and the vector is not zero, so it can be compared by direction.</summary>
    public static bool HasDirection(float[] vector)
    {
        double sum = 0;
        foreach (var value in vector)
        {
            if (!float.IsFinite(value))
                return false;
            sum += (double)value * value;
        }

        return sum > 0;
    }

    /// <summary>Dot product; equals cosine similarity for normalized vectors.</summary>
    /// <exception cref="InvalidOperationException">The vectors have different dimensions.</exception>
    public static double Dot(float[] a, float[] b)
    {
        if (a.Length != b.Length)
            throw new InvalidOperationException($"Embedding dimension mismatch ({a.Length} vs {b.Length}).");

        double sum = 0;
        for (var i = 0; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }
}
