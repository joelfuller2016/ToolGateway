namespace ToolGateway.Host.Services;

public sealed class ProxyLogEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
    public string ApiName { get; init; } = string.Empty;
    public string Method { get; init; } = string.Empty;
    public string RequestUrl { get; init; } = string.Empty;
    public string? DestinationUrl { get; init; }
    public Dictionary<string, string> RequestHeaders { get; init; } = new();
    public string? RequestBody { get; init; }
    public int StatusCode { get; init; }
    public Dictionary<string, string> ResponseHeaders { get; init; } = new();
    public string? ResponseBody { get; init; }
    public long DurationMs { get; init; }
    public string? Error { get; init; }
}
