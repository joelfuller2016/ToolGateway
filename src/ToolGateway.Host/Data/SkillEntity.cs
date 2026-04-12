namespace ToolGateway.Host.Data;

public sealed class SkillEntity
{
    public int Id { get; set; }
    public string? AppName { get; set; }
    public string? TaskType { get; set; }
    public string SkillName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string PromptTemplate { get; set; } = string.Empty;
    public string? ExampleInput { get; set; }
    public string? ExampleOutput { get; set; }
    public int SuccessCount { get; set; }
    public int FailCount { get; set; }
    public DateTime? LastUsed { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
