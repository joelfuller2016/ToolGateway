using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ToolGateway.Plugins.SelfImprover.Models;

namespace ToolGateway.Plugins.SelfImprover.Tests;

/// <summary>
/// Data service stand-in for workflow tests: records every operation it is asked for and its process-log entries, and
/// answers the rest with empty results (new ids, empty lists, no active prompt).
/// </summary>
public class WorkflowDataFake : DispatchProxy
{
    private int _ids;

    public ConcurrentQueue<string> Operations { get; } = new();
    public ConcurrentQueue<object?[]> Logs { get; } = new();

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        Operations.Enqueue(method!.Name);
        if (method.Name == nameof(ISelfImproverDataService.LogProcessAsync))
            Logs.Enqueue(args!);
        if (method.ReturnType == typeof(Task))
            return Task.CompletedTask;

        var type = method.ReturnType.GetGenericArguments()[0];
        object? value = type == typeof(int) ? Interlocked.Increment(ref _ids)
            : type == typeof(bool) ? true
            : type == typeof(SelfImproverStatsDto) ? new SelfImproverStatsDto(0, 0, 0, 0, 0, 0, 0, 0, 100)
            : type.IsGenericType ? Activator.CreateInstance(type)
            : null;
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, [value]);
    }

    public static (ISelfImproverDataService Service, WorkflowDataFake State) Create()
    {
        var service = Create<ISelfImproverDataService, WorkflowDataFake>();
        return (service, (WorkflowDataFake)(object)service);
    }
}

/// <summary>
/// ZeroRouter stand-in for workflow tests: answers each chat completion with the text <see cref="Answer"/> returns for
/// its system prompt, and records the system prompts in order.
/// </summary>
internal sealed class WorkflowInferenceFake : HttpMessageHandler
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);
    public ConcurrentQueue<string> SystemPrompts { get; } = new();
    public Func<string, CancellationToken, Task<string>> Answer { get; set; } = (_, _) => Task.FromResult("output");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var system = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString() ?? string.Empty;
        SystemPrompts.Enqueue(system);
        var content = await Answer(system, ct);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }),
                Encoding.UTF8, "application/json")
        };
    }
}
