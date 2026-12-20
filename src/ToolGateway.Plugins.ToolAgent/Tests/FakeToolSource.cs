using System.Text.Json;
using ToolGateway.Plugins.ToolAgent.Tools;

namespace ToolGateway.Plugins.ToolAgent.Tests;

/// <summary>
/// In-memory <see cref="IToolSource"/> standing in for an MCP server at the true external boundary.
/// </summary>
internal sealed class FakeToolSource : IToolSource
{
    private readonly Func<string, IReadOnlyDictionary<string, JsonElement>, CancellationToken, Task<SourceToolResult>> _call;

    public FakeToolSource(
        string name,
        IReadOnlyList<SourceTool> tools,
        Func<string, IReadOnlyDictionary<string, JsonElement>, CancellationToken, Task<SourceToolResult>>? call = null,
        Exception? listFailure = null)
    {
        Name = name;
        Tools = tools;
        ListFailure = listFailure;
        _call = call ?? ((tool, _, _) => Task.FromResult(new SourceToolResult(false, $"called {tool}")));
    }

    public string Name { get; }

    public IReadOnlyList<SourceTool> Tools { get; set; }

    public Exception? ListFailure { get; set; }

    private int _listCount;

    public int ListCount => Volatile.Read(ref _listCount);

    /// <summary>When set, listings wait for this task before returning, so tests can hold a refresh open.</summary>
    public Task? ListGate { get; set; }

    /// <summary>When true, a listing keeps waiting for <see cref="ListGate"/> after its token fires, like a hung server.</summary>
    public bool ListGateIgnoresCancellation { get; set; }

    /// <summary>When set, a listing first blocks its calling thread this long, like a transport that starts a process.</summary>
    public TimeSpan ListBlocksFor { get; set; }

    public List<(string Tool, IReadOnlyDictionary<string, JsonElement> Arguments)> Calls { get; } = [];

    public async Task<IReadOnlyList<SourceTool>> ListToolsAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _listCount);
        if (ListBlocksFor > TimeSpan.Zero)
            Thread.Sleep(ListBlocksFor);
        if (ListGate is { } gate)
            await (ListGateIgnoresCancellation ? gate : gate.WaitAsync(ct));
        return ListFailure is null ? Tools : throw ListFailure;
    }

    public Task<SourceToolResult> CallToolAsync(string toolName, IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken ct)
    {
        Calls.Add((toolName, arguments));
        return _call(toolName, arguments, ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
