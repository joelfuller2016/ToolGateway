namespace ToolGateway.Host.Data;

public sealed class ProcessLogEntity
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string Operation { get; set; } = string.Empty;  // refine, reflect, evaluate, research, chat, learn, recall
    public string? AppName { get; set; }
    public string? TaskType { get; set; }
    public string? InputSummary { get; set; }  // truncated to 500 chars
    public string? OutputSummary { get; set; }  // truncated to 500 chars
    public int DurationMs { get; set; }
    public int TokensUsed { get; set; }
    public string? ModelUsed { get; set; }
    public double? Score { get; set; }
    public bool Success { get; set; } = true;
    public string? ErrorMessage { get; set; }
    public string? MetadataJson { get; set; }  // extra context as JSON
}
