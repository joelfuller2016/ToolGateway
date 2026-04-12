namespace ToolGateway.Host.Data;

public sealed class ResearchResultEntity
{
    public int Id { get; set; }
    public string Query { get; set; } = string.Empty;
    public string Source { get; set; } = "web";  // web, github, mcp
    public string? ResultSummary { get; set; }
    public string? RawDataJson { get; set; }
    public double Relevance { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresAt { get; set; }
}
