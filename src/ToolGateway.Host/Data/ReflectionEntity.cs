namespace ToolGateway.Host.Data;

public sealed class ReflectionEntity
{
    public int Id { get; set; }
    public string? AppName { get; set; }
    public string? TaskType { get; set; }
    public string ReflectionText { get; set; } = string.Empty;
    public string? ContextSummary { get; set; }
    public string Outcome { get; set; } = "unknown";  // improved, unchanged, worse, unknown
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
