namespace ToolGateway.Host.Data;

public sealed class MemoryEntryEntity
{
    public int Id { get; set; }
    public string Category { get; set; } = string.Empty;  // fact, preference, pattern, insight
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public double Confidence { get; set; } = 1.0;
    public string? Source { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastAccessed { get; set; } = DateTime.UtcNow;
    public int AccessCount { get; set; }
}
