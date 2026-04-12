namespace ToolGateway.Host.Data;

public sealed class PromptVersionEntity
{
    public int Id { get; set; }
    public string? AppName { get; set; }
    public string? TaskType { get; set; }
    public string PromptText { get; set; } = string.Empty;
    public double Score { get; set; }
    public int EvaluationCount { get; set; }
    public int? ParentId { get; set; }  // self-referencing FK for evolution chain
    public int Generation { get; set; } = 1;
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
