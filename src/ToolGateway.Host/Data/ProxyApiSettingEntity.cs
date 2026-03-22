namespace ToolGateway.Host.Data;

/// <summary>
/// Persistent storage entity for a proxy API configuration.
/// Maps to the ProxyApiSettings table in the SQLite database.
/// </summary>
public sealed class ProxyApiSettingEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool Enabled { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 30;
    public string DefaultHeadersJson { get; set; } = "{}";
}
