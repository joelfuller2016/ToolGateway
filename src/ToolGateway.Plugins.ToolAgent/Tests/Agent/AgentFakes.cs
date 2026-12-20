using System.Text.Json.Nodes;
using ToolGateway.Plugins.ToolAgent.Agent;

namespace ToolGateway.Plugins.ToolAgent.Tests.Agent;

/// <summary>
/// Scripted OpenAI-compatible inference endpoint standing in for ZeroRouter/Ollama at the true
/// external boundary. Records every request it receives.
/// </summary>
internal sealed class FakeChatInference : IChatInference
{
    private readonly Queue<Func<JsonObject, JsonObject>> _script = new();

    public List<JsonObject> Requests { get; } = [];

    public Func<JsonObject, HttpResponseMessage>? RawResponder { get; set; }

    public TimeSpan Delay { get; set; }

    public FakeChatInference Then(JsonObject response)
    {
        _script.Enqueue(_ => (JsonObject)response.DeepClone());
        return this;
    }

    public async Task<JsonObject> CompleteAsync(JsonObject request, CancellationToken ct)
    {
        Requests.Add((JsonObject)request.DeepClone());
        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, ct);
        if (_script.Count == 0)
            throw new InferenceException("No scripted inference response left.");
        return _script.Dequeue()(request);
    }

    public Task<HttpResponseMessage> SendAsync(JsonObject request, CancellationToken ct)
    {
        Requests.Add((JsonObject)request.DeepClone());
        return RawResponder is null
            ? Task.FromException<HttpResponseMessage>(new InferenceException("No raw responder configured."))
            : Task.FromResult(RawResponder(request));
    }

    public static JsonObject Text(string content, int promptTokens = 10, int completionTokens = 5) => new()
    {
        ["id"] = "chatcmpl-text",
        ["object"] = "chat.completion",
        ["created"] = 1700000001,
        ["model"] = "upstream-model",
        ["choices"] = new JsonArray(new JsonObject
        {
            ["index"] = 0,
            ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content },
            ["finish_reason"] = "stop"
        }),
        ["usage"] = new JsonObject
        {
            ["prompt_tokens"] = promptTokens,
            ["completion_tokens"] = completionTokens,
            ["total_tokens"] = promptTokens + completionTokens
        }
    };

    public static JsonObject ToolCalls(params (string? Id, string Name, string Arguments)[] calls)
    {
        var toolCalls = new JsonArray();
        foreach (var (id, name, arguments) in calls)
        {
            var call = new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments }
            };
            if (id is not null)
                call["id"] = id;
            toolCalls.Add(call);
        }

        return new JsonObject
        {
            ["id"] = "chatcmpl-tools",
            ["object"] = "chat.completion",
            ["created"] = 1700000000,
            ["model"] = "upstream-model",
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = toolCalls },
                ["finish_reason"] = "tool_calls"
            }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 20, ["completion_tokens"] = 3, ["total_tokens"] = 23 }
        };
    }
}

/// <summary>Request content that records whether it was disposed.</summary>
internal sealed class TrackingContent(string content) : StringContent(content)
{
    public bool Disposed { get; private set; }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

/// <summary>
/// Response body of an upstream that sent its headers and then stalls: reads wait until they are cancelled.
/// </summary>
internal sealed class StalledStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Reads are asynchronous only.");
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>HttpClient factory whose clients answer every request from a delegate (the external HTTP boundary).</summary>
internal sealed class StubHttpClientFactory(Func<HttpRequestMessage, HttpResponseMessage> respond) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new StubHandler(respond), disposeHandler: true);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}

/// <summary>Deterministic embedding client standing in for Ollama <c>/api/embed</c>.</summary>
internal sealed class FakeEmbeddingClient : IEmbeddingClient
{
    private readonly Func<string, float[]> _embed;

    public FakeEmbeddingClient(Func<string, float[]> embed, bool configured = true)
    {
        _embed = embed;
        IsConfigured = configured;
    }

    public bool IsConfigured { get; }

    public int Calls { get; private set; }

    public List<string> Inputs { get; } = [];

    public Exception? Failure { get; set; }

    public Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken ct)
    {
        Calls++;
        Inputs.AddRange(inputs);
        if (Failure is not null)
            return Task.FromException<float[][]>(Failure);
        return Task.FromResult(inputs.Select(i => VectorMath.Normalize(_embed(i).ToArray())).ToArray());
    }
}
