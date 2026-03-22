namespace ToolGateway.Host.Data;

/// <summary>
/// General-purpose key-value setting stored in the SQLite database.
/// Maps to the AppSettings table with Key as the primary key.
/// </summary>
public sealed class AppSettingEntity
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Category { get; set; } = "General";
    public DateTime LastModified { get; set; } = DateTime.UtcNow;
}
