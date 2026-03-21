namespace ToolGateway.Host.Services;

public sealed class ProxyApiConfig
{
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool Enabled { get; set; } = true;
    public Dictionary<string, string> DefaultHeaders { get; set; } = new();
    public int TimeoutSeconds { get; set; } = 30;
}

public sealed class ProxySettings
{
    public List<ProxyApiConfig> Apis { get; set; } = new();
    public int MaxLogEntries { get; set; } = 1000;
    public int MaxBodyLogSize { get; set; } = 8192;
}
