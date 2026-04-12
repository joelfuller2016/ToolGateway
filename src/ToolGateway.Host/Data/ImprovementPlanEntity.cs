namespace ToolGateway.Host.Data;

public sealed class ImprovementPlanEntity
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Category { get; set; } = "quality";  // performance, quality, reliability, feature
    public string Priority { get; set; } = "P2";  // P0, P1, P2, P3
    public string Status { get; set; } = "proposed";  // proposed, approved, in-progress, completed, rejected
    public string? SourceAnalysis { get; set; }
    public string? SuggestedActionsJson { get; set; }  // JSON array of action items
    public string? Impact { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
}
